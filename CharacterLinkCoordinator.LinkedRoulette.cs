using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Ipc.Exceptions;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using DutyRow = Lumina.Excel.Sheets.ContentFinderCondition;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using RouletteSheet = Lumina.Excel.Sheets.ContentRoulette;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private readonly LinkedRouletteSession linkedRoulette = new();
    private DateTime rouletteDeadlineUtc;
    private DateTime nextRouletteCheckUtc;
    private DateTime roulettePartyMissingSinceUtc;
    private bool rouletteQueueObserved;
    private bool rouletteQueueReady;
    private DateTime rouletteDriverStartDeadlineUtc;
    private bool rouletteOwnsAutoDuty;

    private bool rouletteSawAutoDutyStart;

    internal bool IsLinkedRouletteRunning => linkedRoulette.Active;
    internal string LinkedRouletteStatus { get; private set; } = string.Empty;
    internal string LinkedRouletteProgress => $"{linkedRoulette.Completed}/{linkedRoulette.Count}";

    internal static bool IsFixedDungeon(DutyRow row) =>
        row.ContentType.RowId == 2 && row.ContentMemberType.RowId == 2 &&
        row.TerritoryType.RowId != 0 && !row.Name.IsEmpty;

    internal void StartLinkedRoulette(byte roulette, int runs, uint dungeonId = 0)
    {
        if (linkedRoulette.Active)
            return;
        if (!IsLocalCharacterReady() || !CanOwnRoulette() || IsBlocked() ||
            Plugin.Condition.Any(ConditionFlag.BoundByDuty, ConditionFlag.InDutyQueue, ConditionFlag.InCombat))
        {
            LinkedRouletteStatus = Loc.L("連携中の4人PTのリーダーが、未申請の状態で開始してください。",
                "Start from the linked light-party leader while outside a duty and not queued.");
            return;
        }
        if (!plugin.Configuration.SyncDutyCommenceEnabled || !plugin.Configuration.AutoFollowEnabled ||
            !plugin.Configuration.CombatLinkEnabled)
        {
            LinkedRouletteStatus = Loc.L("フォロワーの突入承認・自動追従・戦闘連携をONにしてください。",
                "Enable follower commencement, automatic follow and combat linking first.");
            return;
        }

        var members = GetRouletteParty();
        var now = DateTime.UtcNow;
        if (members.Length != 4 || !AllRouletteFollowersReady(members, now, inDuty: false))
        {
            LinkedRouletteStatus = Loc.L("同じエリアに4人を揃え、全員の連携・自動追従・戦闘連携・突入同期とバージョンを確認してください。",
                "Check all four clients: same area, link, auto-follow, combat link, duty commence sync and matching versions.");
            return;
        }
        if (!linkedRoulette.Begin(roulette, runs, Plugin.PlayerState.ContentId, members, dungeonId))
        {
            LinkedRouletteStatus = Loc.L("コンテンツと周回数を確認してください。", "Check the roulette and number of runs.");
            return;
        }

        rouletteDeadlineUtc = now.AddSeconds(45);
        roulettePartyMissingSinceUtc = default;
        rouletteQueueObserved = false;
        rouletteSawAutoDutyStart = false;
        nextRouletteCheckUtc = now;
        LinkedRouletteStatus = Loc.L("申請の準備中", "Preparing to queue");
    }

    internal void StopLinkedRoulette()
    {
        if (!linkedRoulette.Active)
            return;
        HaltLinkedRoulette("停止しました。申請済みの場合は、必要に応じてゲーム内で取り消してください。",
            "Stopped. If a queue is still open, withdraw it manually if needed.");
    }

    private void HaltLinkedRoulette(string japanese, string english)
    {
        linkedRoulette.Stop();
        LinkedRouletteStatus = Loc.L(japanese, english);
        if (!rouletteOwnsAutoDuty)
            return;

        rouletteOwnsAutoDuty = false;
        // Only stop the one run this session started, never another AutoDuty session.
        if (!Plugin.ClientState.IsLoggedIn || linkedRoulette.Territory != Plugin.ClientState.TerritoryType)
            return;
        try
        {
            Plugin.PluginInterface.GetIpcSubscriber<object>("AutoDuty.Stop").InvokeAction();
        }
        catch (IpcError exception)
        {
            Plugin.Log.Verbose(exception, "Could not stop the AltMate-owned AutoDuty run.");
        }
    }

    private bool CanOwnRoulette()
    {
        if (!plugin.Configuration.LinkEnabled || !IsLeader || runtimeStopped || Plugin.ClientState.IsPvP ||
            Plugin.PartyList.Length != 4 || Plugin.PartyList.IsAlliance)
            return false;
        var index = Plugin.PartyList.PartyLeaderIndex;
        return index < 4 && (ulong)(Plugin.PartyList[(int)index]?.ContentId ?? 0) == Plugin.PlayerState.ContentId;
    }

    private static ulong[] GetRouletteParty() =>
        Plugin.PartyList.Select(member => (ulong)member.ContentId).ToArray();

    private bool AllRouletteFollowersReady(ulong[] members, DateTime now, bool inDuty)
    {
        var owner = Plugin.PlayerState.ContentId;
        var territory = Plugin.ClientState.TerritoryType;
        var world = Plugin.PlayerState.CurrentWorld.Value.Name.ToString();
        return members.All(id => id == owner || (peers.TryGetValue(id, out var peer) &&
            now - peer.ReceivedAtUtc < TimeSpan.FromSeconds(3) && peer.LinkEnabled &&
            LinkedRouletteSession.FollowerConfigured(peer.AutoFollow, peer.CombatLinkEnabled, peer.SyncDutyCommenceEnabled) &&
            peer.LeaderContentId == owner && peer.TerritoryType == territory &&
            peer.InDuty == inDuty && (inDuty || !peer.InCombat && !peer.Mounted && !peer.RidingPillion) &&
            string.Equals(peer.WorldName, world, StringComparison.OrdinalIgnoreCase)));
    }

    private void ObserveLinkedRouletteCompletion(IDutyStateEventArgs args)
    {
        ObserveSharedRouletteTrialClear(args.TerritoryType.RowId);
        // Only the native duty-complete event counts. Individual bosses or combat lulls do not.
        if (linkedRoulette.Cleared(args.TerritoryType.RowId))
        {
            rouletteDeadlineUtc = DateTime.UtcNow.AddMinutes(5);
            LinkedRouletteStatus = Loc.L("クリア確認済み。全員の退出待ち。", "Clear counted. Waiting for the party to exit.");
        }
    }

    private unsafe void UpdateLinkedRoulette(DateTime now)
    {
        if (!linkedRoulette.Active || now < nextRouletteCheckUtc)
            return;
        nextRouletteCheckUtc = now.AddMilliseconds(300);
        if (Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
            return;

        var inDuty = Plugin.Condition[ConditionFlag.BoundByDuty];
        var phase = linkedRoulette.Phase;
        var finder = ContentsFinder.Instance();
        var queue = finder != null ? finder->GetQueueInfo() : null;
        if (queue == null || !plugin.Configuration.LinkEnabled || !IsLeader || runtimeStopped ||
            !plugin.Configuration.SyncDutyCommenceEnabled || !plugin.Configuration.AutoFollowEnabled ||
            !plugin.Configuration.CombatLinkEnabled || Plugin.ClientState.IsPvP)
        {
            HaltLinkedRoulette("連携条件が変わったため停止", "Stopped because linked conditions changed");
            return;
        }
        if (now >= rouletteDeadlineUtc)
        {
            HaltLinkedRoulette("周回待機がタイムアウトしました。現在のコンテンツ・申請状態を確認してください。",
                "Roulette timeout. Check the current duty or queue.");
            return;
        }

        var members = GetRouletteParty();
        var sameParty = CanOwnRoulette() && linkedRoulette.SameParty(members);
        if (!sameParty || (phase == LinkedRoulettePhase.Running && inDuty &&
            !AllRouletteFollowersReady(members, now, inDuty: true)))
        {
            if (phase == LinkedRoulettePhase.Matching || phase == LinkedRoulettePhase.Waiting)
            {
                HaltLinkedRoulette("同じ4人PTではないため申請・突入を停止", "Stopped queue or commencement: the four-character party changed");
                return;
            }
            if (roulettePartyMissingSinceUtc == default)
                roulettePartyMissingSinceUtc = now;
            if (now - roulettePartyMissingSinceUtc >= TimeSpan.FromSeconds(15))
                HaltLinkedRoulette("4人PTが揃わないため停止", "Stopped because the original party did not return");
            return;
        }
        roulettePartyMissingSinceUtc = default;

        switch (phase)
        {
            case LinkedRoulettePhase.Waiting:
                if (inDuty || queue->QueueState != ContentsFinderQueueState.None ||
                    Plugin.Condition[ConditionFlag.InDutyQueue])
                {
                    HaltLinkedRoulette("別のコンテンツまたは申請があるため停止", "Stopped: another duty or queue is active");
                    return;
                }
                if (!AllRouletteFollowersReady(members, now, inDuty: false) ||
                    IsBlocked() || lifestreamBusyThisFrame || housingMovementActive ||
                    Plugin.Condition.Any(ConditionFlag.InCombat, ConditionFlag.Mounted, ConditionFlag.RidingPillion))
                {
                    LinkedRouletteStatus = Loc.L("同じエリアに4人が揃うのを待機中", "Waiting for all four in the same area");
                    return;
                }
                if (finder->IsUnrestrictedParty || finder->IsExplorerMode || finder->IsMinimalIL)
                {
                    HaltLinkedRoulette("CFの制限解除・自由探索・下限ILをOFFにしてください。",
                        "Turn off unrestricted party, explorer mode and minimum item level.");
                    return;
                }
                var dungeonId = linkedRoulette.DungeonId;
                if (dungeonId != 0)
                {
                    if (!Plugin.DataManager.GetExcelSheet<DutyRow>().TryGetRow(dungeonId, out var dungeon) || !IsFixedDungeon(dungeon))
                    {
                        HaltLinkedRoulette("選択した4人用IDを確認できません。", "Could not verify the selected dungeon.");
                        return;
                    }
                }
                else if (Plugin.DataManager.GetExcelSheet<RouletteSheet>() is not { } sheet ||
                    !sheet.TryGetRow(linkedRoulette.RouletteId, out var row) || row.ContentMemberType.RowId != 2)
                {
                    HaltLinkedRoulette("4人用ルーレットのデータを確認できません。", "Could not verify that this is a light-party roulette.");
                    return;
                }
                if (!TryCheckAutoDuty(out var isStopped))
                {
                    HaltLinkedRoulette("リーダーのAutoDutyで「自動退出」「クリア後のみ退出」をONにしてください（対応版が必要）。",
                        "The leader needs a compatible AutoDuty with Auto Exit Duty and Only Exit When Duty Done enabled.");
                    return;
                }
                if (!isStopped)
                {
                    LinkedRouletteStatus = Loc.L("AutoDutyが停止するのを待機中", "Waiting for AutoDuty to stop");
                    return;
                }
                rouletteQueueObserved = false;
                rouletteQueueReady = false;
                linkedRoulette.Submitted();
                rouletteDeadlineUtc = now.AddSeconds(15);
                if (dungeonId != 0)
                    queue->QueueDuties(&dungeonId, 1);
                else
                    queue->QueueRoulette(linkedRoulette.RouletteId);
                LinkedRouletteStatus = Loc.L("コンテンツに申請しました", "Duty queue requested");
                break;

            case LinkedRoulettePhase.Matching:
                if (inDuty)
                {
                    if (!rouletteQueueObserved || !rouletteQueueReady)
                    {
                        HaltLinkedRoulette("申請したルーレットの突入を確認できません。", "Could not verify admission from the selected roulette.");
                        return;
                    }
                    linkedRoulette.Entered();
                    rouletteDeadlineUtc = now.AddMinutes(3);
                    LinkedRouletteStatus = Loc.L("4人の突入を待機中", "Waiting for all four to enter");
                    return;
                }
                var state = queue->QueueState;
                var queuedId = queue->QueuedContentRouletteId;
                var fixedId = linkedRoulette.DungeonId;
                var matches = fixedId == 0 ? queuedId == linkedRoulette.RouletteId :
                    queuedId == 0 && queue->QueuedEntries[0].ContentType == ContentsType.Regular &&
                    queue->QueuedEntries[0].Id == fixedId;
                if (LinkedRouletteSession.QueueChanged(rouletteQueueObserved,
                    state != ContentsFinderQueueState.None, matches, queuedId != 0 || queue->QueuedEntries[0].Id != 0))
                {
                    rouletteQueueReady = false;
                    HaltLinkedRoulette("申請が終了・変更されたため再申請しません。", "The queue ended or changed; not requeueing.");
                    return;
                }
                if (state != ContentsFinderQueueState.None && matches)
                {
                    if (!rouletteQueueObserved)
                    {
                        rouletteQueueObserved = true;
                        rouletteDeadlineUtc = now.AddMinutes(5);
                    }
                    if (state is ContentsFinderQueueState.Ready or ContentsFinderQueueState.Accepted or ContentsFinderQueueState.InContent)
                        rouletteQueueReady = !queue->PoppedContentIsInProgress && (fixedId == 0 ||
                            queue->PoppedQueueEntry.ContentType == ContentsType.Regular && queue->PoppedQueueEntry.Id == fixedId);
                    if (state == ContentsFinderQueueState.Ready && rouletteQueueReady &&
                        now - lastDutyCommenceUtc >= TimeSpan.FromSeconds(2) && !IsBlocked() &&
                        AllRouletteFollowersReady(members, now, inDuty: false))
                        TryCommenceDuty(now);
                }
                break;

            case LinkedRoulettePhase.Arriving:
                if (!inDuty)
                {
                    HaltLinkedRoulette("コンテンツから退出したため停止", "Stopped because the duty was left");
                    return;
                }
                if (!Plugin.DutyState.IsDutyStarted || IsBlocked() ||
                    !AllRouletteFollowersReady(members, now, inDuty: true))
                    return;
                var territory = Plugin.ClientState.TerritoryType;
                if (linkedRoulette.DungeonId != 0 && (!Plugin.DataManager.GetExcelSheet<DutyRow>()
                    .TryGetRow(linkedRoulette.DungeonId, out var expected) || expected.TerritoryType.RowId != territory))
                {
                    HaltLinkedRoulette("選択したIDと突入先が異なるため停止", "Stopped because the entered dungeon differs from the selection");
                    return;
                }
                var instanceType = GetCurrentDutyInstanceType();
                var memberType = GetMatchingDutyMemberType(territory);
                if (!LinkedRouletteSession.CanRunDuty(memberType, instanceType == InstanceContentType.Dungeon,
                    instanceType == InstanceContentType.Trial) || !TryStartRouletteAutoDuty(territory))
                {
                    HaltLinkedRoulette("AutoDutyの対応ルートがない、または別の動作中です。この回は手動で進めてください。",
                        "No usable AutoDuty route, or AutoDuty is busy. Complete this duty manually.");
                    return;
                }
                linkedRoulette.StartDuty(territory);
                rouletteSawAutoDutyStart = false;
                rouletteDriverStartDeadlineUtc = now.AddSeconds(15);
                rouletteDeadlineUtc = now.AddHours(2);
                LinkedRouletteStatus = Loc.L("AutoDutyで攻略中", "Running this duty through AutoDuty");
                break;

            case LinkedRoulettePhase.Running:
                if (!inDuty || Plugin.ClientState.TerritoryType != linkedRoulette.Territory)
                {
                    rouletteOwnsAutoDuty = false;
                    HaltLinkedRoulette("クリア確認前に退出したため、回数に加えず停止", "Left before a clear; stopped without counting it");
                }
                else if (!TryObserveRouletteAutoDuty(out var stopped) || (stopped && (rouletteSawAutoDutyStart || now >= rouletteDriverStartDeadlineUtc)))
                {
                    HaltLinkedRoulette("クリア確認前にAutoDutyが停止したため、再申請しません。", "AutoDuty stopped before the clear; not requeueing.");
                }
                else if (!stopped)
                {
                    rouletteSawAutoDutyStart = true;
                }
                break;

            case LinkedRoulettePhase.Returning:
                if (inDuty)
                    return;
                rouletteOwnsAutoDuty = false;
                if (!AllRouletteFollowersReady(members, now, inDuty: false))
                    return;
                linkedRoulette.Returned();
                rouletteDeadlineUtc = now.AddSeconds(45);
                LinkedRouletteStatus = linkedRoulette.Active
                    ? Loc.L("次の申請を準備中", "Preparing the next queue")
                    : Loc.L("指定回数のクリア完了", "Requested clears complete");
                break;
        }
    }

    private static bool TryCheckAutoDuty(out bool stopped)
    {
        stopped = false;
        if (!IsPluginLoaded("AutoDuty"))
            return false;
        try
        {
            var config = Plugin.PluginInterface.GetIpcSubscriber<string, string>("AutoDuty.GetConfig");
            return bool.TryParse(config.InvokeFunc("DutyConfig.AutoExitDuty"), out var exit) && exit &&
                bool.TryParse(config.InvokeFunc("DutyConfig.OnlyExitWhenDutyDone"), out var onClear) && onClear &&
                TryObserveRouletteAutoDuty(out stopped);
        }
        catch (IpcError)
        {
            return false;
        }
    }

    private static bool TryObserveRouletteAutoDuty(out bool stopped)
    {
        stopped = false;
        try
        {
            stopped = Plugin.PluginInterface.GetIpcSubscriber<bool>("AutoDuty.IsStopped").InvokeFunc();
            return true;
        }
        catch (IpcError)
        {
            return false;
        }
    }

    private bool TryStartRouletteAutoDuty(uint territory)
    {
        if (!TryCheckAutoDuty(out var isStopped) || !isStopped)
            return false;
        try
        {
            if (!Plugin.PluginInterface.GetIpcSubscriber<uint, bool>("AutoDuty.ContentHasPath").InvokeFunc(territory))
                return false;
            Plugin.PluginInterface.GetIpcSubscriber<uint, int, bool, object>("AutoDuty.Run").InvokeAction(territory, 1, true);
            rouletteOwnsAutoDuty = true;
            return true;
        }
        catch (IpcError exception)
        {
            Plugin.Log.Verbose(exception, "Could not start AutoDuty for the selected roulette.");
            return false;
        }
    }
}
