using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel.Sheets;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace AltMate;

internal sealed unsafe partial class SubmarineCycle : IDisposable
{
    private const string Ar = "AutoRetainer.PluginState.";
    private enum Stage { Login, Housing, Workshop, Panel, Voyages, Bell, Sell }
    private readonly Plugin plugin;
    private readonly Queue<Character> queue = new();
    private Character current;
    private Stage stage;
    private long deadline;
    private long nextTick;
    private long nextApproachAt;
    private long nextHouseDoorAttemptAt;
    private int houseDoorAttempts;
    private bool requested;
    private bool moving;
    private Task<List<Vector3>>? approachPath;
    private Vector3 approachTarget;
    private uint approachZone;
    private Vector3 approachNavigationGoal;
    private HouseDoorApproach? houseDoorApproach;

    private sealed class HouseDoorApproach(Vector3 door, IReadOnlyList<Vector3> goals)
    {
        internal Vector3 Door { get; } = door;
        internal IReadOnlyList<Vector3> Goals { get; } = goals;
        internal int Next;
        internal Vector3? WaitingAt;
    }
    private bool panelSeen;
    private bool voyageWorkSeen;
    private long panelOpenedAt;
    private long panelExitStartedAt;
    private long panelIdleSince;
    private readonly HashSet<string> enabledSubmarines = new(StringComparer.Ordinal);
    private readonly HashSet<string> expectedReturns = new(StringComparer.Ordinal);
    private bool sawResult;
    private bool workshopMovementRequested;
    private bool housingTeleportRequested;
    private uint interactionTarget;
    private readonly HashSet<string> voyages = new();
    private readonly Dictionary<RewardItem, int> rewards = new();
    private readonly Dictionary<RewardItem, int> sold = new();
    private HashSet<uint> sellItems = new();
    private FileStream? accountLease, gameAccountLease;
    internal bool SaleOnly { get; private set; }

    internal readonly record struct Character(ulong Id, string Name, int Account);
    internal bool Running { get; private set; }
    internal string Status { get; private set; } = "";
    internal List<string> History { get; } = new();

    internal SubmarineCycle(Plugin plugin)
    {
        this.plugin = plugin;
        Plugin.Framework.Update += Update;
    }

