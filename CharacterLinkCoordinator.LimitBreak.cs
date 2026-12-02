using System;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private const uint LimitBreakGeneralActionId = 3;
    private DateTime nextLimitBreakCheckUtc;

    private unsafe void UpdateLimitBreak(DateTime now)
    {
        var config = plugin.Configuration;
        var leaderId = config.LinkLeaderContentId;
        var assignee = config.LimitBreakCharacterId == 0 ? leaderId : config.LimitBreakCharacterId;
        if (!config.LinkEnabled || runtimeStopped || !config.AutoLimitBreakEnabled ||
            leaderId == 0 || Plugin.PlayerState.ContentId != assignee ||
            !Plugin.Condition[ConditionFlag.InCombat] || now < nextLimitBreakCheckUtc)
            return;

        nextLimitBreakCheckUtc = now.AddMilliseconds(500);
        if (IsBlocked() || Plugin.PartyList.Length < 2 ||
            Plugin.PlayerState.ClassJob.Value.Role != 2 ||
            Plugin.ObjectTable.LocalPlayer is not { } local || local.CurrentHp == 0 ||
            Plugin.TargetManager.Target is not IBattleNpc { IsTargetable: true, CurrentHp: > 0 } target)
            return;

        if (!IsLeader && (!peers.TryGetValue(leaderId, out var leader) ||
            now - leader.ReceivedAtUtc > TimeSpan.FromSeconds(3) ||
            leader.TerritoryType != Plugin.ClientState.TerritoryType ||
            !Plugin.PartyList.Any(member => (ulong)member.ContentId == leaderId)))
            return;

        var gauge = LimitBreakController.Instance();
        if (gauge == null || gauge->IsPvP || gauge->BarCount is < 1 or > 3 ||
            gauge->BarUnits == 0 || gauge->CurrentUnits < gauge->BarCount * gauge->BarUnits)
            return;

        var level = gauge->BarCount;
        var manager = ActionManager.Instance();
        var actionId = gauge->GetActionId((Character*)local.Address, (byte)(level - 1));
        if (manager == null || actionId == 0 ||
            manager->GetActionStatus(ActionType.Action, actionId, target.GameObjectId) != 0)
            return;

        if (manager->UseAction(ActionType.GeneralAction, LimitBreakGeneralActionId, target.GameObjectId))
        {
            nextLimitBreakCheckUtc = now.AddSeconds(8);
            LastAction = $"LB{level}を使用";
        }
    }
}
