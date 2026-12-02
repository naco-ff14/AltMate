using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private DateTime nextTankStanceCheckUtc;

    private unsafe void UpdateTankStance(DateTime now)
    {
        if (!plugin.Configuration.LinkEnabled || runtimeStopped ||
            plugin.Configuration.LinkLeaderContentId == 0 ||
            !plugin.Configuration.AutoTankStanceEnabled || now < nextTankStanceCheckUtc)
            return;

        nextTankStanceCheckUtc = now.AddSeconds(1);
        var (actionId, statusId) = Plugin.PlayerState.ClassJob.RowId switch
        {
            1 or 19 => (28u, 79u),   // Iron Will
            3 or 21 => (48u, 91u),   // Defiance
            32 => (3629u, 743u),     // Grit
            37 => (16142u, 1833u),   // Royal Guard
            _ => (0u, 0u),
        };
        if (actionId == 0 || Plugin.ClientState.IsPvP || IsBlocked() ||
            Plugin.Condition.Any(ConditionFlag.Mounted, ConditionFlag.RidingPillion) ||
            Plugin.ObjectTable.LocalPlayer is not { } local || local.CurrentHp == 0 ||
            local.StatusList.Any(status => status.StatusId == statusId))
            return;

        var manager = ActionManager.Instance();
        if (manager != null && manager->GetActionStatus(ActionType.Action, actionId, local.GameObjectId) == 0 &&
            manager->UseAction(ActionType.Action, actionId, local.GameObjectId))
        {
            nextTankStanceCheckUtc = now.AddSeconds(5);
            LastAction = "タンクスタンスを有効化";
        }
    }
}