    private static bool IsReady => Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.IsLoaded &&
        Plugin.ObjectTable.LocalPlayer is not null &&
        !Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
            ConditionFlag.InCombat, ConditionFlag.Unconscious);

    private static bool Call(string name) => Plugin.PluginInterface.GetIpcSubscriber<bool>(name).InvokeFunc();
    private static bool Occupied => Plugin.Condition.Any(ConditionFlag.Occupied,
        ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.Casting, ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.TradeOpen);

    private sealed class OfflineCharacter
    {
        public string Name { get; set; } = "";
        public string World { get; set; } = "";
        public int ServiceAccount { get; set; } = -1;
        public HashSet<string> EnabledSubs { get; set; } = [];
        public HashSet<string> EnabledAirships { get; set; } = [];
        public int NumSubSlots { get; set; }
        public List<OfflineVessel> OfflineSubmarineData { get; set; } = [];
    }

    private sealed class OfflineVessel
    {
        public string Name { get; set; } = "";
        public uint ReturnTime { get; set; }
    }

    private static OfflineCharacter? ReadOffline(ulong id) => Plugin.PluginInterface
        .GetIpcSubscriber<ulong, OfflineCharacter?>("AutoRetainer.GetOfflineCharacterData").InvokeFunc(id);

    private static Character? ReadCharacter(ulong id)
    {
        var data = ReadOffline(id);
        if (data is null || string.IsNullOrWhiteSpace(data.Name) || string.IsNullOrWhiteSpace(data.World) ||
            data.ServiceAccount < 0)
            return null;
        return new Character(id, $"{data.Name}@{data.World}", data.ServiceAccount);
    }

    private static Character RequireCharacter(ulong id) => ReadCharacter(id) ??
        throw new InvalidOperationException($"AutoRetainerのキャラ・サービスアカウントを確認できません（{id}）。");

    internal static Character[] GetConfirmedCharacters(ulong currentId, out string error)
    {
        error = "";
        if (currentId == 0) return [];
        try
        {
            var account = RequireCharacter(currentId).Account;
            var registered = Plugin.PluginInterface
                .GetIpcSubscriber<List<ulong>>("AutoRetainer.GetRegisteredCIDs").InvokeFunc();
            return registered.Select(ReadCharacter)
                .OfType<Character>()
                .Where(character => character.Account == account)
                .OrderByDescending(character => character.Id == currentId)
                .ThenBy(character => character.Name)
                .ToArray();
        }
        catch (Exception ex)
        {
            Plugin.Log.Verbose(ex, "潜水艦周回のキャラクター一覧を確認できませんでした。");
            error = Loc.L("AutoRetainerのキャラ情報を取得できません。AutoRetainerと現在のキャラの登録を確認してください。",
                "Could not read AutoRetainer characters. Check that AutoRetainer and the current character are registered.");
            return [];
        }
    }

    internal void Start(IEnumerable<ulong> selected)
    {
        if (Running) return;
        try
        {
            ValidateStart(requireTravel: true);
            var characters = selected.Distinct().Select(RequireCharacter).ToArray();
            var active = RequireCharacter(Plugin.PlayerState.ContentId);
            if (characters.Length == 0 || characters.Any(x => x.Account != active.Account))
                throw new InvalidOperationException("現在と同じサービスアカウントのキャラを選択してください。");
            sellItems = plugin.Configuration.SubmarineCycleSellItems.ToHashSet();
            if (sellItems.Count > 0)
                InitializeSell();

            AcquireAccountLease(active.Account);
            queue.Clear();
            foreach (var character in characters) queue.Enqueue(character);
            History.Clear();
            Running = true;
            Advance();
        }
        catch (Exception ex) { Stop(ex.Message); }
    }

    private void ValidateStart(bool requireTravel)
    {
        if (RestorePending) throw new InvalidOperationException("AutoRetainerの復元を待っています。");
        if (!IsReady || Occupied || Plugin.Condition[ConditionFlag.OccupiedSummoningBell])
            throw new InvalidOperationException("ログインし、操作可能な状態で開始してください。");
        if (plugin.Configuration.LinkEnabled)
            throw new InvalidOperationException("連携操作を停止してから開始してください。");
        if (Call(Ar + "GetMultiModeStatus") || Call(Ar + "IsBusy") ||
            (requireTravel && Call("Lifestream.IsBusy")))
            throw new InvalidOperationException("AutoRetainerのマルチモードや既存の移動・作業を停止してください。");
    }

    private void AcquireAccountLease(int account)
    {
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AltMate");
        Directory.CreateDirectory(directory);
        var gameAccount = AccountDelivery.LiveAccount();
        if (gameAccount != 0)
            gameAccountLease = new FileStream(Path.Combine(directory, $"automation-account-{gameAccount}.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        accountLease = new FileStream(Path.Combine(directory, $"submarine-cycle-{account}.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    internal void Stop(string reason = "周回を停止しました。")
    {
        StopMovement();
        if (Running && (rewards.Count > 0 || sold.Count > 0 || supplyGate.AfterDispatch.HasValue))
            SaveReport("途中停止");
        if (Running)
        {
            cycleEnd = Environment.TickCount64;
            if (TraceMovement) Plugin.Log.Information($"[AM-Drift] cycle-end stage={stage}");
        }
        supplyGate.Clear();
        Running = false;
        SaleOnly = false;
        queue.Clear();
        RestoreRetainerAutomation();
        accountLease?.Dispose();
        accountLease = null;
        gameAccountLease?.Dispose();
        gameAccountLease = null;
        Status = reason;
    }

    private void Advance()
    {
        rewards.Clear();
        sold.Clear();
        voyages.Clear();
        sawResult = false;
        enabledSubmarines.Clear();
        expectedReturns.Clear();
        inventoryBeforeVoyages.Clear();
        skippedSales.Clear();
        panelSeen = false;
        voyageWorkSeen = false;
        workshopMovementRequested = false;
        housingTeleportRequested = false;
        supplyGate.Clear();
        while (queue.TryDequeue(out current))
        {
            var data = ReadOffline(current.Id);
            if (data is null || data.EnabledSubs.Count == 0)
            {
                SaveReport("スキップ：有効な潜水艦がありません");
                continue;
            }

            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var recorded = data.OfflineSubmarineData
                .Where(vessel => vessel.ReturnTime != 0 && data.EnabledSubs.Contains(vessel.Name)).ToArray();
            if (!recorded.Any(vessel => vessel.ReturnTime <= now))
            {
                SaveReport(recorded.Length == 0 ? "スキップ：帰還時刻の記録がありません" : "スキップ：まだ帰還していません");
                continue;
            }

            if (data.EnabledAirships.Count > 0)
                throw new InvalidOperationException($"{current.Name}の飛空艇自動処理をAutoRetainerで無効にしてください。");
            Enter(Stage.Login, 180);
            return;
        }
        Stop("選択したキャラクターの確認が完了しました。");
    }

    private void Enter(Stage value, int timeoutSeconds = 90)
    {
        StopMovement();
        stage = value;
        houseDoorApproach = null;
        if (TraceMovement) Plugin.Log.Information($"[AM-Drift] stage={stage}");
        deadline = Environment.TickCount64 + timeoutSeconds * 1000L;
        requested = false;
        interactionTarget = 0;
        nextApproachAt = 0;
        nextHouseDoorAttemptAt = 0;
        houseDoorAttempts = 0;
        Status = $"{current.Name} — {value switch
        {
            Stage.Login => "ログイン待ち",
            Stage.Housing => "FCハウスへ移動",
            Stage.Workshop => "地下工房へ移動",
            Stage.Panel => "管制卓へ移動",
            Stage.Voyages => "AutoRetainerで帰還・出航",
            Stage.Bell => "地下工房のリテイナーベルへ移動",
            _ => "回収品を売却",
        }}";
    }

    internal bool TraceMovement;
    private Vector3? tracePosition;
    private float previousFacing, startFacing, peakTurn, peakStick;
    private ulong traceCharacter;
    private Vector2 previousStick;
    private uint traceZone;
    private long stillSince, lastMotion, motionStart, lastCommand, cycleEnd;
    private string command = "none";
    private float distance;
    private long lastSample, nextTrace;
    private int extraTraces;
    private Vector3 motionOrigin;
    private readonly (long Ms, Vector2 Stick, float? Heading)[] motionSamples = new (long, Vector2, float?)[24];
    private int sampleCount;

    private string MotionTrace()
    {
        var trace = new System.Text.StringBuilder();
        for (var i = 0; i < sampleCount; i++)
        {
            var sample = motionSamples[i];
            if (i != 0) trace.Append('|');
            trace.Append($"{sample.Ms}:{sample.Stick.X:F0},{sample.Stick.Y:F0}/{Degrees(sample.Heading)}");
        }
        return trace.ToString();
    }
    private float? initialHeading, initialTarget;

    private static float? Bearing(Vector3 from, Vector3 to)
    {
        var x = to.X - from.X;
        var z = to.Z - from.Z;
        return x * x + z * z < 0.000001f ? null : MathF.Atan2(x, z);
    }

    private static float? TargetBearing(Vector3 from) =>
        Plugin.TargetManager.Target is { } target && target.IsValid() ? Bearing(from, target.Position) : null;

    private static string Degrees(float? angle) =>
        angle is float value ? (MathF.IEEERemainder(value, MathF.Tau) * 180f / MathF.PI).ToString("F1") : "-";
    private Vector2 startStick, beforeStick;

    private static string Probe(string ipc)
    {
        try { return Call(ipc) ? "1" : "0"; }
        catch { return "?"; }
    }

    private void TraceCommand(string action)
    {
        command = action;
        lastCommand = Environment.TickCount64;
        if (TraceMovement) Plugin.Log.Information($"[AM-Drift] stage={stage} action={action}");
    }

    internal void TraceSnapshot(string reason)
    {
        var now = Environment.TickCount64;
        string Age(long tick) => tick == 0 ? "-" : (now - tick).ToString();
        Plugin.Log.Information($"[AM-Drift] {reason} zone={Plugin.ClientState.TerritoryType} " +
            $"cycle={(Running ? stage.ToString() : "idle")} endAgoMs={Age(cycleEnd)} link={plugin.Configuration.LinkEnabled} " +
            $"last={command} agoMs={Age(lastCommand)} smoothWriteAgoMs={Age(SmoothFollowController.LastWriteTick)} " +
            $"facingDeg={Plugin.ObjectTable.LocalPlayer?.Rotation * (180f / MathF.PI):F1} " +
            $"stickPrev={previousStick} stick={Plugin.Gamepad.LeftStick} ownMove={moving} pending={approachPath != null} " +
            $"nav={Probe("vnavmesh.Path.IsRunning")} simple={Probe("vnavmesh.SimpleMove.PathfindInProgress")} " +
            $"li={Probe("Lifestream.IsBusy")} ar={Probe(Ar + "IsBusy")}");
    }

    private void ObserveMovement(long now)
    {
        if (now - lastSample < 33) return;
        var gap = now - lastSample;
        lastSample = now;
        if (!Plugin.ClientState.IsLoggedIn || Plugin.Condition[ConditionFlag.BetweenAreas] ||
            Plugin.Condition[ConditionFlag.BetweenAreas51] || Plugin.ObjectTable.LocalPlayer is not { } player)
        {
            tracePosition = null;
            return;
        }
        var facing = player.Rotation;
        var character = player.GameObjectId;
        var stick = Plugin.Gamepad.LeftStick;
        var pos = player.Position;
        var zone = Plugin.ClientState.TerritoryType;
        if (tracePosition is not { } prev || zone != traceZone || character != traceCharacter || gap > 500)
        {
            traceCharacter = character;
            traceZone = zone;
            stillSince = now;
            motionStart = 0;
        }
        else
        {
            var delta = new Vector2(pos.X - prev.X, pos.Z - prev.Z).Length();
            // Use the shortest signed angle even when facing crosses +/- pi.
            var turn = MathF.IEEERemainder(facing - previousFacing, MathF.Tau);
            if (delta > 0.001f || MathF.Abs(turn) >= 0.001f)
            {
                if (motionStart == 0 && now - stillSince >= 120)
                {
                    motionStart = now;
                    motionOrigin = prev;
                    sampleCount = 0;
                    initialTarget = TargetBearing(prev);
                    initialHeading = null;
                    distance = 0;
                    beforeStick = previousStick;
                    startStick = stick;
                    startFacing = previousFacing;
                    peakTurn = peakStick = 0;
                }
                if (motionStart != 0)
                {
                    var angle = MathF.IEEERemainder(facing - startFacing, MathF.Tau);
                    if (MathF.Abs(angle) > MathF.Abs(peakTurn)) peakTurn = angle;
                    peakStick = MathF.Max(peakStick, stick.LengthSquared());
                    var heading = Bearing(prev, pos);
                    if (delta > 0.001f) initialHeading ??= heading;
                    if (sampleCount < motionSamples.Length)
                        motionSamples[sampleCount++] = (now - motionStart, stick, heading);
                    distance += delta;
                }
                lastMotion = stillSince = now;
            }
            else if (motionStart != 0 && now - lastMotion >= 100)
            {
                if (lastMotion - motionStart <= 700 && (now >= nextTrace || extraTraces < 2) && (distance > 0.001f || MathF.Abs(peakTurn) >= MathF.PI / 180f))
                {
                    var kind = distance <= 0.001f ? "turn" : "burst";
                    var summary = $"{kind} spanMs={lastMotion - motionStart} distance={distance:F3} " +
                        $"fromDeg={startFacing * 180f / MathF.PI:F1} peakTurnDeg={peakTurn * 180f / MathF.PI:F1} " +
                        $"before={beforeStick} start={startStick} peakStick={MathF.Sqrt(peakStick):F3} " +
                        $"targetStartDeg={Degrees(initialTarget)} targetEndDeg={Degrees(TargetBearing(pos))} " +
                        $"firstMoveDeg={Degrees(initialHeading)} netMoveDeg={Degrees(Bearing(motionOrigin, pos))} " +
                        $"endFacingDeg={Degrees(facing)} moveVsTargetDeg={Degrees(initialHeading - initialTarget)} ms:stickXY/moveDeg={MotionTrace()}";
                    if (now >= nextTrace)
                    {
                        nextTrace = now + 3000;
                        extraTraces = 0;
                        TraceSnapshot(summary);
                    }
                    else
                    {
                        // Keep consecutive short steps without repeating external IPC probes.
                        extraTraces++;
                        Plugin.Log.Information($"[AM-Drift] followup {summary}");
                    }
                }
                motionStart = 0;
            }
        }
        previousFacing = facing;
        previousStick = stick;
        tracePosition = pos;
    }

    private void Update(IFramework _)
    {
        var now = Environment.TickCount64;
        if (TraceMovement)
        {
            try { ObserveMovement(now); }
            catch (Exception ex)
            {
                TraceMovement = false;
                Plugin.Log.Warning(ex, "[AM-Drift] sampling stopped");
            }
        }
        if (!Running && RestorePending && now >= retryRestoreAt) RestoreRetainerAutomation();
        if (!Running || PausedForSupplies) return;
        if ((moving || approachPath != null) && (!IsReady || Plugin.PlayerState.ContentId != current.Id ||
            Plugin.ClientState.TerritoryType != approachZone))
            StopMovement();
        if (stage == Stage.Voyages && IsReady && Plugin.PlayerState.ContentId == current.Id)
        {
            try { CaptureResult(); }
            catch (Exception ex) { Stop($"航海結果を読み取れません：{ex.Message}"); }
        }
        if (!Running || now < nextTick) return;
        nextTick = now + 300;
        try
        {
            if (now >= deadline)
            {
                Stop($"{Status}：時間切れ。以降のキャラは処理していません。");
                return;
            }
            if (!IsReady) return;
            if (stage == Stage.Login)
            {
                if (Plugin.PlayerState.ContentId == current.Id && !Call(Ar + "IsBusy"))
                {
                    if (!Occupied && !Plugin.Condition[ConditionFlag.OccupiedSummoningBell] && CheckCycleSupplies())
                        Enter(Stage.Housing, 180);
                }
                else if (!requested && !Occupied && !Call(Ar + "IsBusy"))
                {
                    // The IPC Relog entry point only accepts calls from the title screen.
                    // The relog command also queues a switch from a logged-in character.
                    if (!Plugin.CommandManager.ProcessCommand($"/autoretainer relog {current.Name}"))
                        throw new InvalidOperationException($"{current.Name}へのログイン切り替えを開始できません。");
                    requested = true;
                }
                return;
            }
            if (Plugin.PlayerState.ContentId != current.Id)
                throw new InvalidOperationException("処理中にキャラクターが切り替わりました。");
            if (plugin.Configuration.LinkEnabled || Call(Ar + "GetMultiModeStatus"))
                throw new InvalidOperationException("連携操作またはAutoRetainerのマルチモードが開始されました。");

            switch (stage)
            {
                case Stage.Housing: UpdateHousing(); break;
                case Stage.Workshop: UpdateWorkshop(); break;
                case Stage.Panel: UpdatePanel(); break;
                case Stage.Voyages: UpdateVoyages(); break;
                case Stage.Bell: UpdateBell(); break;
                case Stage.Sell: UpdateSale(); break;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.Warning(ex, "潜水艦自動周回を停止しました。");
            Stop($"{Status}：{ex.Message}");
        }
    }

    private static bool SameEstate(HouseId owned, HouseId currentHouse) =>
        owned.WorldId != 0 && owned.WorldId == currentHouse.WorldId &&
        owned.TerritoryTypeId == currentHouse.TerritoryTypeId &&
        owned.WardIndex == currentHouse.WardIndex && owned.PlotIndex == currentHouse.PlotIndex;

    private void UpdateHousing()
    {
        var housing = HousingManager.Instance();
        var owned = HousingManager.GetOwnedHouseId(EstateType.FreeCompanyEstate);
        if (housing == null || owned.WorldId == 0)
        {
            Status = $"{current.Name} — 所属FC宅の住所を確認中";
            return;
        }
        if (Call("Lifestream.IsBusy"))
        {
            Status = $"{current.Name} — Lifestreamの移動完了待ち";
            return;
        }
        if (housing->IsInside() && SameEstate(owned, housing->GetCurrentIndoorHouseId()))
        {
            Enter(housing->IsInWorkshop() ? Stage.Panel : Stage.Workshop);
            return;
        }
        if (housing->IsInWorkshop() && SameEstate(owned, housing->GetCurrentHouseId()))
        {
            Enter(Stage.Panel);
            return;
        }

        if (requested && interactionTarget != 0 && ConfirmHouseEntry()) return;
        if (requested && interactionTarget != 0 && !Occupied &&
            Environment.TickCount64 >= nextHouseDoorAttemptAt)
        {
            if (houseDoorAttempts >= 3)
                throw new InvalidOperationException("FCハウスの玄関を操作しましたが、入室確認が表示されませんでした。");
            requested = false;
        }
        if (Occupied || requested)
        {
            Status = $"{current.Name} — {(requested ? "玄関の入室確認待ち" : "操作可能になるまで待機")}";
            return;
        }
        var inOwnedWard = housing->IsOutside() && Plugin.PlayerState.CurrentWorld.RowId == owned.WorldId &&
            Plugin.ClientState.TerritoryType == owned.TerritoryTypeId && housing->GetCurrentWard() == owned.WardIndex;
        var atOwnedPlot = housing->IsOutside() && (SameEstate(owned, housing->GetCurrentHouseId()) ||
            (inOwnedWard && housing->GetCurrentPlot() == owned.PlotIndex));
        var playerPosition = Plugin.ObjectTable.LocalPlayer!.Position;
        var plotEntrance = inOwnedWard
            ? Plugin.PluginInterface.GetIpcSubscriber<uint, int, Vector3?>("Lifestream.GetPlotEntrance")
                .InvokeFunc(owned.TerritoryTypeId, owned.PlotIndex)
            : null;
        var houseMarker = inOwnedWard ? FindFreeCompanyHouseMarker() : null;
        var isNearOwnedEntrance = plotEntrance is { } plot && Vector3.DistanceSquared(playerPosition, plot) <= 35f * 35f;
        var isNearHouseMarker = houseMarker is { } marker &&
            HorizontalDistanceSquared(playerPosition, marker) <= 35f * 35f;
        if (atOwnedPlot || isNearOwnedEntrance || isNearHouseMarker ||
            (housingTeleportRequested && (plotEntrance.HasValue || houseMarker.HasValue)))
        {
            var entrance = houseMarker is { } building
                ? FindNamedObject(building, 22f, true, 2002737, 2002739)
                : plotEntrance is { } anchor
                    ? FindNamedObject(anchor, 20f, 2002737, 2002739)
                    : FindNamedObject(playerPosition, 18f, 2002737, 2002739);
            if (entrance is not null)
            {
                Status = $"{current.Name} — 玄関へ接近中（{Vector3.Distance(playerPosition, entrance.Position):0.0}m）";
                requested = ApproachAndInteract(entrance, interactionRange: SubmarineHouseApproach.InteractionRange,
                    checkLineOfSight: false, houseDoor: true);
                if (!requested && houseDoorApproach?.WaitingAt is not null)
                    Status = $"{current.Name} — 玄関前に歩ける経路がありません。手動で玄関に近づくと再開します";
                if (requested)
                {
                    interactionTarget = entrance.EntityId;
                    houseDoorAttempts++;
                    nextHouseDoorAttemptAt = Environment.TickCount64 + 2500;
                }
                return;
            }
            if (plotEntrance is { } destination && Vector3.DistanceSquared(playerPosition, destination) > 9f)
            {
                Status = $"{current.Name} — FC宅の敷地入口へ接近中";
                Approach(destination);
            }
            else
            {
                Status = $"{current.Name} — FC宅の玄関が見つかるまで待機中";
            }
            return;
        }
        if (housingTeleportRequested)
        {
            Status = $"{current.Name} — FCテレポ後、所属FC宅の区画を確認中";
            return;
        }
        if (!Plugin.CommandManager.ProcessCommand("/li ws"))
            throw new InvalidOperationException("LifestreamでFC地下工房への移動を開始できません。");
        TraceCommand("li-ws");
        housingTeleportRequested = true;
    }

    private static Vector3? FindFreeCompanyHouseMarker()
    {
        var hud = AgentHUD.Instance();
        if (hud == null) return null;
        Vector3? position = null;
        foreach (var marker in hud->MapMarkers)
        {
            // These markers indicate the current character's own FC estate.
            if (marker.IconId is < 60761 or > 60766) continue;
            if (position.HasValue && position.Value != marker.Position) return null;
            position = marker.Position;
        }
        return position;
    }

    private void UpdateWorkshop()
    {
        var housing = HousingManager.Instance();
        if (housing == null) return;
        if (housing->IsInWorkshop())
        {
            Enter(Stage.Panel);
            return;
        }
        if (requested && Plugin.TargetManager.Target?.EntityId == interactionTarget &&
            SelectMenu("地下工房に移動する", "Move to the company workshop",
                "Aller dans l'atelier de compagnie", "Die Gesellschaftswerkstätte betreten"))
            return;
        if (Occupied || Call("Lifestream.IsBusy") || requested) return;
        if (!workshopMovementRequested && Call("Lifestream.CanMoveToWorkshop"))
        {
            Plugin.PluginInterface.GetIpcSubscriber<object>("Lifestream.MoveToWorkshop").InvokeAction();
            TraceCommand("li-workshop");
            workshopMovementRequested = true;
            return;
        }
        var entrance = FindNamedObject(2004353);
        if (entrance is not null && ApproachAndInteract(entrance))
        {
            requested = true;
            interactionTarget = entrance.EntityId;
        }
    }

    private void UpdatePanel()
    {
        var housing = HousingManager.Instance();
        if (housing == null || !housing->IsInWorkshop()) return;
        var owned = HousingManager.GetOwnedHouseId(EstateType.FreeCompanyEstate);
        if (!SameEstate(owned, housing->GetCurrentHouseId()) &&
            !SameEstate(owned, housing->GetCurrentIndoorHouseId()))
            throw new InvalidOperationException("現在の地下工房が所属FCのハウスと一致しません。");
        if (Call(Ar + "IsBusy") || Occupied) return;
        var panel = FindNamedObject(2005274);
        if (panel is null) return;
        var data = ReadOffline(current.Id);
        if (data is null || data.EnabledSubs.Count == 0)
            throw new InvalidOperationException("AutoRetainerで有効な潜水艦がありません。");
        if (Vector3.DistanceSquared(Plugin.ObjectTable.LocalPlayer!.Position, panel.Position) <= 9f)
        {
            if (!CheckCycleSupplies()) return;
            enabledSubmarines.UnionWith(data.EnabledSubs);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var vessel in data.OfflineSubmarineData)
                if (vessel.ReturnTime != 0 && vessel.ReturnTime <= now && data.EnabledSubs.Contains(vessel.Name))
                    expectedReturns.Add(vessel.Name);
            foreach (var id in sellItems)
            {
                var normal = new RewardItem(id, false);
                var highQuality = new RewardItem(id, true);
                inventoryBeforeVoyages[normal] = BagSlots(normal).Sum(x => x.Quantity);
                inventoryBeforeVoyages[highQuality] = BagSlots(highQuality).Sum(x => x.Quantity);
            }
        }
        if (!ApproachAndInteract(panel)) return;
        Enter(Stage.Voyages, 420);
        interactionTarget = panel.EntityId;
        panelOpenedAt = Environment.TickCount64;
        panelExitStartedAt = 0;
        panelIdleSince = 0;
    }

    private void UpdateVoyages()
    {
        if (Occupied) panelSeen = true;
        if (Call(Ar + "IsBusy"))
        {
            voyageWorkSeen = true;
            panelIdleSince = 0;
            return;
        }
        var elapsed = Environment.TickCount64 - panelOpenedAt;
        if (!panelSeen || elapsed < 3000) return;

        var data = ReadOffline(current.Id);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var underway = data?.OfflineSubmarineData.Where(vessel => vessel.ReturnTime > now)
            .Select(vessel => vessel.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        if (!enabledSubmarines.IsSubsetOf(underway))
        {
            if (Occupied && (voyageWorkSeen || elapsed < 30000)) return;
            throw new InvalidOperationException("出航完了を確認できません。AutoRetainerの自動再出航、燃料、修理材、権限を確認してください。");
        }
        var tick = Environment.TickCount64;
        if (panelExitStartedAt == 0) panelExitStartedAt = tick;
        // AutoRetainer owns the panel until its work and the game's event have both ended.
        // IsBusy alone does not cover the gaps between its panel tasks.
        if (Occupied || VisibleAddon("Talk") || VisibleAddon("SelectString") ||
            VisibleAddon("SelectYesno") || VisibleAddon("AirShipExplorationResult") ||
            VisibleAddon("AirShipExplorationDetail"))
        {
            panelIdleSince = 0;
            Status = $"{current.Name} — 出航確認済み・AutoRetainerの管制卓終了待ち";
            if (tick - panelExitStartedAt >= 15000)
            {
                var vessels = data?.OfflineSubmarineData.Count ?? 0;
                var slots = data?.NumSubSlots ?? 0;
                throw new InvalidOperationException(
                    $"出航後も管制卓の画面が残っています（AutoRetainerの記録：登録{vessels}隻 / 解放{slots}枠）。");
            }
            return;
        }

        if (panelIdleSince == 0) panelIdleSince = tick;
        if (tick - panelIdleSince < 900) return;
        if (!CheckCycleSupplies(afterVoyages: true)) return;

        if (rewards.Keys.Any(item => sellItems.Contains(item.Id)))
            PrepareSale();
        else if (!expectedReturns.IsSubsetOf(voyages))
            throw new InvalidOperationException("帰還結果をすべて記録できませんでした。");
        else
            CompleteCharacter(sawResult ? "帰還・出航完了" : "出航済み");
    }

    private static bool VisibleAddon(string name)
    {
        var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName(name).Address;
        return addon != null && addon->IsVisible;
    }

    private void CompleteCharacter(string outcome)
    {
        SaveReport(outcome);
        rewards.Clear();
        if (SaleOnly)
        {
            sold.Clear();
            Stop("売却が完了しました。");
        }
        else
            Advance();
    }

    private void SaveReport(string outcome)
    {
        var itemSheet = Plugin.DataManager.GetExcelSheet<Item>();
        var items = rewards.Select(x => $"{x.Key.DisplayName(itemSheet)}×{x.Value}");
        var saleSummary = sold.Count == 0 ? "" : $" / 売却 {sold.Values.Sum()}個";
        var skippedSummary = skippedSales.Count == 0 ? "" : $" / 所持数不一致で売却見送り {string.Join("、", skippedSales)}";
        var suppliesSummary = !SaleOnly && supplyGate.AfterDispatch is { } stock
            ? $" / {Loc.L("出航後の所持数", "Bag counts after dispatch")}: {FormatCycleSupplies(stock)}"
            : "";
        History.Add($"{current.Name}：{outcome}{saleSummary}{skippedSummary}{suppliesSummary} / {(rewards.Count == 0 ? "回収品なし" : string.Join("、", items))}");
        plugin.Configuration.SubmarineCycleLastReport = History.ToList();
        plugin.SaveSharedSettings();
    }

    private static IGameObject? FindNamedObject(params uint[] ids) =>
        FindNamedObject(Plugin.ObjectTable.LocalPlayer!.Position, float.PositiveInfinity, ids);

    private static float HorizontalDistanceSquared(Vector3 first, Vector3 second) =>
        Vector2.DistanceSquared(new Vector2(first.X, first.Z), new Vector2(second.X, second.Z));

    private static IGameObject? FindNamedObject(Vector3 position, float range, params uint[] ids) =>
        FindNamedObject(position, range, false, ids);

    private static IGameObject? FindNamedObject(Vector3 position, float range, bool horizontal, params uint[] ids)
    {
        float DistanceSquared(IGameObject obj) => horizontal
            ? HorizontalDistanceSquared(obj.Position, position)
            : Vector3.DistanceSquared(obj.Position, position);
        var names = Plugin.DataManager.GetExcelSheet<EObjName>();
        var wanted = ids.Select(id => names.GetRow(id).Singular.ToString()).ToArray();
        return Plugin.ObjectTable.Where(x => x.IsTargetable &&
                 (x.ObjectKind is ObjectKind.EventObj or ObjectKind.HousingEventObject) &&
                 DistanceSquared(x) <= range * range &&
                 (ids.Contains(x.BaseId) || wanted.Contains(x.Name.TextValue, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(DistanceSquared).FirstOrDefault();
    }

    private Vector3? NextHouseApproachGoal(Vector3 player, Vector3 door)
    {
        if (houseDoorApproach is not { } plan || Vector3.DistanceSquared(plan.Door, door) > 0.25f ||
            (plan.WaitingAt is { } wait && Vector3.DistanceSquared(player, wait) > 0.75f * 0.75f))
        {
            var nearest = Plugin.PluginInterface
                .GetIpcSubscriber<Vector3, float, float, Vector3?>("vnavmesh.Query.Mesh.NearestPoint");
            plan = houseDoorApproach = new HouseDoorApproach(door,
                SubmarineHouseApproach.GetGoals(player, door, nearest.InvokeFunc));
        }
        while (plan.Next < plan.Goals.Count)
        {
            var goal = plan.Goals[plan.Next++];
            if (Vector3.DistanceSquared(player, goal) > 0.75f * 0.75f)
            {
                TraceCommand("house-approach-ground");
                return goal;
            }
        }
        if (plan.WaitingAt is null)
        {
            plan.WaitingAt = player;
            Plugin.Log.Information("[AM-Submarine] No reachable stand point at the confirmed FC house door.");
        }
        return null;
    }

    private void Approach(Vector3 position, bool houseDoor = false)
    {
        var now = Environment.TickCount64;
        if ((moving || approachPath != null) && Vector3.DistanceSquared(approachTarget, position) > 0.25f)
            StopMovement();
        if (Call("vnavmesh.Path.IsRunning")) return;
        moving = false;
        if (Call("vnavmesh.SimpleMove.PathfindInProgress") || !Call("vnavmesh.Nav.IsReady"))
        {
            approachPath = null;
            return;
        }

        // SimpleMove can start walking after Path.Stop. Only consume a route on an active approach tick.
        if (approachPath == null)
        {
            if (now < nextApproachAt) return;
            nextApproachAt = now + 1500;
            approachTarget = position;
            approachZone = Plugin.ClientState.TerritoryType;
            var player = Plugin.ObjectTable.LocalPlayer!.Position;
            var goal = houseDoor ? NextHouseApproachGoal(player, position) : position;
            if (goal is null) return;
            approachNavigationGoal = goal.Value;
            approachPath = Plugin.PluginInterface
                .GetIpcSubscriber<Vector3, Vector3, bool, float, Task<List<Vector3>>>("vnavmesh.Nav.PathfindWithTolerance")
                .InvokeFunc(player, goal.Value, false, houseDoor ? SubmarineHouseApproach.RouteTolerance : 2f);
            _ = approachPath.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            return;
        }
        if (!approachPath.IsCompleted) return;
        var path = approachPath;
        approachPath = null;
        if (!path.IsCompletedSuccessfully || path.Result.Count == 0 ||
            (houseDoor && !SubmarineHouseApproach.AcceptRoute(path.Result, approachNavigationGoal, position))) return;
        Plugin.PluginInterface.GetIpcSubscriber<List<Vector3>, bool, object>("vnavmesh.Path.MoveTo")
            .InvokeAction(path.Result, false);
        moving = true;
        TraceCommand("nav-move");
    }

    private bool ApproachAndInteract(IGameObject target, float interactionRange = 3f, bool checkLineOfSight = true,
        bool houseDoor = false)
    {
        if (Vector3.DistanceSquared(Plugin.ObjectTable.LocalPlayer!.Position, target.Position) >
            interactionRange * interactionRange)
        {
            Approach(target.Position, houseDoor);
            return false;
        }
        StopMovement();
        var system = TargetSystem.Instance();
        if (system == null || target.Address == nint.Zero) return false;
        Plugin.TargetManager.Target = target;
        system->InteractWithObject((NativeObject*)target.Address, checkLineOfSight);
        return true;
    }

    private void StopMovement()
    {
        approachPath = null;
        if (!moving) return;
        moving = false;
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction();
            TraceCommand("nav-stop");
        }
        catch (Exception ex) { Plugin.Log.Verbose(ex, "潜水艦の移動を停止できませんでした。"); }
    }

    private bool ConfirmHouseEntry()
    {
        if (Plugin.TargetManager.Target?.EntityId != interactionTarget) return false;
        var addon = (AddonSelectYesno*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->PromptText == null ||
            addon->YesButton == null || !addon->YesButton->IsEnabled) return false;
        var expected = Plugin.DataManager.GetExcelSheet<Warp>().GetRow(131148).Question.ToString().Trim();
        if (expected.Length == 0 || !addon->PromptText->NodeText.ToString().Trim().Equals(expected, StringComparison.Ordinal))
            return false;
        addon->AtkUnitBase.FireCallbackInt(0);
        interactionTarget = 0;
        return true;
    }

    private static bool SelectMenu(params string[] entries)
    {
        var addon = (AddonSelectString*)Plugin.GameGui.GetAddonByName("SelectString").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || !addon->AtkUnitBase.IsReady) return false;
        var menu = &addon->PopupMenu.PopupMenu;
        if (menu->EntryNames == null) return false;
        for (var i = 0; i < menu->EntryCount; i++)
        {
            var text = menu->EntryNames[i].ToString().Trim();
            if (!entries.Contains(text, StringComparer.OrdinalIgnoreCase)) continue;
            addon->AtkUnitBase.FireCallbackInt(i);
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        Stop();
        if (RestorePending) RestoreRetainerAutomation(force: true);
        Plugin.Framework.Update -= Update;
    }
}
