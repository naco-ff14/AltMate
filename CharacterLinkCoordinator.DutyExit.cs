using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using System;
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

    private void ResetDutyExitSync()
    {
        sharedDungeonTerritory = 0;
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
                if (IsDungeon() &&
                    Plugin.ObjectTable.PlayerObjects.Any(player =>
                        player.GameObjectId == leader.PlayerObjectId &&
                        player.Name.TextValue.Equals(leader.CharacterName, StringComparison.OrdinalIgnoreCase)))
                {
                    sharedDungeonTerritory = territory;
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

        if (!IsDungeon())
        {
            ResetDutyExitSync();
            return false;
        }
        dutyExitRequested = true;
        EventFramework.LeaveCurrentContent();
        AreaSyncStatus = "リーダーに合わせてIDの退出を要求";
        return true;
    }

    private static bool IsInStableDutyTerritory() =>
        Plugin.Condition[ConditionFlag.BoundByDuty] &&
        !Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51);

    private static unsafe bool IsDungeon()
    {
        var framework = EventFramework.Instance();
        var director = framework != null ? framework->GetInstanceContentDirector() : null;
        return director != null && director->InstanceContentType == InstanceContentType.Dungeon;
    }
}
