using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using Dalamud.Hooking;
using Dalamud.Game.Addon.Events;
using Dalamud.Game.Addon.Events.EventDataTypes;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator : IDisposable
{
    private const int CurrentProtocol = 2;
    private const int Port = 47777;
    private static readonly IPAddress Group = IPAddress.Parse("239.255.77.77");
    private readonly Plugin plugin;
    private readonly ConcurrentDictionary<ulong, LinkedCharacterState> peers = new();
    private readonly ConcurrentQueue<LinkedCharacterState> receivedStates = new();
    private readonly Dictionary<(ulong ContentId, string Channel), uint> lastReceivedSequences = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly object senderLock = new();
    private readonly SmoothFollowController smoothFollow;
    private readonly FollowController followController;
    private readonly TravelCoordinator travelCoordinator = new();
    private readonly FollowStateMachine followState = new();
    private readonly AethernetEvidence aethernetEvidence = new();
    private DateTime lastAethernetSampleUtc;
    private bool cityJumpConfirmed;
    private bool residentialJumpConfirmed;
    private bool followBmrOwned;
    private bool rotationOwned;
    private long backendRetryAt;
    private long recoveryStartedAt;
    private long recoveryRequestAt;
    private ulong observedLeaderId;
    private DateTime travelHandoffUntilUtc;
    private long nextTakeoffAt;
    private int takeoffAttempts;
    public string FollowStatus => followState.State.ToString();
    private UdpClient? receiver;
    private UdpClient? sender;
    private Task? receiveTask;
    private DateTime lastBroadcastUtc;
    private DateTime lastFastStateBroadcastUtc;
    private int outboundSequence;
    private DateTime lastFollowUtc;
    private DateTime lastRideUtc;
    private DateTime smoothFollowTestUntilUtc;
    private DateTime pillionAttemptsStartedUtc;
    private int pillionAttemptCount;
    private bool mountedByRouletteFallback;
    private bool runtimeStopped;
    private bool vnavRecoveryActive;
    private Task<List<Vector3>>? pendingFollowPath;
    private CancellationTokenSource? followPathCancellation;
    private bool followPathFlying;
    private bool followPathIssued;
    private long lastFollowPathRequestAt;
    private Vector3 lastVnavDestination;
    private bool leaderWasInInteraction;
    private uint observedInteractionTargetDataId;
    private string observedInteractionTargetName = string.Empty;
    private Vector3 observedInteractionTargetPosition;
    private DateTime observedInteractionTargetUtc;
    private uint interactionSequence;
    private uint lastReceivedInteractionSequence;
    private uint pendingInteractionTargetDataId;
    private string pendingInteractionTargetName = string.Empty;
    private Vector3 pendingInteractionTargetPosition;
    private DateTime pendingInteractionExpiresUtc;
    private DateTime lastInteractionAttemptUtc;
    private DateTime linkedInteractionConfirmationExpiresUtc;
    private bool localCharacterUnavailable;
    private DateTime localCharacterReadySinceUtc;
    private bool combatAutomationActive;
    private CombatAutomationPlan? activeCombatPlan;
    private long nextCombatStartAt;
    private bool combatBmrActive;
    private DateTime? leaderCombatEndedUtc;
    private DateTime lastBarrierAttemptUtc;
    private uint lastLeaderOccultAetheryteId;
    private uint pendingOccultSourceId;
    private uint pendingOccultDestinationId;
    private bool occultSourceApproachActive;
    private DateTime pendingOccultExpiresUtc;
    private DateTime lastOccultAttemptUtc;
    private bool leaderWasCastingReturn;
    private DateTime localReturnIntentExpiresUtc;
    private volatile bool linkedReturnRequested;
    private DateTime returnConfirmationExpiresUtc;
    private DateTime lastTravelPromptCheckUtc;
    private DateTime lastDutyCommenceUtc;
    private DateTime lastTeleportAcceptUtc;
    private DateTime lastPartyInviteAcceptUtc;
    private DateTime lastReturnAttemptUtc;
    private DateTime lastTreasureInteractUtc;
    private DateTime lastGeneralTravelAttemptUtc;
    private DateTime pendingGeneralTravelExpiresUtc;
    private uint pendingGeneralAetheryteId;
    private byte pendingGeneralAetheryteSubIndex;
    private uint lastLeaderActiveAetheryteId;
    private uint lastLeaderActiveCustomAetheryteId;
    private uint lastLeaderResidentialAetheryteId;
    private uint lastLeaderTravelTerritoryType;
    private uint leaderCityTransitionSourceId;
    private DateTime leaderCityTransitionExpiresUtc;

    private readonly ZoneBoundaryEvidence boundaryEvidence = new();
    private uint pendingZoneSourceTerritory;
    private uint pendingZoneTargetTerritory;
    private ZoneBoundaryRoute? pendingZoneBoundary;
    private Vector3 zoneBoundaryLastWaypoint;
    private float zoneBoundaryBestDistance = float.PositiveInfinity;
    private long zoneBoundaryProgressAt = -1;
    private DateTime pendingZoneTransitionExpiresUtc;
    private bool zoneTransitionApproachActive;
    private bool leaderTravelBaselineReady;
    private uint queuedLeaderCityAetheryteId;
    private uint queuedLeaderResidentialAetheryteId;
    private DateTime queuedLeaderAethernetExpiresUtc;
    private int outboundTeleportReady;
    private uint outboundTeleportAetheryteId;
    private byte outboundTeleportSubIndex;
    private int outboundHousingReady;
    private ushort outboundHousingWorldId;
    private ushort outboundHousingTerritoryId;
    private byte outboundHousingWard;
    private byte outboundHousingPlot;
    private ulong outboundHousingHouseId;
    private DateTime pendingHousingTravelExpiresUtc;
    private ushort pendingHousingWorldId;
    private ushort pendingHousingTerritoryId;
    private byte pendingHousingWard;
    private byte pendingHousingPlot;
    private bool housingMovementActive;
    private bool housingMovementObservedBusy;
    private bool lifestreamBusyThisFrame;
    private DateTime housingMovementStartedUtc;
    private DateTime housingMovementResumeUtc;
    private Hook<UseActionDelegate>? useActionHook;
    private Hook<TeleportDelegate>? teleportHook;
    private IAddonEventHandle? demiReturnYesHandle;

    private unsafe delegate bool UseActionDelegate(ActionManager* manager, ActionType actionType,
        uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode,
        uint comboRouteId, bool* outOptAreaTargeted);
    private unsafe delegate bool TeleportDelegate(Telepo* telepo, uint aetheryteId, byte subIndex);

    private static readonly OccultAetheryte[] OccultAetherytes =
    [
        new(1252, 4944, 830.7f, -696.0f),
        new(1252, 4928, -173.0f, -611.1f),
        new(1252, 4929, -358.1f, -121.0f),
        new(1252, 4930, 306.9f, 305.7f),
        new(1252, 4947, -384.1f, 281.4f),
        new(1346, 5571, 880.0f, 880.1f),
        new(1346, 5576, 451.7f, 528.8f),
        new(1346, 5572, 357.7f, -554.3f),
        new(1346, 5573, -547.2f, 594.4f),
        new(1346, 5574, -388.6f, -440.5f),
        new(1346, 5575, -13.7f, -40.5f),
    ];

    internal CharacterLinkCoordinator(Plugin plugin)
    {
        this.plugin = plugin;
        smoothFollow = new SmoothFollowController();
        followController = new FollowController();
        TryHookActions();
        TryHookTeleport();
        TryHookDutyObjectInteraction();
        TryStartNetwork();
        Plugin.DutyState.DutyCompleted += ObserveLinkedRouletteCompletion;
        Plugin.Framework.Update += OnFrameworkUpdate;
    }

    public bool RuntimeStopped => runtimeStopped;
    public bool IsLeader => Plugin.PlayerState.ContentId != 0 &&
                            Plugin.PlayerState.ContentId == plugin.Configuration.LinkLeaderContentId;
    public string LastAction { get; private set; } = "待機中";
    public string DiagnosticMessage { get; private set; } = "未実行";
    public string CombatStatus { get; private set; } = "待機中";
    public string OccultTravelStatus { get; private set; } = "リーダーのエーテライト移動待ち";
    public string AreaSyncStatus { get; private set; } = "待機中";
    public string GeneralTravelStatus { get; private set; } = "リーダーの移動待ち";
    public string HousingTravelStatus { get; private set; } = "リーダーのFCハウステレポ待ち";
    public string TreasureStatus { get; private set; } = "近くの宝箱を監視中";
    public string WorldLinkStatus { get; private set; } = "同じワールドで待機";
    public bool IsLifestreamLoaded => IsPluginLoaded("Lifestream");
    public bool IsVnavmeshLoaded => IsPluginLoaded("vnavmesh");
    public LinkedCharacterState[] Peers => peers.Values
        .Where(x => DateTime.UtcNow - x.ReceivedAtUtc < TimeSpan.FromSeconds(5))
        .OrderBy(x => x.CharacterName).ToArray();

    private bool combatStackRequested;
    private bool followingCombatStack;

    internal bool SetCombatStack(bool enabled)
    {
        if (sender is null || !IsLocalCharacterReady() || !IsLeader || runtimeStopped ||
            !plugin.Configuration.LinkEnabled || Plugin.ClientState.IsPvP)
            return false;
        combatStackRequested = enabled;
        BroadcastFastState();
        return true;
    }

    private bool UpdateCombatStack(LinkedCharacterState leader)
    {
        if (!leader.CombatStackRequested || Plugin.ClientState.IsPvP ||
            !(leader.InCombat || Plugin.Condition[ConditionFlag.InCombat]))
        {
            if (followingCombatStack) smoothFollow.Stop();
            followingCombatStack = false;
            return false;
        }
        followingCombatStack = true;
        // Normal combat control resumes on the first update after OFF.
        if (combatBmrActive || combatRecovery) StopCombatAutomation();
        StopBmrFollow();
        StopVnavRecovery();
        if (IsBlocked() || Plugin.ObjectTable.LocalPlayer is not { } local ||
            !TryGetLeaderObject(out _, out var target))
        {
            smoothFollow.Stop();
            LastAction = "集合指示：移動可能になるまで待機";
            return true;
        }
        var delta = target.Position - local.Position;
        delta.Y = 0;
        if (delta.LengthSquared() > 1f)
        {
            smoothFollow.Follow(delta);
            LastAction = "集合指示：リーダーへ接近中";
        }
        else
        {
            smoothFollow.Stop();
            LastAction = "集合指示：リーダーの位置で待機";
        }
        return true;
    }

    public void EmergencyStop()
    {
        combatStackRequested = false;
        SuspendFollowInput();
        runtimeStopped = true;
        ResetDutySectionReceiver();
        if (pendingZoneTargetTerritory != 0)
            ResetZoneBoundaryApproach();
        RestoreBmrCombatDistance();
        StopLinkedRoulette();
        ResetFollowerBmrStartup();
        ResetDutyExitSync();
        StopBmrFollow();
        followController.Reset();
        smoothFollow.Stop();
        StopVnavRecovery();
        LastAction = "緊急停止中";
        StopCombatAutomation();
        BroadcastControl("stop");
    }

    public void Resume()
    {
        runtimeStopped = false;
        LastAction = "待機中";
        CombatStatus = "待機中";
        BroadcastControl("resume");
    }

    private void SuspendFollowInput()
    {
        followingCombatStack = false;
        smoothFollowTestUntilUtc = default;
        smoothFollow.Suspend();
    }

    public void SettingsChanged()
    {
        if (!plugin.Configuration.LinkEnabled) SuspendFollowInput();
        ReleaseFollowMovement();
        StopCombatAutomation();
        plugin.SaveSharedSettings();
    }

    public void NotifySharedConfigurationChanged(long revision)
    {
        if (revision <= 0 || sender is null)
            return;
        try
        {
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "configrevision",
                ContentId = Plugin.PlayerState.ContentId,
                SharedConfigurationRevision = revision,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
            {
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "共有設定の更新通知を送信できませんでした。");
        }
    }


    public void TestFollow()
    {
        if (!plugin.Configuration.LinkEnabled || runtimeStopped)
        {
            LastAction = "追従テストには連携を開始してください。";
            return;
        }
        if (!TryGetLeaderObject(out var leader, out var leaderObject))
            return;
        smoothFollow.Follow(leaderObject.Position - Plugin.ObjectTable.LocalPlayer!.Position);
        smoothFollowTestUntilUtc = DateTime.UtcNow.AddSeconds(3);
        LastAction = "追従テスト実行";
        DiagnosticMessage = $"対象：{leader.CharacterName} → 滑らか追従入力を開始";
    }

    public void TestRidePillion()
    {
        if (!TryGetLeaderObject(out var leader, out var leaderObject))
            return;
        if (TryRidePillion(leaderObject))
        {
            LastAction = "相乗りテスト実行";
            DiagnosticMessage = $"対象：{leader.CharacterName} → 相乗り要求済み";
        }
    }

    public void PlayEmote(ushort emoteId, ulong targetContentId)
    {
        if (emoteId == 0 || targetContentId == 0)
            return;
        if (targetContentId == Plugin.PlayerState.ContentId)
        {
            plugin.Animations.PlayLocal(emoteId);
            return;
        }
        if (peers.ContainsKey(targetContentId))
            BroadcastEmote(emoteId, targetContentId);
    }

    public void MoveToLeader()
    {
        if (!TryGetLeader(out var leader, out var error))
        {
            WorldLinkStatus = error;
            return;
        }
        if (!IsLifestreamLoaded)
        {
            WorldLinkStatus = "Lifestreamが読み込まれていません";
            return;
        }
        if (!IsLocalCharacterReady() || IsBlocked())
        {
            WorldLinkStatus = "現在は移動を開始できません";
            return;
        }

        var currentWorld = Plugin.PlayerState.CurrentWorld.Value.Name.ToString();
        var destinationAetheryteId = GetTerritoryAetheryteId(leader.TerritoryType);
        var destinationName = destinationAetheryteId == 0 ? string.Empty : GetAetheryteName(destinationAetheryteId);
        if (!currentWorld.Equals(leader.WorldName, StringComparison.OrdinalIgnoreCase))
        {
            var command = string.IsNullOrWhiteSpace(destinationName)
                ? $"/li {leader.WorldName}"
                : $"/li {leader.WorldName}, tp {destinationName}";
            Plugin.CommandManager.ProcessCommand(command);
            WorldLinkStatus = string.IsNullOrWhiteSpace(destinationName)
                ? $"{leader.WorldName}へ移動開始（現在地へ直接移動できるエーテライトなし）"
                : $"{leader.WorldName} → {destinationName}へ移動開始";
            LastAction = "リーダーのワールドへ手動合流中";
            return;
        }
        if (leader.TerritoryType == Plugin.ClientState.TerritoryType)
        {
            WorldLinkStatus = "すでにリーダーと同じワールド・エリアです";
            return;
        }
        if (destinationAetheryteId == 0)
        {
            WorldLinkStatus = "リーダーのエリアに直接移動できるエーテライトがありません";
            return;
        }
        try
        {
            var accepted = Plugin.PluginInterface.GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport")
                .InvokeFunc(destinationAetheryteId, 0);
            WorldLinkStatus = accepted
                ? $"{destinationName}へ移動開始"
                : "Lifestreamが別の処理中です。少し待って再実行してください";
            if (accepted)
                LastAction = "リーダーのエリアへ手動合流中";
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "リーダーへの手動合流をLifestreamへ依頼できませんでした。");
            WorldLinkStatus = "Lifestream IPCへ接続できません";
        }
    }

    private bool TryGetLeader(out LinkedCharacterState leader, out string error)
    {
        if (IsLeader)
        {
            leader = null!;
            error = "このキャラクターはリーダーです";
            LastAction = error;
            return false;
        }
        if (!peers.TryGetValue(plugin.Configuration.LinkLeaderContentId, out leader!) ||
            DateTime.UtcNow - leader.ReceivedAtUtc > TimeSpan.FromSeconds(3))
        {
            error = "リーダーへ接続できていません";
            LastAction = error;
            return false;
        }
        error = string.Empty;
        return true;
    }

    private bool TryGetLeaderObject(out LinkedCharacterState leader,
        out Dalamud.Game.ClientState.Objects.Types.IGameObject leaderObject)
    {
        leaderObject = null!;
        if (!TryGetLeader(out leader, out _))
            return false;
        var leaderName = leader.CharacterName;
        var found = Plugin.ObjectTable.PlayerObjects.FirstOrDefault(x =>
            x.Name.TextValue.Equals(leaderName, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            LastAction = "リーダーが表示範囲外です";
            return false;
        }
        leaderObject = found;
        return true;
    }

    private void TryStartNetwork()
    {
        try
        {
            receiver = new UdpClient(AddressFamily.InterNetwork);
            receiver.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            receiver.ExclusiveAddressUse = false;
            receiver.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
            receiver.JoinMulticastGroup(Group, IPAddress.Loopback);

            sender = new UdpClient(AddressFamily.InterNetwork);
            sender.MulticastLoopback = true;
            sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 0);
            sender.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                IPAddress.Loopback.GetAddressBytes());
            receiveTask = ReceiveLoopAsync(cancellation.Token);
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "AltMateのローカル連携通信を開始できませんでした。");
            LastAction = "ローカル通信を開始できませんでした";
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken token)
    {
        if (receiver is null)
            return;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var result = await receiver.ReceiveAsync(token);
                var state = JsonSerializer.Deserialize<LinkedCharacterState>(result.Buffer);
                if (state is null || (state.Protocol != 1 && state.Protocol != CurrentProtocol) ||
                    !IsValidLinkKey(state.LinkKey))
                    continue;
                // Dalamudのゲーム状態と設定には受信スレッドから触れない。
                // Frameworkスレッド側で処理するため、ここではデータを積むだけにする。
                receivedStates.Enqueue(state);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                Plugin.Log.Verbose(exception, "AltMate連携パケットを読み取れませんでした。");
            }
        }
    }

    private bool IsValidLinkKey(string? receivedKey)
    {
        var expected = plugin.Configuration.LocalLinkKey;
        if (string.IsNullOrWhiteSpace(expected) || string.IsNullOrWhiteSpace(receivedKey))
            return false;
        var expectedBytes = System.Text.Encoding.UTF8.GetBytes(expected);
        var receivedBytes = System.Text.Encoding.UTF8.GetBytes(receivedKey);
        return expectedBytes.Length == receivedBytes.Length &&
               System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expectedBytes, receivedBytes);
    }

    private void OnFrameworkUpdate(IFramework framework)
    {
        AltMatePerf.ObserveFramework();
        using var diagnostic = AltMatePerf.Measure(AltMatePerfStage.LinkUpdate);
        // SmoothFollowの入力は短いTTLを持つ。追従更新が止まれば自動失効するため、
        // フレームごとのStopによる入力の途切れを発生させない。
        // ログアウト・キャラクター選択・エリア切替中は、ゲームオブジェクトや
        // ネイティブUIへ触れる処理を最優先で止める。予約済み操作も持ち越さない。
        var localReady = IsLocalCharacterReady();
        ObserveLocalDutySection(localReady);
        if (!localReady)
        {
            linkedFrameStage = LinkedFrameStage.Loading;
            sealedTransferHold.Reset();
            if (!Plugin.ClientState.IsLoggedIn)
                StopLinkedRoulette();
            UpdateBmrRoleDodge(false);
            ResetForLogout();
            return;
        }

        var now = DateTime.UtcNow;
        if (Plugin.Condition[ConditionFlag.RidingPillion])
        {
            // 相乗りが成立したら失敗回数を破棄する。降車直後はリーダーの乗車情報が
            // 遅れて届くことがあるため、次の乗車要求にも通常の再試行間隔を適用する。
            ResetPillionAttempts();
            lastRideUtc = now;
            mountedByRouletteFallback = false;
        }
        occultSourceApproachActive = false;
        zoneTransitionApproachActive = false;
        if (plugin.Configuration.LinkEnabled && !runtimeStopped && now < smoothFollowTestUntilUtc && TryGetLeaderObject(out _, out var testLeader) &&
            Plugin.ObjectTable.LocalPlayer is { } testLocal)
            smoothFollow.Follow(testLeader.Position - testLocal.Position);
        if (localCharacterUnavailable)
        {
            localCharacterUnavailable = false;
            localCharacterReadySinceUtc = now;
            LastAction = IsLeader ? "リーダーとして待機中" : "待機中";
        }

        // PlayerState.IsLoaded直後もExcel参照やObjectTableが安定しない場合があるため、
        // 1秒間は状態送信・ターゲット・ネイティブUI操作を再開しない。
        if (localCharacterReadySinceUtc != default &&
            now - localCharacterReadySinceUtc < TimeSpan.FromSeconds(1))
        {
            linkedFrameStage = LinkedFrameStage.Loading;
            return;
        }

        plugin.CheckSharedConfiguration();
        RefreshLeaderBinding();
        DrainReceivedStates();
        UpdateLeaderMovementObservation();
        UpdateLeaderInteractionBroadcast(now);
        FlushOutboundTeleport();
        FlushOutboundHousingTravel();

        UpdateTravelInterlock(now);
        if (now - lastFastStateBroadcastUtc >= TimeSpan.FromMilliseconds(100))
        {
            BroadcastFastState();
            lastFastStateBroadcastUtc = now;
        }
        if (now - lastBroadcastUtc >= TimeSpan.FromSeconds(1))
        {
            BroadcastState();
            lastBroadcastUtc = now;
            foreach (var stale in peers.Where(x => now - x.Value.ReceivedAtUtc > TimeSpan.FromSeconds(10)).Select(x => x.Key))
                peers.TryRemove(stale, out _);
        }

        UpdateNearbyTreasure(now);
        UpdateLimitBreak(now);
        UpdateTankStance(now);
        UpdateSageKardia(now);
        UpdateLinkedRoulette(now);

        if (!plugin.Configuration.LinkEnabled || runtimeStopped || !IsLeader) combatStackRequested = false;
        if (!plugin.Configuration.LinkEnabled || runtimeStopped || IsLeader)
        {
            linkedFrameStage = plugin.Configuration.LinkEnabled && !runtimeStopped && IsLeader ? LinkedFrameStage.Leader : LinkedFrameStage.Idle;
            boundaryEvidence.Reset();
            ResetDutySectionReceiver();
            if (pendingZoneTargetTerritory != 0)
                ResetZoneBoundaryApproach();
            sealedTransferHold.Reset();
            dutyFollowTrail.Reset();
            ClearPendingInteraction();
            linkedInteractionConfirmationExpiresUtc = default;
            ResetFollowerBmrStartup();
            UpdateBmrRoleDodge(false);
            ResetDutyExitSync();
            ddPullWaiting = false;
            ddPullGate.Update(false, false, 0, 0, 0, Environment.TickCount64);
            ReleaseFollowMovement();
            StopCombatAutomation();
            followState.Enter(FollowState.Idle);
            if (!plugin.Configuration.LinkEnabled || runtimeStopped || now >= smoothFollowTestUntilUtc)
                SuspendFollowInput();
            else if (now < smoothFollowTestUntilUtc &&
                TryGetLeaderObject(out _, out var manualLeader) && Plugin.ObjectTable.LocalPlayer is { } manualLocal)
                smoothFollow.Follow(manualLeader.Position - manualLocal.Position);
            return;
        }
        var inStableDutyTerritory = IsInStableDutyTerritory();
        if (!inStableDutyTerritory)
            ResetDutyExitSync();
        if (!TryGetLeader(out var leader, out _))
        {
            linkedFrameStage = LinkedFrameStage.WaitingForLeader;
            sealedTransferHold.Reset();
            dutyFollowTrail.Reset();
            ReleaseFollowMovement();
            StopCombatAutomation();
            UpdateBmrRoleDodge(false);
            followState.Enter(FollowState.AwaitingLeader);
            LastAction = "リーダーの通信・転送完了を待機中";
            return;
        }

        var currentWorld = Plugin.PlayerState.CurrentWorld.Value.Name.ToString();
        if (!leader.WorldName.Equals(currentWorld, StringComparison.OrdinalIgnoreCase))
        {
            linkedFrameStage = LinkedFrameStage.OtherWorld;
            sealedTransferHold.Reset();
            UpdateBmrRoleDodge(false);
            ClearCrossWorldAutomation();
            WorldLinkStatus = $"別ワールドのため連携停止：{currentWorld} / {leader.WorldName}";
            LastAction = "リーダーと別ワールドのため連携停止";
            return;
        }
        WorldLinkStatus = "同じワールド・連携可能";
        var differentTerritory = leader.TerritoryType != Plugin.ClientState.TerritoryType;
        if (differentTerritory)
        {
            // Retracing an exit is a separate job. Cancel ordinary follow input and
            // pending AltMate recovery before any planner or external-nav early return.
            ReleaseFollowMovement();
            StopCombatAutomation();
        }
        var probes = new LinkedFrameworkProbes(this, leader, now, inStableDutyTerritory, differentTerritory);
        linkedFrameStage = LinkedFramePriority.Resolve(ref probes);
        switch (linkedFrameStage)
        {
            case LinkedFrameStage.SealedTransfer:
                UpdateBmrRoleDodge(false);
                ReleaseFollowMovement();
                StopCombatAutomation();
                LastAction = AreaSyncStatus;
                return;
            case LinkedFrameStage.DutyExit:
                UpdateBmrRoleDodge(false);
                LastAction = AreaSyncStatus;
                return;
            case LinkedFrameStage.DutySection:
                UpdateBmrRoleDodge(false);
                return;
            case LinkedFrameStage.ExternalNavigation:
                smoothFollow.Stop();
                StopBmrFollow();
                StopCombatAutomation();
                followState.Enter(FollowState.Suspended);
                LastAction = "他のvnavmesh移動の完了待ち";
                return;
        }

        if (IsAutomationSuspended() || cityJumpConfirmed || residentialJumpConfirmed || now < travelHandoffUntilUtc || lifestreamBusyThisFrame || housingMovementActive ||
            leader.TerritoryType != Plugin.ClientState.TerritoryType)
        {
            linkedFrameStage = LinkedFrameStage.LinkedTravel;
            ReleaseFollowMovement();
            StopCombatAutomation();
        }
        else if (UpdateCombatStack(leader))
            return;
        else
            UpdateCombatAutomation(leader, now);
        UpdateAreaTransitionSync(leader, now);
        // クレセントのAethernetはPlaceNameId専用IPCを使うため、都市用の
        // AetheryteId検出より先にジョブ化する。
        UpdateOccultAethernetSync(leader, now);
        UpdateGeneralTravelSync(leader, now);
        UpdateHousingTravelSync(now);
        if (UpdateFollowerInteraction(now))
        {
            linkedFrameStage = LinkedFrameStage.Interaction;
            StopBmrFollow();
            StopVnavRecovery();
            return;
        }
        // An accepted IPC may become busy only on the next framework tick.
        lifestreamBusyThisFrame |= IsLifestreamBusy() || now < travelHandoffUntilUtc;
        RunFollowerAutomation(leader, now);
        if (zoneTransitionApproachActive)
            linkedFrameStage = LinkedFrameStage.BoundaryRoute;
        else if (lifestreamBusyThisFrame || housingMovementActive || occultSourceApproachActive ||
            cityJumpConfirmed || residentialJumpConfirmed || pendingGeneralAetheryteId != 0 ||
            pendingOccultDestinationId != 0)
            linkedFrameStage = LinkedFrameStage.LinkedTravel;
        else if (linkedFrameStage == LinkedFrameStage.Follow && (combatAutomationActive || ddPullWaiting))
            linkedFrameStage = LinkedFrameStage.Combat;
    }

    private void DrainReceivedStates()
    {
        using var diagnostic = AltMatePerf.Measure(AltMatePerfStage.LinkMessages);
        // 異常なパケット集中でも1フレームを占有しないよう上限を設ける。
        for (var count = 0; count < 128 && receivedStates.TryDequeue(out var state); count++)
        {
            if (state.Protocol >= CurrentProtocol && state.Sequence != 0 &&
                state.ContentId != 0 && !AcceptSequence(state.ContentId, state.Kind, state.Sequence))
                continue;

            switch (state.Kind)
            {
                case "stop":
                    followingCombatStack = false;
                    runtimeStopped = true;
                    ResetFollowerBmrStartup();
                    ResetDutyExitSync();
                    StopBmrFollow();
                    StopCombatAutomation();
                    followController.Reset();
                    smoothFollow.Stop();
                    StopVnavRecovery();
                    LastAction = "別クライアントから緊急停止";
                    continue;
                case "resume":
                    runtimeStopped = false;
                    LastAction = "待機中";
                    continue;
                case "settings":
                    // Unversioned snapshots can arrive after a newer shared-config revision.
                    continue;
                case "configrevision":
                    plugin.CheckSharedConfiguration(state.SharedConfigurationRevision);
                    RefreshLeaderBinding();
                    continue;
                case "emote":
                    if (state.TargetContentId == Plugin.PlayerState.ContentId && state.EmoteId != 0)
                        plugin.Animations.PlayLocal(state.EmoteId);
                    continue;
                case "jump":
                case "sprint":
                    ExecuteLinkedMovementAction(state);
                    continue;
                case "return":
                    if (state.ContentId == plugin.Configuration.LinkLeaderContentId)
                        linkedReturnRequested = true;
                    continue;
                case "interact":
                    if (plugin.Configuration.LinkEnabled && !runtimeStopped &&
                        plugin.Configuration.SyncLeaderInteractionEnabled &&
                        state.ContentId == plugin.Configuration.LinkLeaderContentId &&
                        (state.TerritoryType == 0 || state.TerritoryType == Plugin.ClientState.TerritoryType) &&
                        state.InteractionSequence != 0 &&
                        state.InteractionSequence != lastReceivedInteractionSequence)
                    {
                        lastReceivedInteractionSequence = state.InteractionSequence;
                        pendingInteractionTerritory = state.TerritoryType;
                        pendingDutyObjectInteraction = state.DutyObjectInteraction;
                        pendingInteractionTargetDataId = state.InteractionTargetDataId;
                        pendingInteractionTargetName = state.InteractionTargetName;
                        pendingInteractionTargetPosition = new Vector3(
                            state.InteractionTargetX, state.InteractionTargetY, state.InteractionTargetZ);
                        pendingInteractionExpiresUtc = DateTime.UtcNow.AddSeconds(
                            pendingDutyObjectInteraction ? 40 :
                            IsOccultAetherytePosition(Plugin.ClientState.TerritoryType,
                                pendingInteractionTargetPosition) ? 60 : 15);
                    }
                    continue;
                case "teleport":
                    if (state.ContentId == plugin.Configuration.LinkLeaderContentId &&
                        state.DestinationAetheryteId != 0)
                    {
                        pendingGeneralAetheryteId = state.DestinationAetheryteId;
                        pendingGeneralAetheryteSubIndex = state.DestinationSubIndex;
                        pendingGeneralTravelExpiresUtc = DateTime.UtcNow.AddSeconds(45);
                        GeneralTravelStatus = $"通常テレポを受信：{GetAetheryteName(state.DestinationAetheryteId)}";
                    }
                    continue;
                case "housing":
                    if (state.ContentId == plugin.Configuration.LinkLeaderContentId &&
                        state.HousingWorldId != 0 && state.HousingWard != 0 && state.HousingPlot != 0)
                    {
                        pendingHousingWorldId = state.HousingWorldId;
                        pendingHousingTerritoryId = state.HousingTerritoryId;
                        pendingHousingWard = state.HousingWard;
                        pendingHousingPlot = state.HousingPlot;
                        pendingHousingTravelExpiresUtc = DateTime.UtcNow.AddSeconds(90);
                        pendingGeneralAetheryteId = 0;
                        HousingTravelStatus = $"FCハウス移動を受信：{FormatHousingAddress(state.HousingWorldId, state.HousingTerritoryId, state.HousingWard, state.HousingPlot)}";
                    }
                    continue;
            }

            if (state.ContentId == 0 || state.ContentId == Plugin.PlayerState.ContentId)
                continue;
            state.ReceivedAtUtc = DateTime.UtcNow;
            if ((state.Kind is "state" or "faststate") && state.ContentId == plugin.Configuration.LinkLeaderContentId &&
                state.TerritoryType == Plugin.ClientState.TerritoryType && plugin.Configuration.LinkEnabled &&
                plugin.Configuration.SyncZoneBoundaryEnabled && !runtimeStopped &&
                string.Equals(state.WorldName, Plugin.PlayerState.CurrentWorld.Value.Name.ToString(), StringComparison.OrdinalIgnoreCase))
                boundaryEvidence.ObserveSource(Plugin.ClientState.TerritoryType, state.TerritoryType,
                    new Vector3(state.X, state.Y, state.Z), Environment.TickCount64,
                    state.InDuty || state.CastActionId is 5 or 6);
            ObserveLeaderDutySectionPacket(state);
            if (state.Kind == "faststate" && peers.TryGetValue(state.ContentId, out var existing))
                MergeFastState(existing, state);
            else
                peers[state.ContentId] = state;
        }
    }

    private bool AcceptSequence(ulong contentId, string kind, uint sequence)
    {
        var channel = kind is "state" or "faststate" ? "movement" : kind;
        var key = (contentId, channel);
        if (!lastReceivedSequences.TryGetValue(key, out var previous))
        {
            lastReceivedSequences[key] = sequence;
            return true;
        }

        // Signed subtraction keeps wrap-around ordering correct for a 32-bit counter.
        if (unchecked((int)(sequence - previous)) <= 0)
            return false;
        lastReceivedSequences[key] = sequence;
        return true;
    }

    private static void MergeFastState(LinkedCharacterState target, LinkedCharacterState fast)
    {
        target.Protocol = fast.Protocol;
        target.Sequence = fast.Sequence;
        target.CharacterName = fast.CharacterName;
        target.WorldName = fast.WorldName;
        target.TerritoryType = fast.TerritoryType;
        target.PlayerObjectId = fast.PlayerObjectId;
        target.X = fast.X;
        target.Y = fast.Y;
        target.Z = fast.Z;
        target.Rotation = fast.Rotation;
        target.InCombat = fast.InCombat;
        target.CombatStackRequested = fast.CombatStackRequested;
        target.Mounted = fast.Mounted;
        target.RidingPillion = fast.RidingPillion;
        target.LinkEnabled = fast.LinkEnabled;
        target.LeaderContentId = fast.LeaderContentId;
        target.AutoFollow = fast.AutoFollow;
        target.CombatLinkEnabled = fast.CombatLinkEnabled;
        target.SyncDutyCommenceEnabled = fast.SyncDutyCommenceEnabled;
        target.Flying = fast.Flying;
        target.InDuty = fast.InDuty;
        target.DutySectionGeneration = fast.DutySectionGeneration;
        target.DutySectionLoading = fast.DutySectionLoading;
        target.CastActionType = fast.CastActionType;
        target.CastActionId = fast.CastActionId;
        target.ReceivedAtUtc = fast.ReceivedAtUtc;
    }

    private unsafe void UpdateNearbyTreasure(DateTime now)
    {
        if (!plugin.Configuration.AutoOpenNearbyTreasureEnabled ||
            !IsOccultTerritory(Plugin.ClientState.TerritoryType))
        {
            TreasureStatus = plugin.Configuration.AutoOpenNearbyTreasureEnabled
                ? "クレセントアイル内で待機"
                : "無効";
            return;
        }
        if (Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
                ConditionFlag.InCombat, ConditionFlag.Unconscious, ConditionFlag.Occupied,
                ConditionFlag.OccupiedInEvent, ConditionFlag.Casting, ConditionFlag.Casting87) ||
            now - lastTreasureInteractUtc < TimeSpan.FromMilliseconds(750))
            return;

        var local = Plugin.ObjectTable.LocalPlayer;
        if (local is null)
            return;

        var treasure = Plugin.ObjectTable
            .Where(o => o.IsValid() && !o.IsDead &&
                        Vector2.Distance(new Vector2(local.Position.X, local.Position.Z),
                            new Vector2(o.Position.X, o.Position.Z)) <= 2f)
            .Where(o =>
            {
                var native = (GameObject*)(void*)o.Address;
                return native != null && native->ObjectKind == ObjectKind.Treasure &&
                       native->GetIsTargetable();
            })
            .OrderBy(o => Vector2.Distance(new Vector2(local.Position.X, local.Position.Z),
                new Vector2(o.Position.X, o.Position.Z)))
            .FirstOrDefault();
        if (treasure is null)
        {
            TreasureStatus = "近くの宝箱を監視中";
            return;
        }

        var treasureNative = (GameObject*)(void*)treasure.Address;
        var targetSystem = TargetSystem.Instance();
        if (targetSystem == null)
            return;
        lastTreasureInteractUtc = now;
        targetSystem->InteractWithObject(treasureNative, false);
        TreasureStatus = $"宝箱を開けました（{treasure.Name.TextValue}）";
    }

    private void UpdateAreaTransitionSync(LinkedCharacterState leader, DateTime now)
    {
        // GeneralAction 8 (Return) points to Action row 6 while casting.
        var leaderCastingReturn = leader.CastActionId == 6;
        if (plugin.Configuration.SyncReturnEnabled && IsOccultTerritory(leader.TerritoryType) &&
            leader.TerritoryType == Plugin.ClientState.TerritoryType &&
            (linkedReturnRequested || (leaderCastingReturn && !leaderWasCastingReturn)) &&
            !Plugin.Condition[ConditionFlag.Casting] && !IsBlocked() &&
            now - lastReturnAttemptUtc >= TimeSpan.FromSeconds(1))
        {
            lastReturnAttemptUtc = now;
            if (Plugin.Condition[ConditionFlag.Mounted])
            {
                ExecuteGeneralAction(23);
                AreaSyncStatus = "デミデジョンのためマウント解除";
                return;
            }
            if (ExecuteReturn())
            {
                linkedReturnRequested = false;
                returnConfirmationExpiresUtc = now.AddSeconds(12);
                AreaSyncStatus = "リーダーに合わせてデミデジョンを開始";
            }
            else
            {
                AreaSyncStatus = "デジョンの実行に失敗";
            }
        }
        leaderWasCastingReturn = leaderCastingReturn;

        if (now - lastTravelPromptCheckUtc < TimeSpan.FromMilliseconds(250))
            return;
        lastTravelPromptCheckUtc = now;

        if (plugin.Configuration.SyncReturnEnabled && now <= returnConfirmationExpiresUtc)
            TryAcceptReturnConfirmation();
        if (plugin.Configuration.SyncDutyCommenceEnabled &&
            now - lastDutyCommenceUtc >= TimeSpan.FromSeconds(2))
            TryCommenceDuty(now);
        if (plugin.Configuration.SyncTeleportInvitationEnabled &&
            now - lastTeleportAcceptUtc >= TimeSpan.FromSeconds(2))
            TryAcceptTeleportInvitation(now);
        if (plugin.Configuration.AutoAcceptPartyInviteEnabled &&
            now - lastPartyInviteAcceptUtc >= TimeSpan.FromSeconds(2))
            TryAcceptPartyInvitation(now);
    }

    public unsafe void OnSelectYesnoOpened(AddonArgs args)
    {
        var addon = (AddonSelectYesno*)args.Addon.Address;
        if (addon == null || addon->PromptText == null || addon->YesButton == null ||
            addon->YesButton->OwnerNode == null)
            return;

        if (!IsLeader && plugin.Configuration.LinkEnabled && !runtimeStopped &&
            plugin.Configuration.SyncLeaderInteractionEnabled &&
            DateTime.UtcNow <= linkedInteractionConfirmationExpiresUtc)
        {
            // Leave this exact game prompt to its own setting and context checks.
            if (MatchesSealedAreaTransferPrompt(addon->PromptText->NodeText.ToString()))
                return;
            if (dutyObjectConfirmationTarget.Length > 0 &&
                (Plugin.ClientState.TerritoryType != dutyObjectConfirmationTerritory ||
                 !addon->PromptText->NodeText.ToString().Contains(dutyObjectConfirmationTarget,
                     StringComparison.OrdinalIgnoreCase)))
                return;
            addon->AtkUnitBase.FireCallbackInt(0);
            linkedInteractionConfirmationExpiresUtc = DateTime.MinValue;
            dutyObjectConfirmationTarget = string.Empty;
            LastAction = "リーダーと同じ移動確認を承認";
            return;
        }

        if (!IsLeader || !plugin.Configuration.SyncReturnEnabled ||
            !IsOccultTerritory(Plugin.ClientState.TerritoryType) ||
            DateTime.UtcNow > localReturnIntentExpiresUtc)
            return;

        if (!ContainsReturnPrompt(addon->PromptText->NodeText.ToString()))
            return;

        demiReturnYesHandle = Plugin.AddonEventManager.AddEvent(
            (nint)addon, (nint)addon->YesButton->OwnerNode,
            AddonEventType.ButtonClick, OnLeaderDemiReturnConfirmed);
        AreaSyncStatus = "リーダーのデミデジョン確認待ち";
    }

    public void OnSelectYesnoClosed()
    {
        if (demiReturnYesHandle is null)
            return;
        Plugin.AddonEventManager.RemoveEvent(demiReturnYesHandle);
        demiReturnYesHandle = null;
    }

    private void OnLeaderDemiReturnConfirmed(AddonEventType _, AddonEventData __)
    {
        BroadcastControl("return", Plugin.PlayerState.ContentId);
        localReturnIntentExpiresUtc = DateTime.MinValue;
        AreaSyncStatus = "リーダーが確認・フォロワーへデミデジョン指示を送信";
    }

    private static unsafe bool ExecuteReturn()
    {
        try
        {
            var actionManager = ActionManager.Instance();
            return actionManager != null && actionManager->UseAction(ActionType.GeneralAction, 8);
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "デジョンを実行できませんでした。");
            return false;
        }
    }

    private static unsafe bool ExecuteGeneralAction(uint id)
    {
        var actionManager = ActionManager.Instance();
        return actionManager != null && actionManager->UseAction(ActionType.GeneralAction, id);
    }

    private unsafe void TryHookActions()
    {
        try
        {
            useActionHook = Plugin.InteropProvider.HookFromAddress<UseActionDelegate>(
                (nint)ActionManager.MemberFunctionPointers.UseAction, UseActionDetour);
            useActionHook.Enable();
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "ジャンプ・スプリント・デミデジョン操作の監視を開始できませんでした。");
        }
    }

    private unsafe void TryHookTeleport()
    {
        try
        {
            teleportHook = Plugin.InteropProvider.HookFromAddress<TeleportDelegate>(
                (nint)Telepo.MemberFunctionPointers.Teleport, TeleportDetour);
            teleportHook.Enable();
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "通常テレポの監視を開始できませんでした。");
        }
    }

    private unsafe bool TeleportDetour(Telepo* telepo, uint aetheryteId, byte subIndex)
    {
        TeleportInfo? housingDestination = null;
        try
        {
            if (telepo != null && Plugin.ObjectTable.LocalPlayer is not null)
            {
                // Telepo.Teleport のフック内で一覧を更新すると、内部処理へ再入する恐れがある。
                // 選択された時点の一覧からFCハウス情報を特定する。
                for (var i = 0; i < telepo->TeleportList.Count; i++)
                {
                    var info = telepo->TeleportList[i];
                    if (info.AetheryteId == aetheryteId && info.SubIndex == subIndex &&
                        info.EstateType == EstateType.FreeCompanyEstate &&
                        info.HouseId.Id != 0)
                    {
                        housingDestination = info;
                        break;
                    }
                }
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "FCハウステレポ情報を取得できませんでした。");
        }

        var result = teleportHook!.Original(telepo, aetheryteId, subIndex);
        try
        {
            if (result && IsLeader && plugin.Configuration.SyncFreeCompanyEstateEnabled &&
                housingDestination is { } housing)
            {
                outboundHousingWorldId = housing.HouseId.WorldId;
                outboundHousingTerritoryId = housing.HouseId.TerritoryTypeId != 0
                    ? housing.HouseId.TerritoryTypeId
                    : housing.TerritoryId;
                outboundHousingWard = GetHousingWard(housing);
                outboundHousingPlot = GetHousingPlot(housing);
                outboundHousingHouseId = housing.HouseId.Id;
                Interlocked.Exchange(ref outboundHousingReady, 1);
            }
            else if (result && IsLeader && plugin.Configuration.SyncRegularTeleportEnabled && aetheryteId != 0)
            {
                outboundTeleportAetheryteId = aetheryteId;
                outboundTeleportSubIndex = subIndex;
                Interlocked.Exchange(ref outboundTeleportReady, 1);
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "通常テレポの通知を予約できませんでした。");
        }
        return result;
    }

    private void FlushOutboundTeleport()
    {
        if (Interlocked.Exchange(ref outboundTeleportReady, 0) == 0)
            return;
        BroadcastTravel("teleport", outboundTeleportAetheryteId, outboundTeleportSubIndex);
        GeneralTravelStatus = $"通常テレポを共有：{GetAetheryteName(outboundTeleportAetheryteId)}";
    }

    private void FlushOutboundHousingTravel()
    {
        if (Interlocked.Exchange(ref outboundHousingReady, 0) == 0)
            return;
        BroadcastHousingTravel(outboundHousingWorldId, outboundHousingTerritoryId,
            outboundHousingWard, outboundHousingPlot, outboundHousingHouseId);
        HousingTravelStatus = $"FCハウス移動を共有：{FormatHousingAddress(outboundHousingWorldId, outboundHousingTerritoryId, outboundHousingWard, outboundHousingPlot)}";
    }

    private unsafe bool UseActionDetour(ActionManager* manager, ActionType actionType,
        uint actionId, ulong targetId, uint extraParam, ActionManager.UseActionMode mode,
        uint comboRouteId, bool* outOptAreaTargeted)
    {
        try
        {
            // クレセントアイルの「デミデジョン」も入力段階ではGeneralAction 8。
            if (IsLeader && plugin.Configuration.SyncReturnEnabled &&
                IsOccultTerritory(Plugin.ClientState.TerritoryType) &&
                actionType == ActionType.GeneralAction && actionId == 8)
            {
                localReturnIntentExpiresUtc = DateTime.UtcNow.AddSeconds(15);
                AreaSyncStatus = "リーダーのデミデジョン確認待ち";
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "デミデジョン操作を通知できませんでした。");
        }
        var accepted = useActionHook!.Original(manager, actionType, actionId, targetId, extraParam,
            mode, comboRouteId, outOptAreaTargeted);
        if (accepted)
        {
            try
            {
                var movementAction = MovementActionSync.Classify(actionType == ActionType.GeneralAction,
                    actionType == ActionType.Action, actionId);
                BroadcastMovementAction(movementAction);
            }
            catch (Exception exception)
            {
                Plugin.Log.Verbose(exception, "ジャンプ・スプリント操作を連携できませんでした。");
            }
        }
        return accepted;
    }

    private unsafe void TryAcceptReturnConfirmation()
    {
        var addon = (AddonSelectYesno*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->PromptText == null)
            return;
        var prompt = addon->PromptText->NodeText.ToString();
        if (!ContainsReturnPrompt(prompt))
            return;
        addon->AtkUnitBase.FireCallbackInt(0);
        returnConfirmationExpiresUtc = DateTime.MinValue;
        AreaSyncStatus = "デジョン確認を承認";
    }

    private unsafe void TryCommenceDuty(DateTime now)
    {
        var addon = (AddonContentsFinderConfirm*)Plugin.GameGui
            .GetAddonByName("ContentsFinderConfirm").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->CommenceButton == null ||
            !addon->CommenceButton->IsEnabled)
            return;

        addon->AtkUnitBase.Focus();
        var values = stackalloc AtkValue[1];
        values[0].Type = AtkValueType.Int;
        values[0].Int = 8;
        addon->AtkUnitBase.FireCallback(1, values);
        lastDutyCommenceUtc = now;
        AreaSyncStatus = "コンテンツ突入を承認";
    }

    private unsafe void TryAcceptTeleportInvitation(DateTime now)
    {
        var addon = (AddonSelectYesno*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->PromptText == null ||
            addon->YesButton == null || !addon->YesButton->IsEnabled)
            return;
        var prompt = addon->PromptText->NodeText.ToString();
        if (!ContainsTeleportInvitation(prompt))
            return;

        addon->AtkUnitBase.FireCallbackInt(0);
        lastTeleportAcceptUtc = now;
        AreaSyncStatus = "テレポ勧誘を承認";
    }

    private unsafe void TryAcceptPartyInvitation(DateTime now)
    {
        var addon = (AddonSelectYesno*)Plugin.GameGui.GetAddonByName("SelectYesno").Address;
        if (addon == null || !addon->AtkUnitBase.IsVisible || addon->PromptText == null ||
            addon->YesButton == null || !addon->YesButton->IsEnabled)
            return;
        var prompt = addon->PromptText->NodeText.ToString();
        if (!ContainsPartyInvitation(prompt))
            return;

        addon->AtkUnitBase.FireCallbackInt(0);
        lastPartyInviteAcceptUtc = now;
        AreaSyncStatus = "PT招待を承認";
    }

    private static bool ContainsReturnPrompt(string prompt)
    {
        // SelectYesnoは共通画面なので、誤承認を防ぐため表示言語ごとの語句を確認する。
        // 内部状態や処理分岐には翻訳済みのUI表示文字列を使用しない。
        var normalized = prompt.Trim();
        return ContainsAny(normalized, "デジョン", "デミデジョン", "帰還") ||
               (ContainsAny(normalized, "開始地点") && ContainsAny(normalized, "戻ります", "戻る")) ||
               ContainsAny(normalized, "Return", "Demi-Return", "starting point");
    }

    private static bool ContainsTeleportInvitation(string prompt)
    {
        var hasTeleport = ContainsAny(prompt, "テレポ", "teleport");
        var looksLikeInvitation = ContainsAny(prompt, "一緒", "勧誘", "invitation", "party member", "join");
        return hasTeleport && looksLikeInvitation;
    }

    private static bool ContainsPartyInvitation(string prompt)
    {
        var hasParty = ContainsAny(prompt, "パーティ", "party");
        var looksLikeInvitation = ContainsAny(prompt, "誘われ", "招待", "参加します", "よろしいですか", "invited", "invitation", "join");
        return hasParty && looksLikeInvitation && !ContainsAny(prompt, "テレポ", "teleport");
    }

    private static bool ContainsAny(string value, params string[] candidates) =>
        candidates.Any(candidate => value.Contains(candidate, StringComparison.OrdinalIgnoreCase));

    private void UpdateGeneralTravelSync(LinkedCharacterState leader, DateTime now)
    {
        if (!plugin.Configuration.SyncRegularTeleportEnabled &&
            !plugin.Configuration.SyncCityAethernetEnabled &&
            !plugin.Configuration.SyncResidentialAethernetEnabled &&
            !plugin.Configuration.SyncZoneBoundaryEnabled)
        {
            GeneralTravelStatus = "無効";
            leaderTravelBaselineReady = false;
            boundaryEvidence.Reset();
            travelCoordinator.Cancel(TravelJobKind.CityAethernet);
            ResetZoneBoundaryApproach();
            return;
        }

        var newTravelSample = lastAethernetSampleUtc != leader.ReceivedAtUtc;
        if (newTravelSample)
        {
            lastAethernetSampleUtc = leader.ReceivedAtUtc;
            aethernetEvidence.Observe(leader.TerritoryType,
                new Vector3(leader.X, leader.Y, leader.Z), Environment.TickCount64);
        }
        if (!leaderTravelBaselineReady)
        {
            lastLeaderActiveAetheryteId = leader.ActiveAetheryteId;
            lastLeaderActiveCustomAetheryteId = leader.ActiveCustomAetheryteId;
            lastLeaderResidentialAetheryteId = leader.ActiveResidentialAetheryteId;
            lastLeaderTravelTerritoryType = leader.TerritoryType;
            leaderTravelBaselineReady = true;
        }
        else
        {
            var allowCityAethernet = !IsOccultTerritory(leader.TerritoryType);
            if (!allowCityAethernet)
            {
                queuedLeaderCityAetheryteId = 0;
                queuedLeaderResidentialAetheryteId = 0;
                travelCoordinator.Cancel(TravelJobKind.CityAethernet);
            }
            var leaderTerritoryChanged = leader.TerritoryType != lastLeaderTravelTerritoryType;
            if (leaderTerritoryChanged)
            {
                leaderCityTransitionSourceId = lastLeaderActiveCustomAetheryteId != 0
                    ? lastLeaderActiveCustomAetheryteId
                    : lastLeaderActiveAetheryteId;
                leaderCityTransitionExpiresUtc = now.AddSeconds(15);
                ResetZoneBoundaryApproach();
                if (plugin.Configuration.SyncZoneBoundaryEnabled && pendingGeneralAetheryteId == 0 &&
                    pendingHousingWorldId == 0 && !housingMovementActive && !leader.InDuty &&
                    leader.CastActionId is not (5 or 6) &&
                    Plugin.ClientState.TerritoryType == lastLeaderTravelTerritoryType)
                {
                    if (boundaryEvidence.TryCreate(lastLeaderTravelTerritoryType, leader.TerritoryType,
                            Environment.TickCount64, out var route) && route is not null)
                    {
                        pendingZoneSourceTerritory = lastLeaderTravelTerritoryType;
                        pendingZoneTargetTerritory = leader.TerritoryType;
                        pendingZoneBoundary = route;
                        pendingZoneTransitionExpiresUtc = now.AddSeconds(45);
                        travelCoordinator.Schedule(new TravelJob(
                            TravelJobKind.ZoneBoundary, now, pendingZoneTransitionExpiresUtc,
                            SourceTerritory: pendingZoneSourceTerritory,
                            TargetTerritory: pendingZoneTargetTerritory,
                            TargetPosition: route.End));
                        Plugin.Log.Information("[AltMate ZoneBoundary] following {Count} leader waypoints {Source} -> {Destination}",
                            route.Count, pendingZoneSourceTerritory, pendingZoneTargetTerritory);
                    }
                    else
                    {
                        GeneralTravelStatus = "エリア境界：リーダーの移動経路を取得できませんでした";
                        Plugin.Log.Information("[AltMate ZoneBoundary] uncertain route {Source} -> {Destination}; wait",
                            lastLeaderTravelTerritoryType, leader.TerritoryType);
                    }
                }
            }

            if (allowCityAethernet && plugin.Configuration.SyncResidentialAethernetEnabled && leader.ActiveResidentialAetheryteId != 0 &&
                leader.ActiveResidentialAetheryteId != lastLeaderResidentialAetheryteId)
            {
                queuedLeaderResidentialAetheryteId = leader.ActiveResidentialAetheryteId;
                queuedLeaderAethernetExpiresUtc = now.AddSeconds(12);
                travelCoordinator.Schedule(new TravelJob(
                    TravelJobKind.CityAethernet, now, queuedLeaderAethernetExpiresUtc,
                    DestinationId: queuedLeaderResidentialAetheryteId));
            }
            if (allowCityAethernet && plugin.Configuration.SyncCityAethernetEnabled && leader.ActiveCustomAetheryteId != 0 &&
                leader.ActiveCustomAetheryteId != lastLeaderActiveCustomAetheryteId)
            {
                queuedLeaderCityAetheryteId = leader.ActiveCustomAetheryteId;
                queuedLeaderAethernetExpiresUtc = now.AddSeconds(12);
                travelCoordinator.Schedule(new TravelJob(
                    TravelJobKind.CityAethernet, now, queuedLeaderAethernetExpiresUtc,
                    DestinationId: queuedLeaderCityAetheryteId));
            }
            else if (allowCityAethernet && plugin.Configuration.SyncCityAethernetEnabled && leader.ActiveAetheryteId != 0 &&
                     leader.ActiveAetheryteId != lastLeaderActiveAetheryteId)
            {
                queuedLeaderCityAetheryteId = leader.ActiveAetheryteId;
                queuedLeaderAethernetExpiresUtc = now.AddSeconds(12);
                travelCoordinator.Schedule(new TravelJob(
                    TravelJobKind.CityAethernet, now, queuedLeaderAethernetExpiresUtc,
                    DestinationId: queuedLeaderCityAetheryteId));
            }
            if (aethernetEvidence.HasJump(Environment.TickCount64))
            {
                cityJumpConfirmed |= queuedLeaderCityAetheryteId != 0;
                residentialJumpConfirmed |= queuedLeaderResidentialAetheryteId != 0;
            }
            var cityTransitionDetected = now <= leaderCityTransitionExpiresUtc &&
                queuedLeaderCityAetheryteId != 0 && leaderCityTransitionSourceId != 0 &&
                IsSameAethernetGroup(leaderCityTransitionSourceId, queuedLeaderCityAetheryteId);

            if (!IsBlocked() && plugin.Configuration.SyncResidentialAethernetEnabled &&
                leader.TerritoryType == Plugin.ClientState.TerritoryType &&
                residentialJumpConfirmed &&
                queuedLeaderResidentialAetheryteId != 0 &&
                now <= queuedLeaderAethernetExpiresUtc &&
                travelCoordinator.CanRun(TravelJobKind.CityAethernet, now))
            {
                travelCoordinator.RecordAttempt(TravelJobKind.CityAethernet);
                if (TryRequestAethernet("Lifestream.HousingAethernetTeleportById",
                        queuedLeaderResidentialAetheryteId, "住宅街", now))
                {
                    queuedLeaderResidentialAetheryteId = 0;
                    residentialJumpConfirmed = false;
                    aethernetEvidence.Consume();
                    travelCoordinator.Complete(TravelJobKind.CityAethernet);
                }
            }
            else if (!IsBlocked() && plugin.Configuration.SyncCityAethernetEnabled &&
                     (cityJumpConfirmed || cityTransitionDetected) &&
                     queuedLeaderCityAetheryteId != 0 &&
                     now <= queuedLeaderAethernetExpiresUtc &&
                     travelCoordinator.CanRun(TravelJobKind.CityAethernet, now))
            {
                travelCoordinator.RecordAttempt(TravelJobKind.CityAethernet);
                if (TryRequestAethernet("Lifestream.AethernetTeleportById",
                        queuedLeaderCityAetheryteId, "都市内", now))
                {
                    queuedLeaderCityAetheryteId = 0;
                    cityJumpConfirmed = false;
                    aethernetEvidence.Consume();
                    leaderCityTransitionExpiresUtc = DateTime.MinValue;
                    travelCoordinator.Complete(TravelJobKind.CityAethernet);
                }
            }
            if (now > queuedLeaderAethernetExpiresUtc)
            {
                cityJumpConfirmed = residentialJumpConfirmed = false;
                queuedLeaderCityAetheryteId = 0;
                queuedLeaderResidentialAetheryteId = 0;
                travelCoordinator.Cancel(TravelJobKind.CityAethernet);
            }
        }

        lastLeaderActiveAetheryteId = leader.ActiveAetheryteId;
        lastLeaderActiveCustomAetheryteId = leader.ActiveCustomAetheryteId;
        lastLeaderResidentialAetheryteId = leader.ActiveResidentialAetheryteId;
        lastLeaderTravelTerritoryType = leader.TerritoryType;


        if (!plugin.Configuration.SyncZoneBoundaryEnabled)
            boundaryEvidence.Reset();

        UpdateZoneBoundaryApproach(leader, now);

        if (!plugin.Configuration.SyncRegularTeleportEnabled || pendingGeneralAetheryteId == 0)
            return;
        if (now > pendingGeneralTravelExpiresUtc)
        {
            pendingGeneralAetheryteId = 0;
            GeneralTravelStatus = "通常テレポの再試行期限切れ";
            return;
        }
        if (IsBlocked() || now - lastGeneralTravelAttemptUtc < TimeSpan.FromSeconds(2))
            return;

        lastGeneralTravelAttemptUtc = now;
        try
        {
            var accepted = Plugin.PluginInterface
                .GetIpcSubscriber<uint, byte, bool>("Lifestream.Teleport")
                .InvokeFunc(pendingGeneralAetheryteId, pendingGeneralAetheryteSubIndex);
            if (accepted)
            {
                GeneralTravelStatus = $"フォロワーもテレポ開始：{GetAetheryteName(pendingGeneralAetheryteId)}";
                pendingGeneralAetheryteId = 0;
                ReleaseFollowMovement();
                StopCombatAutomation();
                travelHandoffUntilUtc = now.AddSeconds(3);
            }
            else
                GeneralTravelStatus = "Lifestreamの受付待ち（自動再試行）";
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "通常テレポをLifestreamへ依頼できませんでした。");
            GeneralTravelStatus = "Lifestream IPCへ接続できません";
        }
    }

    private void UpdateZoneBoundaryApproach(LinkedCharacterState leader, DateTime now)
    {
        if (!plugin.Configuration.SyncZoneBoundaryEnabled)
        {
            ResetZoneBoundaryApproach();
            return;
        }
        if (pendingZoneTargetTerritory == 0)
            return;
        var localTerritory = Plugin.ClientState.TerritoryType;
        if (localTerritory == pendingZoneTargetTerritory)
        {
            travelCoordinator.Complete(TravelJobKind.ZoneBoundary);
            ResetZoneBoundaryApproach();
            GeneralTravelStatus = "エリア境界の移動を同期完了";
            return;
        }
        if (localTerritory != pendingZoneSourceTerritory || leader.TerritoryType != pendingZoneTargetTerritory ||
            now > pendingZoneTransitionExpiresUtc)
        {
            ResetZoneBoundaryApproach();
            return;
        }
        if (leader.InDuty || lifestreamBusyThisFrame || pendingGeneralAetheryteId != 0 || queuedLeaderCityAetheryteId != 0 ||
            queuedLeaderResidentialAetheryteId != 0 || housingMovementActive || IsBlocked() ||
            Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
            return;
        if (!travelCoordinator.CanRun(TravelJobKind.ZoneBoundary, now))
            return;

        var local = Plugin.ObjectTable.LocalPlayer;
        if (local is null)
            return;
        DriveBoundaryRoute(pendingZoneBoundary, local.Position);
    }

    private void DriveBoundaryRoute(ZoneBoundaryRoute? route, Vector3 position)
    {
        if (UpdateBoundaryRejoin(position))
            return;
        if (route is null)
        {
            StopBoundaryWithStatus(BoundaryPrefix + "記録経路がありません", "missing route");
            return;
        }
        if (route.TryGetTarget(position, out var waypoint))
        {
            FollowBoundaryWaypoint(position, waypoint, activeDutySection is null
                ? "リーダーの移動経路をたどってエリア境界へ移動中"
                : "ID内の区画移動：リーダーが通った出口へ移動中");
            return;
        }
        if (!boundaryRejoinAttempted && route.TryGetRejoinPoint(position, out var joinPoint))
        {
            if (TryStartBoundaryRejoin(position, joinPoint))
                return;
            StopBoundaryWithStatus(BoundaryPrefix + "経路への合流にはvnavmeshの地上経路が必要です", "rejoin planner unavailable");
            return;
        }
        StopBoundaryWithStatus(BoundaryPrefix + "記録経路を横断できませんでした", "no remaining reachable route");
    }

    private void FollowBoundaryWaypoint(Vector3 position, Vector3 waypoint, string status)
    {
        var tick = Environment.TickCount64;
        var direction = new Vector3(waypoint.X - position.X, 0, waypoint.Z - position.Z);
        var remaining = direction.Length();
        if (zoneBoundaryProgressAt < 0 || waypoint != zoneBoundaryLastWaypoint ||
            remaining + 0.35f < zoneBoundaryBestDistance)
        {
            zoneBoundaryProgressAt = tick;
            zoneBoundaryBestDistance = remaining;
            zoneBoundaryLastWaypoint = waypoint;
        }
        else if (tick - zoneBoundaryProgressAt >= 4000)
        {
            StopBoundaryWithStatus(BoundaryPrefix + "経路上で進めないため待機", "no progress");
            return;
        }
        StopBmrFollow();
        StopVnavRecovery();
        smoothFollow.Follow(direction);
        zoneTransitionApproachActive = true;
        GeneralTravelStatus = status;
    }

    private void StopBoundaryWithStatus(string status, string reason)
    {
        smoothFollow.Stop();
        if (activeDutySection is { } section)
        {
            section.Stop();
            ClearBoundaryRejoin();
            zoneTransitionApproachActive = false;
            dutySectionWaitReason = GeneralTravelStatus = status;
            Plugin.Log.Information("[AltMate DutySection] {Reason}; waiting for follower arrival", reason);
            return;
        }
        Plugin.Log.Information("[AltMate ZoneBoundary] {Reason} {Source} -> {Destination}; stop",
            reason, pendingZoneSourceTerritory, pendingZoneTargetTerritory);
        ResetZoneBoundaryApproach();
        GeneralTravelStatus = status;
    }

    private void ResetZoneBoundaryApproach()
    {
        ClearBoundaryRejoin();
        boundaryRejoinAttempted = false;
        pendingZoneSourceTerritory = 0;
        pendingZoneTargetTerritory = 0;
        pendingZoneTransitionExpiresUtc = default;
        pendingZoneBoundary = null;
        zoneBoundaryProgressAt = -1;
        zoneBoundaryBestDistance = float.PositiveInfinity;
        zoneTransitionApproachActive = false;
        travelCoordinator.Cancel(TravelJobKind.ZoneBoundary);
    }

    private bool TryRequestAethernet(string ipcName, uint destinationId, string kind, DateTime now)
    {
        if (lifestreamBusyThisFrame || now < travelHandoffUntilUtc || now - lastGeneralTravelAttemptUtc < TimeSpan.FromSeconds(2))
            return false;
        var source = GetLifestreamId(ipcName.Contains("Housing", StringComparison.Ordinal)
            ? "Lifestream.GetActiveResidentialAetheryte" : "Lifestream.GetActiveAetheryte");
        var customSource = GetLifestreamId("Lifestream.GetActiveCustomAetheryte");
        if (source == destinationId || (customSource != 0 && customSource == destinationId))
            return false;
        if (!ipcName.Contains("Housing", StringComparison.Ordinal) && source != 0 &&
            !IsSameAethernetGroup(source, destinationId))
            return false;
        if (!IsLifestreamSourceAetheryteActive(ipcName))
        {
            GeneralTravelStatus = $"{kind}移動：フォロワーのエーテライト接近待ち";
            return false;
        }
        lastGeneralTravelAttemptUtc = now;
        try
        {
            var accepted = Plugin.PluginInterface.GetIpcSubscriber<uint, bool>(ipcName)
                .InvokeFunc(destinationId);
            GeneralTravelStatus = accepted
                ? $"{kind}移動を同期：{GetAetheryteName(destinationId)}"
                : $"{kind}移動の受付待ち（自動再試行）";
            if (accepted)
            {
                smoothFollow.Stop();
                ReleaseFollowMovement();
                StopCombatAutomation();
                travelHandoffUntilUtc = now.AddSeconds(3);
                LastAction = $"{kind}エーテライト移動中";
            }
            return accepted;
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "{Kind}エーテライト移動をLifestreamへ依頼できませんでした。", kind);
            GeneralTravelStatus = "Lifestream IPCへ接続できません";
            return false;
        }
    }

    private static bool IsLifestreamSourceAetheryteActive(string ipcName)
    {
        if (!IsPluginLoaded("Lifestream"))
            return false;
        try
        {
            if (ipcName.Equals("Lifestream.HousingAethernetTeleportById", StringComparison.Ordinal))
                return GetLifestreamId("Lifestream.GetActiveResidentialAetheryte") != 0;
            return GetLifestreamId("Lifestream.GetActiveAetheryte") != 0 ||
                   GetLifestreamId("Lifestream.GetActiveCustomAetheryte") != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSameAethernetGroup(uint sourceId, uint destinationId)
    {
        try
        {
            var sheet = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>();
            var source = sheet.GetRow(sourceId);
            var destination = sheet.GetRow(destinationId);
            return source.AethernetGroup != 0 && source.AethernetGroup == destination.AethernetGroup;
        }
        catch
        {
            return false;
        }
    }

    private void UpdateHousingTravelSync(DateTime now)
    {
        if (!plugin.Configuration.SyncFreeCompanyEstateEnabled)
        {
            HousingTravelStatus = "無効";
            ClearPendingHousingTravel();
            return;
        }
        if (pendingHousingWorldId == 0)
            return;
        if (now > pendingHousingTravelExpiresUtc)
        {
            HousingTravelStatus = "FCハウス移動の再試行期限切れ";
            ClearPendingHousingTravel();
            return;
        }
        if (IsBlocked() || now - lastGeneralTravelAttemptUtc < TimeSpan.FromSeconds(3))
            return;

        lastGeneralTravelAttemptUtc = now;
        try
        {
            var world = GetWorldName(pendingHousingWorldId);
            var district = GetResidentialCommandName(pendingHousingTerritoryId);
            if (string.IsNullOrEmpty(world) || string.IsNullOrEmpty(district))
            {
                HousingTravelStatus = "住宅住所をLifestream形式へ変換できません";
                ClearPendingHousingTravel();
                return;
            }

            Plugin.CommandManager.ProcessCommand(
                $"/li {world} {district} {pendingHousingWard} {pendingHousingPlot}");
            HousingTravelStatus = "LifestreamでFC住宅の住所へ移動開始";
            StartHousingMovement(now);
            ClearPendingHousingTravel();
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "FCハウスへの連動移動を実行できませんでした。");
            HousingTravelStatus = "移動処理の受付待ち（自動再試行）";
        }
    }

    private void ClearPendingHousingTravel()
    {
        pendingHousingWorldId = 0;
        pendingHousingTerritoryId = 0;
        pendingHousingWard = 0;
        pendingHousingPlot = 0;
    }

    private void StartHousingMovement(DateTime now)
    {
        ReleaseFollowMovement();
        StopCombatAutomation();
        housingMovementActive = true;
        housingMovementObservedBusy = false;
        housingMovementStartedUtc = now;
        housingMovementResumeUtc = DateTime.MinValue;
    }

    private void UpdateTravelInterlock(DateTime now)
    {
        lifestreamBusyThisFrame = IsLifestreamBusy();
        if (!housingMovementActive)
            return;

        if (lifestreamBusyThisFrame)
        {
            housingMovementObservedBusy = true;
            housingMovementResumeUtc = DateTime.MinValue;
            LastAction = "Lifestreamの住宅移動完了待ち";
            return;
        }

        if (housingMovementObservedBusy)
        {
            if (housingMovementResumeUtc == DateTime.MinValue)
                housingMovementResumeUtc = now.AddSeconds(3);
            if (now >= housingMovementResumeUtc)
            {
                housingMovementActive = false;
                HousingTravelStatus = "FCハウスの区画前へ移動完了";
            }
            return;
        }

        if (now - housingMovementStartedUtc >= TimeSpan.FromSeconds(120))
        {
            housingMovementActive = false;
            HousingTravelStatus = "住宅移動の監視を終了（時間切れ）";
        }
    }

    private static bool IsLifestreamBusy()
    {
        try
        {
            return IsPluginLoaded("Lifestream") && Plugin.PluginInterface
                .GetIpcSubscriber<bool>("Lifestream.IsBusy").InvokeFunc();
        }
        catch
        {
            return false;
        }
    }

    private static byte GetHousingWard(TeleportInfo info) =>
        info.Ward > 0 ? info.Ward : (byte)(info.HouseId.WardIndex + 1);

    private static byte GetHousingPlot(TeleportInfo info) =>
        info.Plot > 0 ? info.Plot : (byte)(info.HouseId.PlotIndex + 1);

    private static string GetWorldName(ushort worldId)
    {
        try
        {
            return Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.World>()
                .GetRow(worldId).Name.ToString();
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string GetResidentialCommandName(ushort territoryId)
    {
        try
        {
            var regionId = Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.TerritoryType>()
                .GetRow(territoryId).PlaceNameRegion.RowId;
            return regionId switch
            {
                22 => "mist",
                23 => "lavender",
                24 => "goblet",
                25 => "empyreum",
                2402 => "shirogane",
                _ => string.Empty,
            };
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FormatHousingAddress(ushort worldId, ushort territoryId, byte ward, byte plot)
    {
        var world = GetWorldName(worldId);
        var district = GetResidentialCommandName(territoryId);
        return $"{(string.IsNullOrEmpty(world) ? $"World {worldId}" : world)} / {(string.IsNullOrEmpty(district) ? $"住宅街 {territoryId}" : district)} / {ward}区 {plot}番地";
    }

    private static string GetAetheryteName(uint id)
    {
        try
        {
            return Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>()
                .GetRow(id).PlaceName.Value.Name.ToString();
        }
        catch
        {
            return $"エーテライトID {id}";
        }
    }

    private static uint GetTerritoryAetheryteId(uint territoryType)
    {
        try
        {
            return Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Aetheryte>()
                .Where(x => x.IsAetheryte && x.Territory.RowId == territoryType)
                .Select(x => x.RowId).FirstOrDefault();
        }
        catch
        {
            return 0;
        }
    }

    private void UpdateOccultAethernetSync(LinkedCharacterState leader, DateTime now)
    {
        if (!plugin.Configuration.OccultAethernetSyncEnabled)
        {
            ResetOccultTravel("無効");
            return;
        }

        if (!IsOccultTerritory(leader.TerritoryType) || leader.TerritoryType != Plugin.ClientState.TerritoryType)
        {
            ResetOccultTravel("クレセントアイル内で待機");
            return;
        }

        var leaderNode = FindOccultAetheryte(leader.TerritoryType, leader.X, leader.Z);
        if (leaderNode is not null)
        {
            if (lastLeaderOccultAetheryteId == 0)
            {
                lastLeaderOccultAetheryteId = leaderNode.Value.PlaceNameId;
            }
            else if (lastLeaderOccultAetheryteId != leaderNode.Value.PlaceNameId)
            {
                pendingOccultSourceId = lastLeaderOccultAetheryteId;
                lastLeaderOccultAetheryteId = leaderNode.Value.PlaceNameId;
                pendingOccultDestinationId = leaderNode.Value.PlaceNameId;
                pendingOccultExpiresUtc = now.AddSeconds(45);
                travelCoordinator.Schedule(new TravelJob(
                    TravelJobKind.OccultAethernet, now, pendingOccultExpiresUtc,
                    DestinationId: pendingOccultDestinationId));
                OccultTravelStatus = $"リーダーの移動を検出：{GetPlaceName(pendingOccultDestinationId)}";
            }
        }

        if (pendingOccultDestinationId == 0)
            return;
        if (now > pendingOccultExpiresUtc)
        {
            pendingOccultDestinationId = 0;
            pendingOccultSourceId = 0;
            travelCoordinator.Cancel(TravelJobKind.OccultAethernet);
            OccultTravelStatus = "移動受付を終了（フォロワーがエーテライト付近にいません）";
            return;
        }
        if (!travelCoordinator.CanRun(TravelJobKind.OccultAethernet, now))
            return;
        // Aethernetメニュー自体がOccupied状態を立てる。メニューを開くところまで
        // 成功した後もLifestreamへ目的地選択を再依頼できるよう、この画面だけ許可する。
        if ((IsBlocked() && !IsAethernetMenuOpen()) ||
            now - lastOccultAttemptUtc < TimeSpan.FromSeconds(1.5))
            return;

        var local = Plugin.ObjectTable.LocalPlayer;
        if (local is null)
            return;
        var localNode = FindOccultAetheryte(Plugin.ClientState.TerritoryType, local.Position.X, local.Position.Z);
        if (localNode is null)
        {
            ApproachPendingOccultSource(local);
            return;
        }
        if (localNode.Value.PlaceNameId == pendingOccultDestinationId)
        {
            pendingOccultDestinationId = 0;
            pendingOccultSourceId = 0;
            travelCoordinator.Complete(TravelJobKind.OccultAethernet);
            OccultTravelStatus = $"到着済み：{GetPlaceName(localNode.Value.PlaceNameId)}";
            return;
        }
        if (!IsLifestreamLoaded)
        {
            OccultTravelStatus = "Lifestreamが読み込まれていません";
            return;
        }
        if (GetLifestreamId("Lifestream.GetActiveAetheryte") == 0 &&
            GetLifestreamId("Lifestream.GetActiveCustomAetheryte") == 0)
        {
            ApproachPendingOccultSource(local);
            return;
        }

        lastOccultAttemptUtc = now;
        travelCoordinator.RecordAttempt(TravelJobKind.OccultAethernet);
        try
        {
            var accepted = Plugin.PluginInterface
                .GetIpcSubscriber<uint, bool>("Lifestream.AethernetTeleportByPlaceNameId")
                .InvokeFunc(pendingOccultDestinationId);
            if (accepted)
            {
                // IPCのtrueは依頼受付であり、到着完了ではない。転送網を開いただけの
                // 場合があるため、座標から到着を確認するまでジョブを保持する。
                OccultTravelStatus = IsAethernetMenuOpen()
                    ? $"転送網で目的地を選択中：{GetPlaceName(pendingOccultDestinationId)}"
                    : $"フォロワーも移動処理中：{GetPlaceName(pendingOccultDestinationId)}";
                ReleaseFollowMovement();
                StopCombatAutomation();
                travelHandoffUntilUtc = now.AddSeconds(1);
            }
            else
            {
                OccultTravelStatus = "Lifestreamの受付待ち（自動再試行）";
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "クレセントアイルの連動移動をLifestreamへ依頼できませんでした。");
            OccultTravelStatus = "Lifestream IPCへ接続できません";
        }
    }

    private static unsafe bool IsAethernetMenuOpen()
    {
        try
        {
            var addon = (AtkUnitBase*)Plugin.GameGui.GetAddonByName("TelepotTown").Address;
            return addon != null && addon->IsVisible;
        }
        catch
        {
            return false;
        }
    }

    private void ApproachPendingOccultSource(Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter local)
    {
        var source = OccultAetherytes.FirstOrDefault(x =>
            x.TerritoryType == Plugin.ClientState.TerritoryType && x.PlaceNameId == pendingOccultSourceId);
        if (source.PlaceNameId == 0)
        {
            OccultTravelStatus = "リーダーの移動を検出・移動元エーテライトを確認中";
            return;
        }

        var direction = new Vector3(source.X - local.Position.X, 0, source.Z - local.Position.Z);
        smoothFollow.Follow(direction);
        occultSourceApproachActive = true;
        OccultTravelStatus = $"移動元エーテライトへ接近中：{GetPlaceName(source.PlaceNameId)}";
    }

    private void ResetOccultTravel(string status)
    {
        lastLeaderOccultAetheryteId = 0;
        pendingOccultSourceId = 0;
        pendingOccultDestinationId = 0;
        travelCoordinator.Cancel(TravelJobKind.OccultAethernet);
        occultSourceApproachActive = false;
        OccultTravelStatus = status;
    }

    private static bool IsOccultTerritory(uint territoryType) => territoryType is 1252 or 1346;

    private static OccultAetheryte? FindOccultAetheryte(uint territoryType, float x, float z)
    {
        const float detectionRadius = 30f;
        var position = new Vector2(x, z);
        return OccultAetherytes
            .Where(a => a.TerritoryType == territoryType)
            .Select(a => (Node: a, Distance: Vector2.Distance(position, new Vector2(a.X, a.Z))))
            .Where(x => x.Distance <= detectionRadius)
            .OrderBy(x => x.Distance)
            .Select(x => (OccultAetheryte?)x.Node)
            .FirstOrDefault();
    }

    private static bool IsOccultAetherytePosition(uint territoryType, Vector3 position) =>
        IsOccultTerritory(territoryType) && OccultAetherytes.Any(a =>
            a.TerritoryType == territoryType &&
            Vector2.Distance(new Vector2(position.X, position.Z), new Vector2(a.X, a.Z)) <= 30f);

    private static string GetPlaceName(uint placeNameId)
    {
        try
        {
            return Plugin.DataManager.GetExcelSheet<Lumina.Excel.Sheets.PlaceName>()
                .GetRow(placeNameId).Name.ToString();
        }
        catch
        {
            return $"目的地ID {placeNameId}";
        }
    }

    private void UpdateCombatAutomation(LinkedCharacterState leader, DateTime now)
    {
        UpdateDeepDungeonPull(leader);
        if (ddPullWaiting)
        {
            StopCombatAutomation();
            StopBmrFollow();
            CombatStatus = $"DD戦闘開始待ち（あと{ddPullGate.RemainingSeconds:0.0}秒）";
            return;
        }
        if (!plugin.Configuration.CombatLinkEnabled)
        {
            if (combatAutomationActive)
                StopCombatAutomation();
            CombatStatus = "無効";
            return;
        }

        if (activeCombatPlan is { } active && active != ResolveCombatPlan())
            StopCombatAutomation();
        if (leader.InCombat || Plugin.Condition[ConditionFlag.InCombat])
        {
            leaderCombatEndedUtc = null;
            if (!combatAutomationActive && Environment.TickCount64 >= nextCombatStartAt)
                StartCombatAutomation(leader);
            return;
        }

        if (!combatAutomationActive)
        {
            UpdateLeaderBarrier(now);
            return;
        }

        leaderCombatEndedUtc ??= now;
        var remaining = plugin.Configuration.CombatStopDelaySeconds -
                        (float)(now - leaderCombatEndedUtc.Value).TotalSeconds;
        if (remaining <= 0)
            StopCombatAutomation();
        else if (ShouldResumeFollowAfterCombat(now))
        {
            StopCombatAutomation();
            CombatStatus = "戦闘終了・リーダーへの追従を再開";
        }
        else
            CombatStatus = $"戦闘終了待機中（あと{remaining:0.0}秒）";
    }

    private bool ShouldResumeFollowAfterCombat(DateTime now)
    {
        if (!plugin.Configuration.AutoFollowEnabled || IsBlocked() ||
            Plugin.ObjectTable.LocalPlayer is not { } local ||
            !TryGetLeaderObject(out var leader, out var leaderObject))
            return false;

        var followSettings = EffectiveFollow;
        var minimum = followSettings.Distance;
        var maximum = followSettings.MaxDistance;
        var sample = FollowOverrides.SamplePosition(Plugin.PlayerState.ContentId, leader.ContentId);
        var (index, count) = GetGroundFollowerOrder(leader, now);
        var spacing = FollowController.ResolveGroupSpacing(minimum, maximum, index, count, sample.DistanceFraction);
        var offset = leaderObject.Position - local.Position;
        return CombatAutomationPlan.ShouldResumeFollowing(offset.X * offset.X + offset.Z * offset.Z, spacing);
    }

    private unsafe void UpdateLeaderBarrier(DateTime now)
    {
        if (!plugin.Configuration.AutoBarrierLeaderEnabled)
        {
            CombatStatus = "リーダーの戦闘開始待ち";
            return;
        }
        var jobId = Plugin.PlayerState.ClassJob.RowId;
        if (jobId == SageKardiaPolicy.SageJob && now < sageKardiaAnimationUntilUtc)
            return;
        if (jobId is not 28 and not 40)
        {
            CombatStatus = "リーダーの戦闘開始待ち（バリア対象外ジョブ）";
            return;
        }
        if (IsBlocked() || Plugin.Condition[ConditionFlag.Mounted] ||
            now - lastBarrierAttemptUtc < TimeSpan.FromSeconds(1.5))
            return;
        if (!TryGetLeaderObject(out _, out var leaderObject) ||
            leaderObject is not Dalamud.Game.ClientState.Objects.SubKinds.IPlayerCharacter leaderPlayer)
        {
            CombatStatus = "バリア待機：リーダーが表示範囲外";
            return;
        }

        var local = Plugin.ObjectTable.LocalPlayer;
        if (local is null || leaderPlayer.CurrentHp == 0 || !leaderPlayer.IsTargetable ||
            leaderObject.Address == local.Address || leaderObject.GameObjectId == 0 ||
            Vector3.Distance(local.Position, leaderObject.Position) > 30f)
        {
            CombatStatus = leaderPlayer.CurrentHp == 0
                ? "バリア待機：リーダーが戦闘不能"
                : "バリア待機：リーダーを有効な対象として確認できません";
            return;
        }

        var hasBarrier = jobId == 28
            ? leaderPlayer.StatusList.Any(x => x.StatusId == 297)
            : leaderPlayer.StatusList.Any(x => x.StatusId is 2607 or 2608);
        if (hasBarrier)
        {
            CombatStatus = "非戦闘支援：リーダーのバリア付与済み";
            return;
        }

        var manager = ActionManager.Instance();
        if (manager == null || local is null) return;
        bool accepted;
        string actionName;
        if (jobId == 28)
        {
            accepted = manager->UseAction(ActionType.Action, 185, leaderObject.GameObjectId);
            actionName = "鼓舞激励の策";
        }
        else
        {
            var eukrasiaActive = local.StatusList.Any(x => x.StatusId == 2606);
            accepted = eukrasiaActive
                ? manager->UseAction(ActionType.Action, 24291, leaderObject.GameObjectId)
                : manager->UseAction(ActionType.Action, 24290, local.GameObjectId);
            actionName = eukrasiaActive ? "エウクラシア・ディアグノシス" : "エウクラシア";
        }
        lastBarrierAttemptUtc = now;
        CombatStatus = accepted
            ? $"非戦闘支援：{actionName}を実行"
            : $"非戦闘支援：{actionName}の実行条件待ち";
    }

    private void StartCombatAutomation(LinkedCharacterState leader)
    {
        nextCombatStartAt = Environment.TickCount64 + 2000;
        ReleaseFollowMovement();
        var messages = new System.Collections.Generic.List<string>();
        combatBmrActive = false;
        var plan = ResolveCombatPlan();
        activeCombatPlan = plan;
        if (plan.BossModMovement && PrepareBmrActions(plan.ForbidActions))
        {
            Plugin.CommandManager.ProcessCommand($"/bmrai follow {leader.CharacterName}");
            Plugin.CommandManager.ProcessCommand("/bmrai followcombat on");
            Plugin.CommandManager.ProcessCommand("/bmrai followtarget on");
            combatBmrActive = Plugin.CommandManager.ProcessCommand("/bmrai on");
            if (combatBmrActive) messages.Add(plan.ForbidActions is null ? "BMR（既存設定）"
                : plan.ForbidActions == true ? "BMR（移動のみ）" : "BMR（移動＋スキル）");
            else RestoreBmrActions();
        }
        if (plan.RotationSolver)
        {
            rotationOwned = Plugin.CommandManager.ProcessCommand("/rsr Auto");
            if (rotationOwned) messages.Add("RSR");
        }

        combatAutomationActive = messages.Count > 0;
        CombatStatus = combatAutomationActive
            ? $"戦闘連携中：{string.Join(" + ", messages)}"
            : "戦闘担当なし：プラグイン状態・役割設定を確認してください";
    }

    private void StopCombatAutomation()
    {
        activeCombatPlan = null;
        if (combatRecovery) StopVnavRecovery();
        combatRecovery = false;
        if (rotationOwned &&
            (IsPluginLoaded("RotationSolver") || IsPluginLoaded("RotationSolverReborn")))
            Plugin.CommandManager.ProcessCommand("/rsr Off");
        if (combatBmrActive && IsPluginLoaded("BossModReborn"))
            Plugin.CommandManager.ProcessCommand("/bmrai off");
        if (!followBmrOwned) RestoreBmrActions();
        rotationOwned = false;
        combatAutomationActive = false;
        combatBmrActive = false;
        leaderCombatEndedUtc = null;
        CombatStatus = "停止済み";
    }

    private static bool IsPluginLoaded(string internalName) =>
        Plugin.PluginInterface.InstalledPlugins.Any(x => x.IsLoaded &&
            x.InternalName.Equals(internalName, StringComparison.OrdinalIgnoreCase));

    private static bool IsCastingJob(uint jobId) => jobId is 24 or 25 or 27 or 28 or 33 or 35 or 36 or 40 or 42;

    private void BroadcastState()
    {
        if (sender is null || !IsLocalCharacterReady())
            return;
        try
        {
            var local = Plugin.ObjectTable.LocalPlayer;
            if (local is null || !IsLocalCharacterReady())
                return;
            var state = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "state",
                ContentId = Plugin.PlayerState.ContentId,
                CharacterName = Plugin.PlayerState.CharacterName,
                WorldName = Plugin.PlayerState.CurrentWorld.Value.Name.ToString(),
                TerritoryType = Plugin.ClientState.TerritoryType,
                PlayerObjectId = local.GameObjectId,
                LinkEnabled = plugin.Configuration.LinkEnabled && !runtimeStopped,
                LeaderContentId = plugin.Configuration.LinkLeaderContentId,
                AutoFollow = plugin.Configuration.AutoFollowEnabled,
                CombatLinkEnabled = plugin.Configuration.CombatLinkEnabled,
                SyncDutyCommenceEnabled = plugin.Configuration.SyncDutyCommenceEnabled,
                X = local.Position.X,
                Y = local.Position.Y,
                Z = local.Position.Z,
                Rotation = local.Rotation,
                JobName = Plugin.PlayerState.ClassJob.Value.Abbreviation.ToString(),
                CurrentHp = local.CurrentHp,
                MaxHp = local.MaxHp,
                InCombat = Plugin.Condition[ConditionFlag.InCombat],
                CombatStackRequested = IsLeader && combatStackRequested && plugin.Configuration.LinkEnabled && !runtimeStopped,
                Mounted = Plugin.Condition[ConditionFlag.Mounted],
                RidingPillion = Plugin.Condition[ConditionFlag.RidingPillion],
                Flying = Plugin.Condition[ConditionFlag.InFlight],
                InDuty = Plugin.Condition[ConditionFlag.BoundByDuty],
                DutySectionGeneration = localDutySectionSignal.Generation,
                DutySectionLoading = localDutySectionLoading,
                CastActionType = local.CastActionType,
                CastActionId = local.CastActionId,
                ActiveAetheryteId = GetLifestreamId("Lifestream.GetActiveAetheryte"),
                ActiveCustomAetheryteId = GetLifestreamId("Lifestream.GetActiveCustomAetheryte"),
                ActiveResidentialAetheryteId = GetLifestreamId("Lifestream.GetActiveResidentialAetheryte"),
                LastAction = LastAction,
                CombatStatus = CombatStatus,
                OccultTravelStatus = OccultTravelStatus,
                GeneralTravelStatus = GeneralTravelStatus,
                HousingTravelStatus = HousingTravelStatus,
                AreaSyncStatus = AreaSyncStatus,
                TreasureStatus = TreasureStatus,
                WorldLinkStatus = WorldLinkStatus,
            };
            AddBmrControlsToState(state);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
            lock (senderLock)
                sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "AltMateの状態を送信できませんでした。");
        }
    }

    private void BroadcastFastState()
    {
        if (sender is null || !IsLocalCharacterReady() ||
            Plugin.ObjectTable.LocalPlayer is not { } local)
            return;
        try
        {
            var state = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "faststate",
                ContentId = Plugin.PlayerState.ContentId,
                CharacterName = Plugin.PlayerState.CharacterName,
                WorldName = Plugin.PlayerState.CurrentWorld.Value.Name.ToString(),
                TerritoryType = Plugin.ClientState.TerritoryType,
                PlayerObjectId = local.GameObjectId,
                LinkEnabled = plugin.Configuration.LinkEnabled && !runtimeStopped,
                LeaderContentId = plugin.Configuration.LinkLeaderContentId,
                AutoFollow = plugin.Configuration.AutoFollowEnabled,
                CombatLinkEnabled = plugin.Configuration.CombatLinkEnabled,
                SyncDutyCommenceEnabled = plugin.Configuration.SyncDutyCommenceEnabled,
                X = local.Position.X,
                Y = local.Position.Y,
                Z = local.Position.Z,
                Rotation = local.Rotation,
                InCombat = Plugin.Condition[ConditionFlag.InCombat],
                CombatStackRequested = IsLeader && combatStackRequested && plugin.Configuration.LinkEnabled && !runtimeStopped,
                Mounted = Plugin.Condition[ConditionFlag.Mounted],
                RidingPillion = Plugin.Condition[ConditionFlag.RidingPillion],
                Flying = Plugin.Condition[ConditionFlag.InFlight],
                InDuty = Plugin.Condition[ConditionFlag.BoundByDuty],
                DutySectionGeneration = localDutySectionSignal.Generation,
                DutySectionLoading = localDutySectionLoading,
                CastActionType = local.CastActionType,
                CastActionId = local.CastActionId,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(state);
            lock (senderLock)
                sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "AltMateの高速状態を送信できませんでした。");
        }
    }

    private uint NextSequence()
    {
        var sequence = unchecked((uint)Interlocked.Increment(ref outboundSequence));
        if (sequence != 0)
            return sequence;
        return unchecked((uint)Interlocked.Increment(ref outboundSequence));
    }

    private void BroadcastControl(string kind, ulong contentId = 0)
    {
        if (sender is null)
            return;
        try
        {
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol, Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey, Kind = kind,
                ContentId = contentId != 0 ? contentId : Plugin.PlayerState.ContentId,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
            {
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "AltMateの停止指示を送信できませんでした。");
        }
    }

    private void BroadcastTravel(string kind, uint destinationId, byte subIndex)
    {
        if (sender is null)
            return;
        try
        {
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = kind,
                ContentId = Plugin.PlayerState.ContentId,
                DestinationAetheryteId = destinationId,
                DestinationSubIndex = subIndex,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
            {
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "AltMateの移動指示を送信できませんでした。");
        }
    }

    private void BroadcastEmote(ushort emoteId, ulong targetContentId)
    {
        if (sender is null)
            return;
        try
        {
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "emote",
                ContentId = Plugin.PlayerState.ContentId,
                TargetContentId = targetContentId,
                EmoteId = emoteId,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
            {
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "エモート再生指示を送信できませんでした。");
        }
    }

    private void BroadcastHousingTravel(ushort worldId, ushort territoryId, byte ward, byte plot,
        ulong houseId)
    {
        if (sender is null)
            return;
        try
        {
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "housing",
                ContentId = Plugin.PlayerState.ContentId,
                HousingWorldId = worldId,
                HousingTerritoryId = territoryId,
                HousingWard = ward,
                HousingPlot = plot,
                HousingHouseId = houseId,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
            {
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
            }
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "AltMateのFCハウス移動指示を送信できませんでした。");
        }
    }

    private void RefreshLeaderBinding()
    {
        var leaderId = plugin.Configuration.LinkLeaderContentId;
        if (observedLeaderId == leaderId) return;
        ResetFollowerBmrStartup();
        ReleaseFollowMovement();
        ClearCrossWorldAutomation();
        lastBmrPreset = null;
        bmrAiOperation = Guid.Empty;
        observedLeaderId = leaderId;
    }

    private void RunFollowerAutomation(LinkedCharacterState leader, DateTime now)
    {
        var transition = FollowStateMachine.ClassifyTransition(
            cityJumpConfirmed || residentialJumpConfirmed || pendingOccultDestinationId != 0,
            pendingGeneralAetheryteId != 0 || housingMovementActive || lifestreamBusyThisFrame,
            leader.InDuty != Plugin.Condition[ConditionFlag.BoundByDuty],
            leader.TerritoryType != Plugin.ClientState.TerritoryType,
            TryGetLeaderObject(out _, out _));
        followState.Enter(transition);
        if (transition != FollowState.Following)
        {
            StopBmrFollow();
            StopVnavRecovery();
            if (!occultSourceApproachActive && !zoneTransitionApproachActive)
                smoothFollow.Stop();
        }
        if (occultSourceApproachActive)
        {
            StopBmrFollow();
            StopVnavRecovery();
            LastAction = "移動元エーテライトへ接近中";
            return;
        }
        if (zoneTransitionApproachActive)
        {
            StopBmrFollow();
            StopVnavRecovery();
            LastAction = "エリア境界へ移動中";
            return;
        }
        if (!IsLocalCharacterReady())
        {
            StopVnavRecovery();
            ResetForLogout();
            return;
        }
        if (housingMovementActive || lifestreamBusyThisFrame)
        {
            StopVnavRecovery();
            LastAction = "Lifestream移動中のため追従を停止";
            return;
        }
        if ((cityJumpConfirmed || residentialJumpConfirmed) && !lifestreamBusyThisFrame)
        {
            StopBmrFollow();
            StopVnavRecovery();
            StopCombatAutomation();
            var origin = aethernetEvidence.Origin;
            var follower = Plugin.ObjectTable.LocalPlayer;
            if (!IsBlocked() && follower is not null &&
                aethernetEvidence.OriginTerritory == Plugin.ClientState.TerritoryType &&
                System.Numerics.Vector3.Distance(follower.Position, origin) is > 3f and < 60f)
                smoothFollow.Follow(origin - follower.Position);
            else
                smoothFollow.Stop();
            LastAction = "転送元への接近・Aethernet受付待ち";
            return;
        }
        if (pendingGeneralAetheryteId != 0 || pendingOccultDestinationId != 0 ||
            transition == FollowState.DutyTransition)
        {
            ReleaseFollowMovement();
            StopCombatAutomation();
            LastAction = "転送・コンテンツ突入の完了待ち";
            return;
        }
        if (leader.WorldName != Plugin.PlayerState.CurrentWorld.Value.Name.ToString() ||
            leader.TerritoryType != Plugin.ClientState.TerritoryType)
        {
            StopVnavRecovery();
            LastAction = "リーダーと別エリアです";
            return;
        }
        if (!vnavRecoveryActive && IsVnavMovementRunning())
        {
            StopBmrFollow();
            smoothFollow.Stop();
            followState.Enter(FollowState.Suspended);
            LastAction = "他のvnavmesh移動の完了待ち";
            return;
        }
        if (ddPullWaiting)
        {
            ReleaseFollowMovement();
            LastAction = CombatStatus;
            return;
        }
        var keepCombatRange = plugin.Configuration.KeepCombatRangeEnabled &&
            (leader.InCombat || Plugin.Condition[ConditionFlag.InCombat]);
        if (UpdateCombatRangeApproach(keepCombatRange))
            return;
        if (combatAutomationActive)
        {
            if (UpdateCombatFollowRecovery(now, keepCombatRange)) return;
            // BMR/RSRの戦闘連携中は移動入力の所有権を戦闘AIへ完全に渡す。
            // AltMateのSmoothFollowやvnavmeshを残すと、AIの位置取りを上書きする。
            followController.Reset();
            StopVnavRecovery();
            if (combatBmrActive)
            {
                smoothFollow.Stop();
                LastAction = "戦闘AIへ移動制御を移譲中";
                return;
            }

            // Casters use RSR for actions, but BMR's continuous following can repeatedly cancel
            // long casts. Approach the leader only between casts and stop with a wide dead zone.
            var caster = Plugin.ObjectTable.LocalPlayer;
            var casterLeader = Plugin.ObjectTable.PlayerObjects.FirstOrDefault(x =>
                x.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase));
            if (caster is null || casterLeader is null || Plugin.Condition[ConditionFlag.Casting] ||
                Plugin.Condition[ConditionFlag.Casting87])
            {
                smoothFollow.Stop();
                LastAction = "詠唱保護のため移動停止中";
                return;
            }
            var direction = casterLeader.Position - caster.Position;
            if (direction.LengthSquared() > 20f * 20f)
            {
                smoothFollow.Follow(direction);
                LastAction = "詠唱間にリーダーへ接近中";
            }
            else
            {
                smoothFollow.Stop();
                LastAction = "戦闘スキル回し中（詠唱位置を維持）";
            }
            return;
        }
        if (IsBlocked() || (plugin.Configuration.PauseLinkInCombat &&
                            (leader.InCombat || Plugin.Condition[ConditionFlag.InCombat])))
        {
            StopVnavRecovery();
            StopBmrFollow();
            smoothFollow.Stop();
            followState.Enter(FollowState.Suspended);
            LastAction = "安全条件により一時停止";
            return;
        }

        var local = Plugin.ObjectTable.LocalPlayer;
        var leaderObject = Plugin.ObjectTable.PlayerObjects.FirstOrDefault(x =>
            x.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase));
        if (local is null || leaderObject is null)
        {
            StopVnavRecovery();
            LastAction = "リーダーの再表示・転送先情報を待機中";
            return;
        }

        if (Plugin.Condition[ConditionFlag.RidingPillion])
        {
            ReleaseFollowMovement();
            followState.Enter(FollowState.Mounted);
            LastAction = "相乗り中";
            return;
        }
        if (mountedByRouletteFallback && !leader.Mounted)
        {
            if (Plugin.Condition[ConditionFlag.Mounted])
            {
                if (Plugin.Condition[ConditionFlag.InFlight])
                {
                    StopBmrFollow();
                    smoothFollow.Stop();
                    RequestVnavRecovery(leaderObject.Position, 1f, now, true);
                    if (Vector3.Distance(local.Position, leaderObject.Position) < 5f &&
                        now - lastRideUtc >= TimeSpan.FromSeconds(2))
                    {
                        lastRideUtc = now;
                        ExecuteGeneralAction(23);
                    }
                    LastAction = "降車前にリーダーの地上位置へ移動中";
                    return;
                }
                ReleaseFollowMovement();
                if (now - lastRideUtc < TimeSpan.FromSeconds(2)) return;
                lastRideUtc = now;
                if (ExecuteGeneralAction(23))
                {
                    mountedByRouletteFallback = false;
                    LastAction = "リーダーに合わせてマウント解除";
                }
                else
                {
                    LastAction = "リーダーに合わせたマウント解除を再試行待ち";
                }
                return;
            }
            mountedByRouletteFallback = false;
        }

        var distance = Vector3.Distance(local.Position, leaderObject.Position);
        if (!leader.Mounted || Plugin.Condition[ConditionFlag.Mounted])
            ResetPillionAttempts();
        if (plugin.Configuration.AutoRidePillionEnabled && leader.Mounted &&
            !Plugin.Condition[ConditionFlag.Mounted])
        {
            StopBmrFollow();
            StopVnavRecovery();
            if (pillionAttemptsStartedUtc == default) pillionAttemptsStartedUtc = now;
            if (EffectiveFollow.MountFallback &&
                now - pillionAttemptsStartedUtc >= TimeSpan.FromSeconds(6) &&
                now - lastRideUtc >= TimeSpan.FromSeconds(2))
            {
                smoothFollow.Stop();
                lastRideUtc = now;
                if (ExecuteGeneralAction(9)) mountedByRouletteFallback = true;
                LastAction = "相乗り待ちを終了し自前マウントを要求";
                return;
            }
            if (distance <= 5f && now - lastRideUtc > TimeSpan.FromSeconds(2))
            {
                smoothFollow.Stop();
                lastRideUtc = now;
                pillionAttemptCount++;
                if (TryRidePillion(leaderObject))
                {
                    LastAction = $"相乗りを実行しました（{distance:0.0}m）";
                }
                else
                {
                    LastAction = $"相乗り可能条件を待機中（{distance:0.0}m）";
                }
                if (EffectiveFollow.MountFallback &&
                    pillionAttemptCount >= 3 && now - pillionAttemptsStartedUtc >= TimeSpan.FromSeconds(4))
                {
                    if (ExecuteGeneralAction(9))
                    {
                        mountedByRouletteFallback = true;
                        ResetPillionAttempts();
                        LastAction = $"相乗り不可のためマウントルーレットを実行（{distance:0.0}m）";
                    }
                    else
                    {
                        LastAction = "マウントルーレットを実行できませんでした";
                    }
                }
                return;
            }

            // 相乗り待ちでは通常の追従開始距離に関係なく、確実に相乗り可能距離まで近づく。
            if (distance > 4f && now - lastFollowUtc > TimeSpan.FromSeconds(2))
            {
                smoothFollow.Follow(leaderObject.Position - local.Position);
                lastFollowUtc = now;
                LastAction = $"相乗りのため接近中（{distance:0.0}m）";
                return;
            }
            if (distance > 4f)
            {
                smoothFollow.Follow(leaderObject.Position - local.Position);
                LastAction = $"相乗りのため接近中（{distance:0.0}m）";
                return;
            }
        }

        var followSettings = EffectiveFollow;
        var minSpacing = followSettings.Distance;
        var maxSpacing = followSettings.MaxDistance;
        var positionSample = FollowOverrides.SamplePosition(Plugin.PlayerState.ContentId, leader.ContentId);
        var spacing = minSpacing + (maxSpacing - minSpacing) * positionSample.DistanceFraction;
        if (!leader.Flying || !Plugin.Condition[ConditionFlag.Mounted] || Plugin.Condition[ConditionFlag.InFlight])
            takeoffAttempts = 0;
        if (plugin.Configuration.AutoFollowEnabled && Plugin.Condition[ConditionFlag.Mounted] &&
            (leader.Flying || Plugin.Condition[ConditionFlag.InFlight]))
        {
            StopBmrFollow();
            smoothFollow.Stop();
            followState.Enter(FollowState.Flying);
            if (!Plugin.Condition[ConditionFlag.InFlight])
            {
                StopVnavRecovery();
                if (takeoffAttempts < 3 && Environment.TickCount64 >= nextTakeoffAt)
                {
                    nextTakeoffAt = Environment.TickCount64 + 1500;
                    takeoffAttempts++;
                    ExecuteGeneralAction(2);
                }
                LastAction = takeoffAttempts >= 3 ? "離陸できません。飛行開放・マウント状態を確認してください" : "リーダーに合わせて離陸待ち";
                return;
            }
            if (distance > Math.Max(2f, spacing))
                RequestVnavRecovery(leaderObject.Position, spacing, now, true);
            else
                StopVnavRecovery();
            LastAction = vnavRecoveryActive ? "飛行追従中（vnavmesh）" : "飛行経路の受付・到着待ち";
            return;
        }
        if (!plugin.Configuration.AutoFollowEnabled)
        {
            followController.Reset();
            ReleaseFollowMovement();
        }
        else
        {
            var leaderRotation = leader.Protocol >= CurrentProtocol
                ? leader.Rotation
                : leaderObject.Rotation;
            var (followerIndex, followerCount) = GetGroundFollowerOrder(leader, now);
            var spreadFollowers = followerCount > 1;
            var groundSpacing = FollowController.ResolveGroupSpacing(minSpacing, maxSpacing,
                followerIndex, followerCount, positionSample.DistanceFraction);
            var useDutyTrail = IsInStableDutyTerritory() && leader.InDuty && leader.PlayerObjectId != 0 &&
                !Plugin.Condition[ConditionFlag.Mounted] && !leader.Mounted;
            var trailTarget = local.Position;
            var trailRemaining = 0f;
            var onDutyTrail = useDutyTrail &&
                dutyFollowTrail.TryGetTarget(local.Position, groundSpacing, out trailTarget, out trailRemaining);
            // Preserve duty trails (including narrow corridors), combat, and mount handling.
            var distanceOnly = FollowController.CanUseDistanceOnly(plugin.Configuration.DistanceOnlyFollowEnabled,
                leader.InCombat || Plugin.Condition[ConditionFlag.InCombat],
                leader.InDuty || IsInStableDutyTerritory(),
                leader.Mounted || leader.Flying || Plugin.Condition[ConditionFlag.Mounted] ||
                    Plugin.Condition[ConditionFlag.InFlight],
                local.Position, leaderObject.Position, groundSpacing);
            var useAltMateFollow = distanceOnly || useDutyTrail || spreadFollowers || maxSpacing > minSpacing;
            var followNearby = useDutyTrail || plugin.Configuration.FollowNearby;
            if (useAltMateFollow)
                StopBmrFollow();
            var follow = followController.Update(local.Position, leaderObject.Position,
                leaderRotation, groundSpacing, nearby: followNearby,
                lateralOffset: spreadFollowers ? positionSample.LateralOffset : 0f,
                holdNearbyDistance: spreadFollowers && !useDutyTrail,
                trailTarget: onDutyTrail ? trailTarget : null, trailRemaining: trailRemaining,
                distanceOnly: distanceOnly);
            followState.Enter(follow.IsCatchingUp ? FollowState.CatchUp : FollowState.Following);
            if (!follow.ShouldMove) StopBmrFollow();
            if (follow.ShouldMove &&
                UpdateVnavRecovery(local.Position, follow.Target, follow.DistanceToTarget, 0.5f, now))
            {
                smoothFollow.Stop();
                LastAction = $"vnavmeshで追従復帰中（{distance:0.0}m）";
            }
            else if (follow.ShouldMove && !useAltMateFollow && TryStartBmrFollow(leader, now))
            {
                smoothFollow.Stop();
                LastAction = "BMRで追従中";
            }
            else if (follow.ShouldMove)
            {
                smoothFollow.Follow(follow.Direction, follow.Strength);
                LastAction = distanceOnly
                    ? $"距離だけ追従中（{distance:0.0}m）"
                    : onDutyTrail
                    ? $"リーダーが通った経路を追従中（{distance:0.0}m）"
                    : spreadFollowers
                    ? $"他のフォロワーと間隔を取って追従中（{distance:0.0}m）"
                    : followNearby
                    ? $"リーダーの近くへ移動中（{distance:0.0}m）"
                    : follow.IsCatchingUp
                    ? $"リーダー後方へCatchUp中（{distance:0.0}m）"
                    : $"リーダー後方を追従中（{distance:0.0}m）";
            }
            else
            {
                smoothFollow.Stop();
                StopVnavRecovery();
                followState.ResetProgress();
                LastAction = leader.Mounted
                    ? $"相乗りを再試行待ち（{distance:0.0}m）"
                    : distanceOnly
                        ? $"指定距離内で待機：距離だけ追従（{distance:0.0}m）"
                    : spreadFollowers
                        ? $"フォロワーごとの位置で待機（{distance:0.0}m）"
                    : followNearby
                        ? $"指定距離内で待機（{distance:0.0}m）"
                        : $"リーダー後方のDead Zone内で待機（{distance:0.0}m）";
            }
        }
    }

    private void UpdateLeaderInteractionBroadcast(DateTime now)
    {
        if (Plugin.Condition[ConditionFlag.InDeepDungeon] ||
            !IsLeader || !plugin.Configuration.LinkEnabled || runtimeStopped ||
            !plugin.Configuration.SyncLeaderInteractionEnabled)
        {
            leaderWasInInteraction = false;
            observedInteractionTargetDataId = 0;
            observedInteractionTargetUtc = default;
            return;
        }

        var target = Plugin.TargetManager.Target;
        if (target is not null && target.IsValid() && target.BaseId != 0 &&
            target.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Pc &&
            target.ObjectKind != Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure)
        {
            observedDutyObjectInteraction = CanSyncDutyObjects() &&
                target.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj;
            observedInteractionTargetDataId = target.BaseId;
            observedInteractionTargetName = target.Name.TextValue;
            observedInteractionTargetPosition = target.Position;
            observedInteractionTargetUtc = now;
        }

        if (target?.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure)
        {
            observedInteractionTargetDataId = 0;
            observedInteractionTargetUtc = default;
        }
        var inInteraction = Plugin.Condition.Any(
            ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent);
        if (inInteraction && !leaderWasInInteraction &&
            observedInteractionTargetDataId != 0 &&
            now - observedInteractionTargetUtc <= TimeSpan.FromSeconds(2))
        {
            if (!observedDutyObjectInteraction || lastNativeDutyObjectDataId != observedInteractionTargetDataId ||
                now - lastNativeDutyObjectInteractionUtc > TimeSpan.FromSeconds(2))
                BroadcastInteraction(observedInteractionTargetDataId, observedInteractionTargetName,
                    observedInteractionTargetPosition, observedDutyObjectInteraction);
        }
        leaderWasInInteraction = inInteraction;
    }

    private void BroadcastInteraction(uint dataId, string name, Vector3 position, bool dutyObjectInteraction)
    {
        if (sender is null)
            return;
        try
        {
            interactionSequence++;
            if (interactionSequence == 0)
                interactionSequence = 1;
            var message = new LinkedCharacterState
            {
                Protocol = CurrentProtocol,
                Sequence = NextSequence(),
                LinkKey = plugin.Configuration.LocalLinkKey,
                Kind = "interact",
                ContentId = Plugin.PlayerState.ContentId,
                TerritoryType = Plugin.ClientState.TerritoryType,
                InteractionSequence = interactionSequence,
                DutyObjectInteraction = dutyObjectInteraction,
                InteractionTargetDataId = dataId,
                InteractionTargetName = name,
                InteractionTargetX = position.X,
                InteractionTargetY = position.Y,
                InteractionTargetZ = position.Z,
            };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
            lock (senderLock)
                for (var i = 0; i < 3; i++)
                    sender?.Send(bytes, bytes.Length, new IPEndPoint(Group, Port));
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "NPC・オブジェクト操作の連携指示を送信できませんでした。");
        }
    }

    private unsafe bool UpdateFollowerInteraction(DateTime now)
    {
        // DD objects are shared, and object-kind checks alone do not identify every coffer.
        // Do not turn a relayed interaction into a straight-line movement through rooms.
        if (Plugin.Condition[ConditionFlag.InDeepDungeon])
        {
            if (pendingInteractionTargetDataId != 0)
            {
                Plugin.Log.Information($"AltMate DD: discarded interaction target {pendingInteractionTargetDataId} at {pendingInteractionTargetPosition}");
                smoothFollow.Stop();
            }
            ClearPendingInteraction();
            linkedInteractionConfirmationExpiresUtc = DateTime.MinValue;
            return false;
        }
        var occultAetheryteInteraction = IsOccultAetherytePosition(
            Plugin.ClientState.TerritoryType, pendingInteractionTargetPosition);
        // クレセントの転送網はリーダーと同時には開かない。目的地が確定するまで
        // 操作指示を保持し、確定後にだけ移動元を開いてLifestreamへ引き渡す。
        if (occultAetheryteInteraction && pendingOccultDestinationId == 0 &&
            pendingInteractionTargetDataId != 0 && now <= pendingInteractionExpiresUtc)
        {
            LastAction = "リーダーのエーテライト移動先を確認中";
            return true;
        }
        // The leader interaction packet for the source aetheryte can arrive again while
        // Lifestream is selecting a destination. Re-interacting with that object resets
        // TelepotTown and leaves the follower parked in the transfer menu.
        var allowOccultSourceOpen = occultAetheryteInteraction &&
                                    pendingOccultDestinationId != 0 && !IsAethernetMenuOpen();
        if ((!allowOccultSourceOpen && travelCoordinator.ActiveJob is not null) || IsAethernetMenuOpen() ||
            lifestreamBusyThisFrame || housingMovementActive)
        {
            ClearPendingInteraction();
            linkedInteractionConfirmationExpiresUtc = DateTime.MinValue;
            return false;
        }
        if (!plugin.Configuration.SyncLeaderInteractionEnabled ||
            pendingInteractionTargetDataId == 0 || now > pendingInteractionExpiresUtc)
        {
            ClearPendingInteraction();
            return false;
        }
        var dutyObjectInteraction = pendingDutyObjectInteraction;
        if (dutyObjectInteraction && (!CanSyncDutyObjects() ||
            pendingInteractionTerritory != Plugin.ClientState.TerritoryType ||
            !Plugin.PartyList.Any(member => (ulong)member.ContentId == plugin.Configuration.LinkLeaderContentId)))
        {
            ClearPendingInteraction();
            return false;
        }
        if (dutyObjectInteraction && IsBlocked())
        {
            smoothFollow.Stop();
            return true;
        }
        if (Plugin.Condition.Any(ConditionFlag.Occupied, ConditionFlag.OccupiedInEvent,
                ConditionFlag.OccupiedInQuestEvent, ConditionFlag.OccupiedInCutSceneEvent,
                ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
        {
            ClearPendingInteraction();
            return false;
        }

        var local = Plugin.ObjectTable.LocalPlayer;
        if (local is null)
            return false;
        var target = Plugin.ObjectTable
            .Where(x => x.IsValid() && x.IsTargetable && x.BaseId == pendingInteractionTargetDataId)
            .Where(x => !dutyObjectInteraction ||
                x.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj)
            .OrderBy(x => Vector3.DistanceSquared(x.Position, pendingInteractionTargetPosition))
            .FirstOrDefault();
        if (target is null)
            return false;
        // BaseId identifies an object type, not an instance. Never chase another copy
        // after the leader's object disappears, and never relay shared treasure interactions.
        if (target.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure ||
            Vector3.DistanceSquared(target.Position, pendingInteractionTargetPosition) > 9f)
        {
            ClearPendingInteraction();
            linkedInteractionConfirmationExpiresUtc = DateTime.MinValue;
            smoothFollow.Stop();
            return false;
        }

        var distance = Vector3.Distance(local.Position, target.Position);
        if (distance > (dutyObjectInteraction ? 2f : 2.8f))
        {
            StopVnavRecovery();
            smoothFollow.Follow(target.Position - local.Position,
                Math.Clamp((distance - 2f) / 3f, 0.3f, 1f));
            LastAction = $"リーダーの操作対象へ接近中（{distance:0.0}m）";
            return true;
        }
        if (now - lastInteractionAttemptUtc < TimeSpan.FromSeconds(1))
            return true;

        var native = (GameObject*)(void*)target.Address;
        var targetSystem = TargetSystem.Instance();
        if (native == null || targetSystem == null || !native->GetIsTargetable())
            return false;
        Plugin.TargetManager.Target = target;
        lastInteractionAttemptUtc = now;
        linkedInteractionConfirmationExpiresUtc = now.AddSeconds(5);
        dutyObjectConfirmationTerritory = Plugin.ClientState.TerritoryType;
        dutyObjectConfirmationTarget = dutyObjectInteraction ? target.Name.TextValue : string.Empty;
        targetSystem->InteractWithObject(native, false);
        LastAction = $"リーダーと同じ対象を操作：{target.Name.TextValue}";
        ClearPendingInteraction();
        return true;
    }

    private void ClearPendingInteraction()
    {
        pendingInteractionTerritory = 0;
        pendingDutyObjectInteraction = false;
        pendingInteractionTargetDataId = 0;
        pendingInteractionTargetName = string.Empty;
        pendingInteractionTargetPosition = default;
        pendingInteractionExpiresUtc = default;
    }

    private bool UpdateVnavRecovery(Vector3 localPosition, Vector3 leaderPosition,
        float distance, float spacing, DateTime now)
    {
        var tick = Environment.TickCount64;
        if (!EffectiveFollow.Recovery || !IsVnavmeshLoaded)
        {
            StopVnavRecovery();
            return false;
        }
        if (vnavRecoveryActive)
        {
            CompleteFollowPath();
            followState.Enter(FollowState.Recovery);
            if (distance <= spacing + 1f || tick - recoveryStartedAt > 15000 ||
                (tick - recoveryRequestAt > 1500 && !IsVnavMovementRunning()))
            {
                StopVnavRecovery();
                followState.ResetProgress();
                backendRetryAt = tick + 3000;
                return false;
            }
            if (tick - recoveryRequestAt >= 1500 &&
                Vector3.DistanceSquared(lastVnavDestination, leaderPosition) >= 4f)
                RequestVnavRecovery(leaderPosition, spacing, now);
            return true;
        }
        if (tick < backendRetryAt || !followState.NeedsRecovery(localPosition, distance, tick))
            return false;
        StopBmrFollow();
        backendRetryAt = tick + 3000;
        return RequestVnavRecovery(leaderPosition, spacing, now);
    }

    private bool RequestVnavRecovery(Vector3 destination, float spacing, DateTime now, bool fly = false)
    {
        var tick = Environment.TickCount64;
        if (!IsVnavmeshLoaded || combatBmrActive || followBmrOwned ||
            lifestreamBusyThisFrame || now < travelHandoffUntilUtc ||
            tick - recoveryRequestAt < 1000 || (!vnavRecoveryActive && IsVnavMovementRunning()))
            return vnavRecoveryActive;
        recoveryRequestAt = tick;
        try
        {
            var ready = Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc();
            if (!ready)
                return false;
            CompleteFollowPath();
            if (pendingFollowPath is not null) return true;
            if (vnavRecoveryActive && IsVnavMovementRunning() &&
                Vector3.DistanceSquared(lastVnavDestination, destination) < 4f &&
                tick - lastFollowPathRequestAt < 5000) return true;
            followPathCancellation?.Dispose();
            followPathCancellation = new CancellationTokenSource();
            followPathFlying = fly;
            lastFollowPathRequestAt = tick;
            pendingFollowPath = Plugin.PluginInterface
                .GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>>("vnavmesh.Nav.PathfindCancelable")
                .InvokeFunc(Plugin.ObjectTable.LocalPlayer!.Position, destination, fly, followPathCancellation.Token);
            // Observe failures even if a later stop discards this generation of the request.
            _ = pendingFollowPath.ContinueWith(task => { _ = task.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
            if (!vnavRecoveryActive) recoveryStartedAt = tick;
            vnavRecoveryActive = true;
            smoothFollow.Stop();
            lastVnavDestination = destination;
            return true;
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "vnavmeshへ追従復帰を依頼できませんでした。");
            return false;
        }
    }

    private void StopVnavRecovery()
    {
        followPathCancellation?.Cancel();
        followPathCancellation?.Dispose();
        followPathCancellation = null;
        pendingFollowPath = null;
        if (followPathIssued)
        {
            try
            {
                Plugin.PluginInterface.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction();
            }
            catch (Exception exception)
            {
                Plugin.Log.Verbose(exception, "vnavmeshの追従復帰を停止できませんでした。");
            }
        }
        followPathIssued = false;
        vnavRecoveryActive = false;
    }

    private bool IsVnavMovementRunning()
    {
        if (pendingFollowPath is not null) return true;
        try
        {
            return Plugin.PluginInterface
                       .GetIpcSubscriber<bool>("vnavmesh.SimpleMove.PathfindInProgress").InvokeFunc() ||
                   Plugin.PluginInterface
                       .GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc();
        }
        catch
        {
            return false;
        }
    }

    private void ResetPillionAttempts()
    {
        pillionAttemptCount = 0;
        pillionAttemptsStartedUtc = default;
    }

    private static bool IsLocalCharacterReady() =>
        Plugin.ClientState.IsLoggedIn && Plugin.PlayerState.IsLoaded &&
        Plugin.PlayerState.ContentId != 0 && Plugin.ObjectTable.LocalPlayer is not null &&
        Plugin.ClientState.TerritoryType != 0;

    private void ResetForLogout()
    {
        combatStackRequested = false;
        if (!Plugin.ClientState.IsLoggedIn)
            ResetDutySectionReceiver();
        SuspendFollowInput();
        dutyFollowTrail.Reset();
        ResetFollowerBmrStartup();
        ResetDutyExitSync();
        ResetMovementObservation();
        while (receivedStates.TryDequeue(out _))
        {
        }
        peers.Clear();
        lastReceivedSequences.Clear();
        StopBmrFollow();
        StopCombatAutomation();
        followState.Enter(FollowState.Idle);
        aethernetEvidence.Reset();
        lastAethernetSampleUtc = default;
        cityJumpConfirmed = residentialJumpConfirmed = false;
        travelCoordinator.Reset();
        followController.Reset();
        smoothFollow.Stop();
        StopVnavRecovery();
        ClearPendingInteraction();
        leaderWasInInteraction = false;
        ResetPillionAttempts();
        takeoffAttempts = 0;
        nextTakeoffAt = 0;
        mountedByRouletteFallback = false;
        combatAutomationActive = false;
        combatBmrActive = false;
        leaderCombatEndedUtc = null;
        linkedReturnRequested = false;
        returnConfirmationExpiresUtc = default;
        pendingGeneralAetheryteId = 0;
        pendingGeneralTravelExpiresUtc = default;
        pendingHousingWorldId = 0;
        pendingHousingTerritoryId = 0;
        pendingHousingWard = 0;
        pendingHousingPlot = 0;
        pendingHousingTravelExpiresUtc = default;
        pendingOccultDestinationId = 0;
        pendingOccultSourceId = 0;
        travelCoordinator.Cancel(TravelJobKind.OccultAethernet);
        occultSourceApproachActive = false;
        pendingOccultExpiresUtc = default;
        housingMovementActive = false;
        housingMovementObservedBusy = false;
        lifestreamBusyThisFrame = false;
        Interlocked.Exchange(ref outboundTeleportReady, 0);
        Interlocked.Exchange(ref outboundHousingReady, 0);
        leaderTravelBaselineReady = false;
        boundaryEvidence.Reset();
        ResetZoneBoundaryApproach();
        queuedLeaderCityAetheryteId = 0;
        queuedLeaderResidentialAetheryteId = 0;
        LastAction = "ログアウト中";
        localCharacterUnavailable = true;
        localCharacterReadySinceUtc = default;
    }

    private void ClearCrossWorldAutomation()
    {
        ResetDutySectionReceiver();
        dutyFollowTrail.Reset();
        ResetDutyExitSync();
        ResetMovementObservation();
        StopBmrFollow();
        StopCombatAutomation();
        followState.Enter(FollowState.Idle);
        aethernetEvidence.Reset();
        lastAethernetSampleUtc = default;
        cityJumpConfirmed = residentialJumpConfirmed = false;
        travelCoordinator.Reset();
        followController.Reset();
        smoothFollow.Stop();
        StopVnavRecovery();
        ClearPendingInteraction();
        leaderWasInInteraction = false;
        ResetPillionAttempts();
        takeoffAttempts = 0;
        nextTakeoffAt = 0;
        mountedByRouletteFallback = false;
        combatAutomationActive = false;
        leaderCombatEndedUtc = null;
        linkedReturnRequested = false;
        pendingGeneralAetheryteId = 0;
        pendingHousingWorldId = 0;
        pendingOccultDestinationId = 0;
        pendingOccultSourceId = 0;
        occultSourceApproachActive = false;
        queuedLeaderCityAetheryteId = 0;
        queuedLeaderResidentialAetheryteId = 0;
        leaderTravelBaselineReady = false;
        boundaryEvidence.Reset();
        ResetZoneBoundaryApproach();
    }


    private static unsafe bool TryRidePillion(
        Dalamud.Game.ClientState.Objects.Types.IGameObject target)
    {
        var local = Plugin.ObjectTable.LocalPlayer;
        if (target.Address == nint.Zero || local is null || local.Address == nint.Zero)
            return false;
        if (Plugin.Condition[ConditionFlag.Mounted] ||
            Plugin.Condition[ConditionFlag.RidingPillion] ||
            Vector3.Distance(local.Position, target.Position) > 5f)
            return false;
        try
        {
            // RidePillionは乗せてもらう対象BattleCharaに対して座席を指定する。
            Plugin.TargetManager.Target = target;
            ((BattleChara*)target.Address)->RidePillion(0);
            return true;
        }
        catch (Exception exception)
        {
            Plugin.Log.Error(exception, "相乗り要求を実行できませんでした。");
            return false;
        }
    }

    private static bool IsAutomationSuspended() => Plugin.Condition.Any(
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
        ConditionFlag.Occupied, ConditionFlag.OccupiedInEvent,
        ConditionFlag.OccupiedInQuestEvent, ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.TradeOpen,
        ConditionFlag.Unconscious);

    private static bool IsBlocked() => Plugin.Condition.Any(
        ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51,
        ConditionFlag.Occupied, ConditionFlag.OccupiedInEvent,
        ConditionFlag.OccupiedInQuestEvent, ConditionFlag.OccupiedInCutSceneEvent,
        ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.Crafting, ConditionFlag.Gathering, ConditionFlag.TradeOpen,
        ConditionFlag.Unconscious, ConditionFlag.Casting, ConditionFlag.Casting87);

    private static uint GetLifestreamId(string ipcName)
    {
        try
        {
            return IsPluginLoaded("Lifestream")
                ? Plugin.PluginInterface.GetIpcSubscriber<uint>(ipcName).InvokeFunc()
                : 0;
        }
        catch
        {
            return 0;
        }
    }

    public void Dispose()
    {
        ClearBoundaryRejoin();
        RestoreBmrCombatDistance();
        DisposeBmrRoleDodge();
        StopBmrFollow();
        if (combatAutomationActive)
            StopCombatAutomation();
        StopVnavRecovery();
        smoothFollow.Dispose();
        useActionHook?.Disable();
        useActionHook?.Dispose();
        teleportHook?.Disable();
        teleportHook?.Dispose();
        dutyObjectInteractionHook?.Disable();
        dutyObjectInteractionHook?.Dispose();
        OnSelectYesnoClosed();
        StopLinkedRoulette();
        Plugin.DutyState.DutyCompleted -= ObserveLinkedRouletteCompletion;
        Plugin.Framework.Update -= OnFrameworkUpdate;
        cancellation.Cancel();
        receiver?.Dispose();
        lock (senderLock)
        {
            sender?.Dispose();
            sender = null;
        }
        // Dispose中に待機するとゲームスレッドを止めるため、受信タスクは
        // receiverのDisposeによる終了だけを監視し、継続処理は行わない。
        _ = receiveTask;
        cancellation.Dispose();
    }
}

internal readonly record struct OccultAetheryte(uint TerritoryType, uint PlaceNameId, float X, float Z);

public sealed class LinkedCharacterState
{
    public ulong PlayerObjectId { get; set; }
    public string? BmrPreset { get; set; }
    public bool BmrPresetKnown { get; set; }
    public bool BmrForceDisabled { get; set; }
    public bool? BmrAiEnabled { get; set; }
    public Guid BmrAiOperation { get; set; }
    public int Protocol { get; set; }
    public uint Sequence { get; set; }
    public string LinkKey { get; set; } = string.Empty;
    public string Kind { get; set; } = "state";
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明";
    public string WorldName { get; set; } = "不明";
    public uint TerritoryType { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Rotation { get; set; }
    public string JobName { get; set; } = "—";
    public uint CurrentHp { get; set; }
    public uint MaxHp { get; set; }
    public bool InCombat { get; set; }
    public bool CombatStackRequested { get; set; }
    public bool Mounted { get; set; }
    public bool RidingPillion { get; set; }
    public bool Flying { get; set; }
    public bool InDuty { get; set; }
    public uint DutySectionGeneration { get; set; }
    public bool DutySectionLoading { get; set; }
    public byte CastActionType { get; set; }
    public uint CastActionId { get; set; }
    public uint ActiveAetheryteId { get; set; }
    public uint ActiveCustomAetheryteId { get; set; }
    public uint ActiveResidentialAetheryteId { get; set; }
    public string LastAction { get; set; } = string.Empty;
    public string CombatStatus { get; set; } = string.Empty;
    public string OccultTravelStatus { get; set; } = string.Empty;
    public string GeneralTravelStatus { get; set; } = string.Empty;
    public string HousingTravelStatus { get; set; } = string.Empty;
    public string AreaSyncStatus { get; set; } = string.Empty;
    public string TreasureStatus { get; set; } = string.Empty;
    public string WorldLinkStatus { get; set; } = string.Empty;
    public uint DestinationAetheryteId { get; set; }
    public byte DestinationSubIndex { get; set; }
    public ushort HousingWorldId { get; set; }
    public ushort HousingTerritoryId { get; set; }
    public byte HousingWard { get; set; }
    public byte HousingPlot { get; set; }
    public ulong HousingHouseId { get; set; }
    public DateTime ReceivedAtUtc { get; set; }
    public bool LinkEnabled { get; set; }
    public ulong LeaderContentId { get; set; }
    public bool AutoFollow { get; set; }
    public bool SyncJumpEnabled { get; set; }
    public bool SyncSprintEnabled { get; set; }
    public long MovementActionSentAtUnixMilliseconds { get; set; }
    public bool AutoRidePillion { get; set; }
    public bool MountRouletteFallbackEnabled { get; set; }
    public bool AutoAcceptPartyInviteEnabled { get; set; }
    public bool PauseInCombat { get; set; }
    public bool FollowNearby { get; set; }
    public float FollowDistance { get; set; }
    public bool PreferBossModFollow { get; set; }
    public bool VnavmeshStuckRecoveryEnabled { get; set; }
    public bool SyncLeaderInteractionEnabled { get; set; }
    public bool CombatLinkEnabled { get; set; }
    public bool AutoBarrierLeaderEnabled { get; set; }
    public bool UseBossModReborn { get; set; }
    public BossModCombatRole BossModRole { get; set; }
    public bool UseRotationSolverReborn { get; set; }
    public float DeepDungeonCombatDelaySeconds { get; set; } = 3f;
    public float CombatStopDelaySeconds { get; set; }
    public bool OccultAethernetSyncEnabled { get; set; }
    public bool SyncReturnEnabled { get; set; }
    public bool SyncDutyCommenceEnabled { get; set; }
    public bool SyncTeleportInvitationEnabled { get; set; }
    public bool SyncRegularTeleportEnabled { get; set; }
    public bool SyncCityAethernetEnabled { get; set; }
    public bool SyncResidentialAethernetEnabled { get; set; }
    public bool SyncZoneBoundaryEnabled { get; set; }
    public bool SyncFreeCompanyEstateEnabled { get; set; }
    public bool AutoOpenNearbyTreasureEnabled { get; set; }
    public uint InteractionSequence { get; set; }
    public bool DutyObjectInteraction { get; set; }
    public uint InteractionTargetDataId { get; set; }
    public string InteractionTargetName { get; set; } = string.Empty;
    public float InteractionTargetX { get; set; }
    public float InteractionTargetY { get; set; }
    public float InteractionTargetZ { get; set; }
    public long SharedConfigurationRevision { get; set; }
    public ulong TargetContentId { get; set; }
    public ushort EmoteId { get; set; }
}
