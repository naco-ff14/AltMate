using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using System;
using System.Collections.Generic;
using System.Linq;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private static readonly TimeSpan DutyExitWindow = TimeSpan.FromSeconds(30);
    private uint sharedDungeonTerritory;
    private ulong sharedDungeonLeaderObjectId;
    private DateTime lastSharedDungeonStateUtc;
    private DateTime dutyExitExpiresUtc;
    private bool dutyExitRequested;
    private bool sharedLightRouletteTrial;
    private bool sharedLightRouletteTrialCleared;

    private void ResetDutyExitSync()
    {
        sharedDungeonTerritory = 0;
        sharedLightRouletteTrial = false;
        sharedLightRouletteTrialCleared = false;
        sharedDungeonLeaderObjectId = 0;
        lastSharedDungeonStateUtc = default;
        dutyExitExpiresUtc = default;
        dutyExitRequested = false;
    }

    private unsafe bool UpdateDutyExitSync(LinkedCharacterState leader, DateTime now)
    {
        var territory = Plugin.ClientState.TerritoryType;
        if (sharedDungeonTerritory != territory)
            ResetDutyExitSync();

        if (leader.InDuty && leader.TerritoryType == territory)
        {
            if (sharedDungeonLeaderObjectId != leader.PlayerObjectId)
                ResetDutyExitSync();
            if (sharedDungeonTerritory == 0 && leader.PlayerObjectId != 0)
            {
                // 同じ地域IDだけでは別インスタンスを区別できない。
                var linkedTrial = IsLightPartyTrial(territory) && AllTrialPartyClientsLinked(leader, territory, now);
                if ((IsDungeon() || linkedTrial) &&
                    Plugin.ObjectTable.PlayerObjects.Any(player =>
                        player.GameObjectId == leader.PlayerObjectId &&
                        player.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase)))
                {
                    sharedDungeonTerritory = territory;
                    sharedLightRouletteTrial = linkedTrial;
                    sharedDungeonLeaderObjectId = leader.PlayerObjectId;
                }
            }

            if (sharedDungeonTerritory != 0)
                lastSharedDungeonStateUtc = leader.ReceivedAtUtc;
            dutyExitExpiresUtc = default;
            dutyExitRequested = false;
            return false;
        }

        if (sharedDungeonTerritory == 0 || leader.TerritoryType == territory)
            return false;
        if (leader.InDuty ||
            (dutyExitExpiresUtc == default && now - lastSharedDungeonStateUtc > DutyExitWindow))
        {
            ResetDutyExitSync();
            return false;
        }

        if (dutyExitExpiresUtc == default)
            dutyExitExpiresUtc = now + DutyExitWindow;
        if (now >= dutyExitExpiresUtc)
        {
            AreaSyncStatus = "ID退出の待機時間を超過";
            ResetDutyExitSync();
            return false;
        }

        // A manual early departure must not pull the rest of the group out of a trial.
        if (sharedLightRouletteTrial &&
            (!IsLightPartyTrial(territory) ||
             !LinkedRouletteSession.CanFollowTrialExit(sharedDungeonTerritory, territory, sharedLightRouletteTrialCleared)))
        {
            AreaSyncStatus = "討伐戦のクリア未確認：退出しない";
            return false;
        }

        ReleaseFollowMovement();
        StopCombatAutomation();
        if (dutyExitRequested)
            return true;

        if (Plugin.Condition[ConditionFlag.InCombat] || IsBlocked() ||
            !EventFramework.CanLeaveCurrentContent())
        {
            AreaSyncStatus = "リーダーがIDを退出：退出できる状態を待機中";
            return true;
        }

        if (!sharedLightRouletteTrial && !IsDungeon())
        {
            ResetDutyExitSync();
            return false;
        }
        dutyExitRequested = true;
        EventFramework.LeaveCurrentContent();
        AreaSyncStatus = sharedLightRouletteTrial
            ? "クリア済みの討伐戦をリーダーに合わせて退出"
            : "リーダーに合わせてIDの退出を要求";
        return true;
    }

    private static bool IsInStableDutyTerritory() =>
        Plugin.Condition[ConditionFlag.BoundByDuty] &&
        !Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    private bool AllTrialPartyClientsLinked(LinkedCharacterState leader, uint territory, DateTime now)
    {
        if (Plugin.PartyList.Length != 4 || Plugin.PartyList.IsAlliance)
            return false;

        var world = Plugin.PlayerState.CurrentWorld.Value.Name.ToString();
        var members = Plugin.PartyList.Select(member => (ulong)member.ContentId).ToArray();
        return LinkedRouletteSession.HasFourLinkedTrialMembers(members, Plugin.PlayerState.ContentId,
            leader.ContentId, id =>
            {
                var state = id == leader.ContentId ? leader : peers.GetValueOrDefault(id);
                return state is { LinkEnabled: true, InDuty: true } &&
                    state.LeaderContentId == leader.ContentId && state.TerritoryType == territory &&
                    now - state.ReceivedAtUtc < TimeSpan.FromSeconds(3) &&
                    state.WorldName.Equals(world, StringComparison.OrdinalIgnoreCase);
            });
    }

    private void ObserveSharedRouletteTrialClear(uint territory)
    {
        if (sharedLightRouletteTrial && territory != 0 && sharedDungeonTerritory == territory &&
            Plugin.ClientState.TerritoryType == territory)
            sharedLightRouletteTrialCleared = true;
    }

    private static bool IsDungeon() => GetCurrentDutyInstanceType() == InstanceContentType.Dungeon;

    private static bool IsLightPartyTrial(uint territory) =>
        GetCurrentDutyInstanceType() == InstanceContentType.Trial && GetMatchingDutyMemberType(territory) == 2;

    private static uint GetMatchingDutyMemberType(uint territory)
    {
        var current = Plugin.DutyState.ContentFinderCondition;
        return territory != 0 && current.IsValid && current.Value.TerritoryType.RowId == territory
            ? current.Value.ContentMemberType.RowId : 0;
    }

    private static unsafe InstanceContentType? GetCurrentDutyInstanceType()
    {
        var framework = EventFramework.Instance();
        var director = framework != null ? framework->GetInstanceContentDirector() : null;
        return director != null ? director->InstanceContentType : null;
    }
}
