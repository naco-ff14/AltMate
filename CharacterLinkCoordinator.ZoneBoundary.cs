using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;

namespace AltMate;

public sealed partial class CharacterLinkCoordinator
{
    private bool boundaryRejoinAttempted;
    private CancellationTokenSource? boundaryRejoinCancellation;
    private Task<List<Vector3>>? boundaryRejoinTask;
    private ZoneBoundaryRejoinPlan? boundaryRejoinPlan;
    private Vector3 boundaryRejoinStart;
    private Vector3 boundaryRejoinGoal;
    private long boundaryRejoinPlanningUntil;

    private bool TryStartBoundaryRejoin(Vector3 start, Vector3 goal)
    {
        boundaryRejoinAttempted = true;
        if (!IsVnavmeshLoaded || Plugin.Condition[Dalamud.Game.ClientState.Conditions.ConditionFlag.InFlight])
            return false;
        try
        {
            if (!Plugin.PluginInterface.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc())
                return false;

            boundaryRejoinCancellation = new CancellationTokenSource();
            boundaryRejoinStart = start;
            boundaryRejoinGoal = goal;
            boundaryRejoinPlanningUntil = Environment.TickCount64 + 5000;
            // Use the planner only. The boundary state owns local follow input;
            // never start or stop another plugin's vnavmesh movement.
            boundaryRejoinTask = Plugin.PluginInterface
                .GetIpcSubscriber<Vector3, Vector3, bool, CancellationToken, Task<List<Vector3>>>("vnavmesh.Nav.PathfindCancelable")
                .InvokeFunc(start, goal, false, boundaryRejoinCancellation.Token);
            if (boundaryRejoinTask is null)
            {
                ClearBoundaryRejoin();
                return false;
            }
            _ = boundaryRejoinTask.ContinueWith(task => { _ = task.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
            smoothFollow.Stop();
            zoneTransitionApproachActive = true;
            GeneralTravelStatus = BoundaryPrefix + "リーダーが通った経路への合流先を計算中";
            return true;
        }
        catch (Exception exception)
        {
            Plugin.Log.Verbose(exception, "エリア境界の合流経路を計算できませんでした。");
            ClearBoundaryRejoin();
            return false;
        }
    }

    private bool UpdateBoundaryRejoin(Vector3 position)
    {
        if (boundaryRejoinTask is { } task)
        {
            if (Environment.TickCount64 >= boundaryRejoinPlanningUntil)
            {
                StopBoundaryWithStatus(BoundaryPrefix + "合流経路の計算が時間切れになりました", "rejoin planning timed out");
                return true;
            }
            if (!task.IsCompleted)
            {
                smoothFollow.Stop();
                zoneTransitionApproachActive = true;
                return true;
            }
            boundaryRejoinTask = null;
            // Manual movement during planning can invalidate the path's start.
            if (Vector3.DistanceSquared(position, boundaryRejoinStart) > 2f * 2f ||
                !task.IsCompletedSuccessfully || task.Result is not { } path ||
                !ZoneBoundaryRejoinPlan.TryCreate(boundaryRejoinStart, boundaryRejoinGoal,
                    path, out boundaryRejoinPlan))
            {
                StopBoundaryWithStatus(BoundaryPrefix + "リーダーの経路まで通れる道を確認できませんでした", "no complete rejoin path");
                return true;
            }
            zoneBoundaryProgressAt = -1;
        }
        if (boundaryRejoinPlan is not { } plan)
            return false;
        if (plan.TryGetTarget(position, out var waypoint))
        {
            FollowBoundaryWaypoint(position, waypoint, BoundaryPrefix + "リーダーが通った経路へ合流中");
            return true;
        }
        ClearBoundaryRejoin();
        zoneBoundaryProgressAt = -1;
        return false;
    }

    private void ClearBoundaryRejoin()
    {
        var cancellation = boundaryRejoinCancellation;
        boundaryRejoinCancellation = null;
        boundaryRejoinTask = null;
        boundaryRejoinPlan = null;
        if (cancellation is null)
            return;
        try
        {
            cancellation.Cancel();
        }
        catch (AggregateException exception)
        {
            Plugin.Log.Verbose(exception, "エリア境界の経路計算を中止しました。");
        }
        finally
        {
            cancellation.Dispose();
        }
    }
}
