using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private const uint KardiaActionId = 24285;
    private const uint KardionStatusId = 2605;
    private DateTime nextSageKardiaCheckUtc;
    private DateTime sageKardiaAnimationUntilUtc;

    private unsafe void UpdateSageKardia(DateTime now)
    {
        var config = plugin.Configuration;
        var leaderId = config.LinkLeaderContentId;
        if (!SageKardiaPolicy.CanRun(config.SageAutoKardiaOnTank, config.LinkEnabled, runtimeStopped,
            Plugin.PlayerState.ClassJob.RowId, leaderId, Plugin.ClientState.IsPvP) ||
            now < nextSageKardiaCheckUtc || !Plugin.Condition[ConditionFlag.BoundByDuty])
            return;

        nextSageKardiaCheckUtc = now.AddSeconds(1);
        if (IsBlocked() || lifestreamBusyThisFrame || housingMovementActive || now < travelHandoffUntilUtc ||
            Plugin.Condition.Any(ConditionFlag.Mounted, ConditionFlag.RidingPillion) ||
            Plugin.PartyList.Length < 2 || Plugin.ObjectTable.LocalPlayer is not { CurrentHp: > 0 } local ||
            local.EntityId == 0)
            return;

        if (!IsLeader && (!peers.TryGetValue(leaderId, out var leader) ||
            now - leader.ReceivedAtUtc > TimeSpan.FromSeconds(3) ||
            leader.TerritoryType != Plugin.ClientState.TerritoryType ||
            !string.Equals(leader.WorldName, Plugin.PlayerState.CurrentWorld.Value.Name.ToString(),
                StringComparison.OrdinalIgnoreCase) ||
            leader.InDuty != Plugin.Condition[ConditionFlag.BoundByDuty]))
            return;

        var manager = ActionManager.Instance();
        if (manager == null || manager->ActionQueued || manager->AnimationLock > 0)
            return;

        var roster = new List<KardiaTank>(Plugin.PartyList.Length);
        foreach (var member in Plugin.PartyList)
        {
            var contentId = (ulong)member.ContentId;
            var job = member.ClassJob.RowId;
            var stance = SageKardiaPolicy.TankStanceStatus(job);
            if (stance == 0)
            {
                // Non-tanks still establish whether the linked leader shares this party.
                if (contentId == leaderId)
                    roster.Add(new(contentId, 0, job, false, false, false, false));
                continue;
            }

            var tank = member.GameObject as IPlayerCharacter;
            var inRange = tank is { IsTargetable: true, CurrentHp: > 0 } &&
                Vector3.DistanceSquared(local.Position, tank.Position) <= SageKardiaPolicy.Range * SageKardiaPolicy.Range;
            // Check the actual caster, not just the icon: other sages can also apply Kardion.
            var statuses = tank?.StatusList ?? member.Statuses;
            var hasOwnKardion = statuses.Any(s => s.StatusId == KardionStatusId && s.SourceId == local.EntityId);
            roster.Add(new(contentId, tank?.GameObjectId ?? 0, job,
                tank is null ? member.CurrentHP > 0 : tank.CurrentHp > 0,
                inRange, hasOwnKardion, statuses.Any(s => s.StatusId == stance)));
        }

        var target = SageKardiaPolicy.SelectTarget(leaderId, roster);
        if (target == 0 || manager->GetActionStatus(ActionType.Action, KardiaActionId, target) != 0 ||
            !manager->UseAction(ActionType.Action, KardiaActionId, target))
            return;

        nextSageKardiaCheckUtc = now.AddSeconds(6);
        sageKardiaAnimationUntilUtc = now.AddMilliseconds(750);
        LastAction = "タンクにカルディアを使用";
    }
}
