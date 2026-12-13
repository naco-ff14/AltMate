using AltMate;
using System.Numerics;

internal static class ZoneFollowHandoffRegression
{
    internal static void Run()
    {
        static ZoneBoundaryEvidence Trail()
        {
            var route = new ZoneBoundaryEvidence();
            route.ObserveSource(101, 101, new(0, 2, 0), 100, false);
            route.ObserveSource(101, 101, new(2, 2, 0), 300, false);
            route.ObserveSource(101, 101, new(4, 2, 0), 500, false);
            return route;
        }

        var evidence = Trail();
        var newestSource = new Vector3(6, 2, 0);
        evidence.ObserveSource(101, 101, newestSource, 600, false);
        evidence.ObserveSource(101, 102, new(40, 600, 100), 601, false);
        Check(evidence.TryCreate(101, 102, 601, out var route) && route is not null,
            "old and new area in the same frame retain the final source breadcrumb");
        Check(route!.TryGetTarget(newestSource + new Vector3(3, 0, 0), out var target) &&
            target == newestSource + new Vector3(6, 0, 0),
            "a follower already heading through the boundary continues forward, not back to an old breadcrumb");
        Check(evidence.TryCreate(101, 102, 601, out var alreadyAcross) && alreadyAcross is not null &&
            !alreadyAcross.TryGetTarget(newestSource + new Vector3(7, 0, 0), out _),
            "do not walk backwards after the forward range");
        Check(evidence.TryCreate(101, 102, 601, out var differentFloor) && differentFloor is not null &&
            !differentFloor.TryGetTarget(newestSource + new Vector3(3, 8, 0), out _),
            "do not share a boundary leg across floors");

        evidence = Trail();
        evidence.ObserveSource(101, 101, new(6, 2, 0), 600, true);
        evidence.ObserveSource(101, 102, new(40, 600, 100), 601, false);
        Check(!evidence.TryCreate(101, 102, 601, out _), "known teleport or duty cannot start a walking handoff");

        evidence = Trail();
        evidence.ObserveSource(101, 101, newestSource, 600, false);
        evidence.ObserveSource(101, 102, new(40, 600, 100), 601, false);
        Check(evidence.TryCreate(101, 102, 601, out var first) && first is not null &&
            first.TryGetTarget(new Vector3(3, 2, 0), out _), "close follower joins the exit trail without a planner");
        foreach (var start in new[] { new Vector3(-9, 2, 3), new Vector3(-19, 2, -5) })
        {
            Check(evidence.TryCreate(101, 102, 601, out var far) && far is not null, "independent route for each follower");
            Check(!far!.TryGetTarget(start, out _), "staggered following can fall beyond the direct join band");
            Check(far.TryGetRejoinPoint(start, out var join) && join == new Vector3(0, 2, 0),
                "a far follower rejoins a real source breadcrumb, not the exit extension");
            var corner = new Vector3(start.X, 2, 0);
            Check(ZoneBoundaryRejoinPlan.TryCreate(start, join, [start, corner, join], out var approach) && approach is not null,
                "only a completed planner path can rejoin");
            Check(approach!.TryGetTarget(start, out var step) && step == corner &&
                approach.TryGetTarget(corner, out step) && step == join &&
                !approach.TryGetTarget(join, out _), "retain planned corners until arriving at the trail");
            Check(far.TryGetTarget(join, out step) && step.X > join.X, "then resume the same forward exit leg");
            for (var i = 0; i < 10 && step != far.End; i++)
                Check(far.TryGetTarget(step, out step), "advance waypoint by waypoint");
            Check(step == newestSource + new Vector3(6, 0, 0), "all followers head to the same exit");
        }
        Check(evidence.TryCreate(101, 102, 601, out var safetyRoute) && safetyRoute is not null,
            "fresh route for safety checks");
        Check(!safetyRoute!.TryGetRejoinPoint(new Vector3(-7, 7, 0), out _) &&
            !safetyRoute.TryGetRejoinPoint(new Vector3(-50, 2, 0), out _) &&
            !safetyRoute.TryGetRejoinPoint(new Vector3(14, 2, 0), out _),
            "do not route to a different floor, from unbounded range, or backward after the exit leg");
        var origin = new Vector3(-9, 2, 3);
        var originGoal = new Vector3(0, 2, 0);
        Check(!ZoneBoundaryRejoinPlan.TryCreate(origin, originGoal, [origin], out _) &&
            !ZoneBoundaryRejoinPlan.TryCreate(origin, originGoal, [new(0, 8, 0)], out _) &&
            !ZoneBoundaryRejoinPlan.TryCreate(origin, originGoal, [new(-80, 2, 0), originGoal], out _) &&
            !ZoneBoundaryRejoinPlan.TryCreate(origin, originGoal, [new(float.NaN, 2, 0), originGoal], out _),
            "reject partial paths, different floors, long detours, and invalid coordinates");

        var queued = new LocalConfigurationMirrorQueue();
        var now = DateTime.UnixEpoch.AddDays(1);
        queued.Queue(now);
        Check(!queued.CanFlush(now, false), "never write a copy synchronously while processing a linked packet");
        Check(queued.CanFlush(now.AddMilliseconds(250), false), "the mirror can save outside movement processing");
        queued.Retry(now.AddMilliseconds(250));
        queued.Queue(now.AddMilliseconds(350));
        Check(!queued.CanFlush(now.AddMilliseconds(1250), false), "lock retries are rate limited even after another update");
        Check(queued.CanFlush(now.AddMilliseconds(2250), false) && queued.CanFlush(now, true),
            "retry eventually occurs, and shutdown can flush the current snapshot");
        queued.Succeeded();
        Check(!queued.CanFlush(now.AddMinutes(1), true), "successful mirror write clears pending work");

        Console.WriteLine("PASS: source-only boundary samples, forward-only exit handoff and deferred local configuration mirror.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
