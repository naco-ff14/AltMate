using System;
using System.Numerics;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private readonly DutyFollowTrail dutyFollowTrail = new();
    private uint dutyFollowTrailTerritory;

    private void ObserveDutyFollowTrail(LinkedCharacterState leader)
    {
        var territory = Plugin.ClientState.TerritoryType;
        if (dutyFollowTrailTerritory != territory)
            dutyFollowTrail.Reset();
        dutyFollowTrailTerritory = territory;
        if (!plugin.Configuration.AutoFollowEnabled || !IsInStableDutyTerritory() ||
            !leader.InDuty || leader.TerritoryType != territory || leader.Mounted || leader.Flying ||
            leader.PlayerObjectId == 0)
        {
            dutyFollowTrail.Reset();
            return;
        }

        var inCombat = leader.InCombat || Plugin.Condition[ConditionFlag.InCombat];
        if (inCombat)
        {
            dutyFollowTrail.Reset();
            return;
        }
        foreach (var player in Plugin.ObjectTable.PlayerObjects)
        {
            if (player.GameObjectId != leader.PlayerObjectId) continue;
            dutyFollowTrail.Observe(player.Position, Environment.TickCount64);
            break;
        }
    }
    private CombatAutomationPlan ResolveCombatPlan() => CombatAutomationPlan.Resolve(
        plugin.Configuration.UseBossModReborn, IsPluginLoaded("BossModReborn"), plugin.Configuration.BossModRole,
        plugin.Configuration.UseRotationSolverReborn,
        IsPluginLoaded("RotationSolver") || IsPluginLoaded("RotationSolverReborn"),
        IsWrathRotationActive(), IsCastingJob(Plugin.PlayerState.ClassJob.RowId));

    private void CompleteFollowPath()
    {
        var task = pendingFollowPath;
        if (task is null || !task.IsCompleted) return;
        pendingFollowPath = null;
        try
        {
            var path = task.GetAwaiter().GetResult();
            if (!vnavRecoveryActive || path.Count == 0 || followPathCancellation?.IsCancellationRequested != false)
                return;
            if (!followPathIssued && IsVnavMovementRunning())
            {
                // Another caller acquired navigation while our path was being calculated.
                vnavRecoveryActive = false;
                return;
            }
            Plugin.PluginInterface.GetIpcSubscriber<System.Collections.Generic.List<Vector3>, bool, object>("vnavmesh.Path.MoveTo")
                .InvokeAction(path, followPathFlying);
            followPathIssued = true;
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "追従経路の計算を完了できませんでした。");
        }
    }

    private bool combatRecovery;
    private long combatRecoveryStartedAt;
    private const float CombatRangeStart = 27f;
    private const float CombatRangeStop = 23f;
    private bool closingCombatRange;

    private bool UpdateCombatRangeApproach(bool enabled)
    {
        if (!enabled || combatBmrActive || combatRecovery)
        {
            closingCombatRange = false;
            return false;
        }

        ReleaseFollowMovement();
        if (Plugin.ObjectTable.LocalPlayer is not { } local || !TryGetLeaderObject(out _, out var target))
            return true;

        var direction = target.Position - local.Position;
        var threshold = closingCombatRange ? CombatRangeStop : CombatRangeStart;
        if (direction.LengthSquared() <= threshold * threshold)
        {
            closingCombatRange = false;
            LastAction = "戦闘中・回復が届く距離で待機";
            return true;
        }

        closingCombatRange = true;
        if (IsBlocked() || Plugin.Condition.Any(ConditionFlag.Mounted, ConditionFlag.RidingPillion))
        {
            LastAction = "回復範囲へ接近できる状態を待機中";
            return true;
        }

        smoothFollow.Follow(direction);
        LastAction = "回復が届く距離までリーダーに接近中";
        return true;
    }

    private bool UpdateCombatFollowRecovery(DateTime now, bool keepCombatRange)
    {
        if (!combatBmrActive && !combatRecovery) return false;
        smoothFollow.Stop();
        if (!TryGetLeaderObject(out _, out var target) || Plugin.ObjectTable.LocalPlayer is not { } local)
        {
            if (combatRecovery)
                FinishCombatFollowRecovery(Environment.TickCount64);
            followState.Enter(FollowState.AwaitingLeader);
            return true;
        }
        var distance = Vector3.Distance(local.Position, target.Position);
        var tick = Environment.TickCount64;
        if (IsBlocked())
        {
            StopVnavRecovery();
            followState.ResetProgress();
            return true;
        }
        // Close-range positioning belongs to combat AI; only recover a separated follower.
        var stopDistance = keepCombatRange ? CombatRangeStop : 20f;
        var startDistance = keepCombatRange ? CombatRangeStart : 20f;
        if (combatRecovery && (distance <= stopDistance || tick - combatRecoveryStartedAt >= 15000))
        {
            FinishCombatFollowRecovery(tick);
            return true;
        }
        if (!combatRecovery && (distance <= startDistance || (!keepCombatRange && !EffectiveFollow.Recovery) ||
            !IsVnavmeshLoaded || tick < backendRetryAt))
        {
            followState.ResetProgress();
            return true;
        }
        if (!combatRecovery && (keepCombatRange || followState.NeedsRecovery(local.Position, distance, tick)))
        {
            if (!Plugin.CommandManager.ProcessCommand("/bmrai off")) return true;
            combatBmrActive = false;
            combatRecovery = true;
            combatRecoveryStartedAt = tick;
        }
        if (combatRecovery)
        {
            followState.Enter(FollowState.Recovery);
            // Replacing a running path can send the character back to an earlier waypoint.
            // Finish the current route or stop on reaching healing range before recalculating.
            if (pendingFollowPath is not null)
            {
                CompleteFollowPath();
                if (pendingFollowPath is null && !followPathIssued)
                {
                    FinishCombatFollowRecovery(tick);
                    LastAction = "接近経路が見つからないためBMRへ移動を戻しました";
                    return true;
                }
            }
            else if ((!followPathIssued || !IsVnavMovementRunning()) && tick - recoveryRequestAt >= 1000)
            {
                StopVnavRecovery();
                if (!RequestVnavRecovery(target.Position, stopDistance - 2f, now))
                {
                    FinishCombatFollowRecovery(tick);
                    LastAction = "接近経路を開始できないためBMRへ移動を戻しました";
                    return true;
                }
            }
            LastAction = keepCombatRange
                ? "vnavmeshで回復が届く距離まで接近中"
                : "BMRの移動停滞を検出・vnavmeshで戦闘位置へ復帰中";
        }
        return true;
    }

    private void FinishCombatFollowRecovery(long tick)
    {
        StopVnavRecovery();
        combatRecovery = false;
        followState.ResetProgress();
        backendRetryAt = tick + 3000;
        if (IsPluginLoaded("BossModReborn") && plugin.Configuration.UseBossModReborn)
            combatBmrActive = Plugin.CommandManager.ProcessCommand("/bmrai on");
    }

    private long lastWrathCheck;
    private bool wrathRotationActive;
    private bool IsWrathRotationActive()
    {
        if (!IsPluginLoaded("WrathCombo")) return false;
        var now = Environment.TickCount64;
        if (now - lastWrathCheck < 1000) return wrathRotationActive;
        lastWrathCheck = now;
        try
        {
            wrathRotationActive = Plugin.PluginInterface
                .GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState").InvokeFunc();
        }
        catch
        {
            // Unknown rotation ownership must not start a competing engine.
            wrathRotationActive = true;
        }
        return wrathRotationActive;
    }

    private FollowOptionsLookup followOptionsLookup;

    private EffectiveFollowOptions EffectiveFollow => followOptionsLookup.Resolve(plugin.Configuration,
        Plugin.PlayerState.ContentId, plugin.Configuration.LinkLeaderContentId);

    private (int Index, int Count) GetGroundFollowerOrder(LinkedCharacterState leader, DateTime now)
    {
        if (!plugin.Configuration.SpreadFollowers ||
            leader.InCombat || Plugin.Condition[ConditionFlag.InCombat])
            return (0, 1);

        var localId = Plugin.PlayerState.ContentId;
        var index = 0;
        var count = 1;
        foreach (var entry in peers)
        {
            var peer = entry.Value;
            if (peer.ContentId == leader.ContentId || peer.LeaderContentId != leader.ContentId ||
                !peer.LinkEnabled || !peer.AutoFollow || peer.InCombat || peer.RidingPillion || peer.Flying ||
                peer.InDuty != leader.InDuty || peer.TerritoryType != leader.TerritoryType ||
                !peer.WorldName.Equals(leader.WorldName, StringComparison.OrdinalIgnoreCase) ||
                now - peer.ReceivedAtUtc > TimeSpan.FromSeconds(3))
                continue;

            count++;
            if (peer.ContentId < localId)
                index++;
        }
        return (index, count);
    }

    private void ReleaseFollowMovement()
    {
        smoothFollow.Stop();
        StopBmrFollow();
        StopVnavRecovery();
        followController.Reset();
        followState.ResetProgress();
    }

    private bool TryStartBmrFollow(LinkedCharacterState leader, DateTime now)
    {
        if (plugin.Configuration.FollowNearby || !EffectiveFollow.PreferBossMod || !IsPluginLoaded("BossModReborn") ||
            combatAutomationActive || vnavRecoveryActive || IsVnavMovementRunning() ||
            Environment.TickCount64 < backendRetryAt)
        {
            StopBmrFollow();
            return false;
        }
        if (followBmrOwned) return true;
        if (IsWrathRotationActive() || rotationOwned) return false;
        var temporaryForbid = plugin.Configuration.BossModRole == BossModCombatRole.MovementOnly ? (bool?)true : null;
        if (!PrepareBmrActions(temporaryForbid))
        {
            backendRetryAt = Environment.TickCount64 + 3000;
            return false;
        }
        try
        {
            Plugin.CommandManager.ProcessCommand($"/bmrai follow {leader.CharacterName}");
            Plugin.CommandManager.ProcessCommand("/bmrai followoutofcombat on");
            followBmrOwned = Plugin.CommandManager.ProcessCommand("/bmrai on");
            if (!followBmrOwned)
            {
                RestoreBmrActions();
                backendRetryAt = Environment.TickCount64 + 3000;
            }
        }
        catch (Exception exception)
        {
            RestoreBmrActions();
            Plugin.Log.Verbose(exception, "BMR追従の開始に失敗しました。");
            backendRetryAt = Environment.TickCount64 + 3000;
        }
        return followBmrOwned;
    }

    private void StopBmrFollow()
    {
        if (!followBmrOwned) return;
        try
        {
            if (IsPluginLoaded("BossModReborn"))
                Plugin.CommandManager.ProcessCommand("/bmrai off");
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "BMR追従の停止に失敗しました。");
        }
        followBmrOwned = false;
        RestoreBmrActions();
    }
}
