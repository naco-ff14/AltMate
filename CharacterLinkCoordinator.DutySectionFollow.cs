using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private DutySectionSignal localDutySectionSignal;
    private bool localDutySectionLoading;
    private long nextDutySectionStableSample;
    private readonly DutySectionFollow dutySectionFollow = new();
    private DutySectionHandoff? activeDutySection;
    private string dutySectionWaitReason = string.Empty;

    private string BoundaryPrefix => activeDutySection is null ? "エリア境界：" : "ID内の区画移動：";

    private void ObserveLocalDutySection(bool ready)
    {
        localDutySectionLoading = false;
        if (!Plugin.ClientState.IsLoggedIn || runtimeStopped || !plugin.Configuration.LinkEnabled ||
            !plugin.Configuration.SyncZoneBoundaryEnabled)
        {
            localDutySectionSignal.Reset();
            nextDutySectionStableSample = 0;
            return;
        }

        var tick = Environment.TickCount64;
        var territory = Plugin.ClientState.TerritoryType;
        if (Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
        {
            if (localDutySectionSignal.Generation != 0)
            {
                localDutySectionSignal.ObserveLoad(territory, tick);
                localDutySectionLoading = localDutySectionSignal.Loading;
                nextDutySectionStableSample = 0;
            }
            return;
        }
        localDutySectionLoading = localDutySectionSignal.Loading;
        if (!ready || tick < nextDutySectionStableSample)
            return;
        nextDutySectionStableSample = tick + 75;
        if (IsLeader && IsInStableDutyTerritory() && IsDungeon() && !Plugin.ClientState.IsPvP &&
            Plugin.ObjectTable.LocalPlayer is { CurrentHp: > 0 } local)
            localDutySectionSignal.ObserveStable(territory, local.Position, tick);
        else
            localDutySectionSignal.Reset();
        localDutySectionLoading = localDutySectionSignal.Loading;
    }

    private void ObserveLeaderDutySectionPacket(LinkedCharacterState state)
    {
        if (state.Kind is not ("state" or "faststate") || state.ContentId != plugin.Configuration.LinkLeaderContentId)
            return;
        if (state.DutySectionLoading)
            return; // Transitional packets may have provisional positions or duty flags.
        if (!plugin.Configuration.LinkEnabled || !plugin.Configuration.AutoFollowEnabled ||
            !plugin.Configuration.SyncZoneBoundaryEnabled || runtimeStopped || !state.LinkEnabled ||
            !state.InDuty || state.LeaderContentId != state.ContentId ||
            state.TerritoryType != Plugin.ClientState.TerritoryType ||
            !Plugin.Condition[ConditionFlag.BoundByDuty] ||
            !string.Equals(state.WorldName, Plugin.PlayerState.CurrentWorld.Value.Name.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            // The local database and old protocol are untouched. The caller may
            // be briefly loading; keep the source trail until a stable sample.
            if (!Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51))
                ResetDutySectionReceiver();
            return;
        }
        dutySectionFollow.Observe(state.TerritoryType, state.DutySectionGeneration,
            new Vector3(state.X, state.Y, state.Z), Environment.TickCount64, state.InCombat);
    }

    private bool UpdateDutySectionFollow(LinkedCharacterState leader, DateTime now)
    {
        var handoff = dutySectionFollow.Handoff;
        if (!leader.DutySectionLoading && handoff is null)
        {
            if (activeDutySection is not null)
                ResetDutySectionReceiver();
            return false;
        }
        if (!plugin.Configuration.AutoFollowEnabled || !plugin.Configuration.SyncZoneBoundaryEnabled ||
            !leader.LinkEnabled || (!leader.InDuty && !leader.DutySectionLoading) || leader.DutySectionGeneration == 0 ||
            leader.LeaderContentId != leader.ContentId || leader.TerritoryType != Plugin.ClientState.TerritoryType ||
            (!Plugin.Condition[ConditionFlag.BoundByDuty] &&
             !Plugin.Condition.Any(ConditionFlag.BetweenAreas, ConditionFlag.BetweenAreas51)) ||
            Plugin.ClientState.IsPvP ||
            !Plugin.PartyList.Any(member => (ulong)member.ContentId == leader.ContentId))
        {
            ResetDutySectionReceiver();
            return false;
        }

        ReleaseFollowMovement();
        StopCombatAutomation();
        if (!IsInStableDutyTerritory())
        {
            LastAction = "ID内の区画移動：このキャラのロード待ち";
            return true;
        }
        if (!IsDungeon())
        {
            ResetDutySectionReceiver();
            return false;
        }
        if (leader.DutySectionLoading)
        {
            LastAction = "ID内の区画移動：リーダーのロード待ち";
            return true;
        }
        if (handoff is null || Plugin.ObjectTable.LocalPlayer is not { } local)
            return false;
        if (!ReferenceEquals(activeDutySection, handoff))
        {
            ResetZoneBoundaryApproach();
            activeDutySection = handoff;
            dutySectionWaitReason = string.Empty;
            dutyFollowTrail.Reset();
            Plugin.Log.Information("[AltMate DutySection] confirmed same-duty section change (territory {Territory}, generation {Generation})",
                leader.TerritoryType, leader.DutySectionGeneration);
        }
        var leaderPosition = new Vector3(leader.X, leader.Y, leader.Z);
        if (handoff.HasArrived(local.Position, leaderPosition))
        {
            Plugin.Log.Information("[AltMate DutySection] follower arrival confirmed (territory {Territory}, generation {Generation})",
                leader.TerritoryType, leader.DutySectionGeneration);
            ResetDutySectionReceiver();
            LastAction = "ID内の区画移動：到着を確認、通常追従へ";
            return true;
        }
        if (!handoff.CanMove(Environment.TickCount64))
        {
            if (dutySectionWaitReason.Length == 0)
                StopBoundaryWithStatus("ID内の区画移動：通れる旧区画の経路を確認できず待機", "section route missing or timed out");
            LastAction = dutySectionWaitReason;
            return true;
        }
        if (IsBlocked() || local.CurrentHp == 0 || Plugin.Condition[ConditionFlag.InCombat] ||
            lifestreamBusyThisFrame || IsVnavMovementRunning())
        {
            LastAction = "ID内の区画移動：戦闘・操作の完了待ち";
            return true;
        }
        // If there is an existing linked native interaction, give it the first
        // chance to run. Do not fall through to ordinary destination following.
        if (pendingDutyObjectInteraction && UpdateFollowerInteraction(now))
            return true;
        DriveBoundaryRoute(handoff.Route, local.Position);
        LastAction = GeneralTravelStatus;
        return true;
    }

    private void ResetDutySectionReceiver()
    {
        dutySectionFollow.Reset();
        if (activeDutySection is not null)
        {
            activeDutySection = null;
            dutySectionWaitReason = string.Empty;
            ResetZoneBoundaryApproach();
        }
    }
}
