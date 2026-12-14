using AltMate;
using System.Numerics;

internal static class DutySectionFollowRegression
{
    internal static void Run()
    {
        const uint zot = 952;
        var arrival = new Vector3(230, 253, -420);
        var source = new Vector3(6, 0, 0);
        var signal = new DutySectionSignal();
        signal.ObserveStable(zot, Vector3.Zero, 100);
        signal.ObserveStable(zot, arrival, 550);
        Check(signal.Generation == 1, "an unexplained jump is not a confirmed native load");
        signal.Reset();
        signal.ObserveStable(zot, source, 600);
        signal.ObserveLoad(zot, 700);
        signal.ObserveLoad(0, 1000);
        signal.ObserveStable(zot, source, 1500);
        Check(signal.Loading && signal.Generation == 1, "keep old location if the condition clears before position updates");
        signal.ObserveStable(zot, arrival, 1800);
        Check(!signal.Loading && signal.Generation == 2, "native load plus large same-duty jump is a section change");
        signal.ObserveLoad(zot, 1900);
        signal.ObserveStable(zot, arrival, 2000);
        signal.ObserveStable(zot, arrival, 3500);
        Check(!signal.Loading && signal.Generation == 2, "loading without relocation does not start a handoff");
        signal.ObserveLoad(zot, 3600);
        signal.ObserveStable(974, arrival, 3900);
        Check(signal.Generation == 1, "a different duty gets a fresh baseline, not a section marker");

        DutySectionFollow Observed(uint marker)
        {
            var follower = new DutySectionFollow();
            for (var i = 0; i <= 3; i++)
                follower.Observe(zot, 1, new Vector3(i * 2, 0, 0), 100 + i * 200, false);
            follower.Observe(zot, marker, arrival, 2900, true);
            return follower;
        }

        var first = Observed(2);
        var rearTwo = Observed(2);
        var rearThree = Observed(2);
        Check(first.Handoff?.HasArrived(arrival + Vector3.UnitX, arrival) == true, "first follower already across never walks back");
        first.Complete();
        Check(first.Handoff is null, "arrival releases only that follower");
        foreach (var (follower, start) in new[] { (rearTwo, new Vector3(2, 0, 0)), (rearThree, new Vector3(-13, 0, 1)) })
        {
            var h = follower.Handoff!;
            Check(!h.HasArrived(start, arrival) && h.CanMove(2900), "rear follower retains a source-only route");
            var route = h.Route!;
            Vector3 target;
            if (!route.TryGetTarget(start, out target))
            {
                Check(route.TryGetRejoinPoint(start, out var rejoin) && rejoin == Vector3.Zero,
                    "lagging follower's optional path aims for an actual source breadcrumb");
                Check(route.TryGetTarget(rejoin, out target), "normal trace resumes after joining");
            }
            Check(target.X > start.X && route.End == new Vector3(12, 0, 0), "aim at the exit, never arrival coordinates");
            Check(!h.CanMove(47900), "do not keep pressing into a passage indefinitely");
            Check(h.HasArrived(arrival, arrival), "arrival can still be recognized after time-out or manual movement");
        }

        Check(Observed(1).Handoff is null && Observed(0).Handoff is null && Observed(3).Handoff is null,
            "no transition signal, old peer, and missed generations never invent a path");
        var incomplete = new DutySectionFollow();
        incomplete.Observe(zot, 1, source, 100, false);
        incomplete.Observe(zot, 2, arrival, 1500, false);
        Check(incomplete.Handoff is { Route: null }, "confirmed split with no reliable trail waits rather than guessing");
        incomplete.Reset();
        Check(incomplete.Handoff is null, "leader and context resets discard the pending split");
        Console.WriteLine("PASS: native same-duty loading and source-only section following for three independent followers.");
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }
}
