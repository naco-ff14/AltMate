using System.Numerics;
using AltMate;

internal static class FollowRegression
{
    internal static void Run()
    {
        static void Check(bool value, string description)
        {
            if (!value) throw new Exception("FAILED: " + description);
        }
        Check(!LotteryPayment.Confirmed(100, 100, 50), "failed payment is not an entry");
        Check(!LotteryPayment.Confirmed(10, 10, 50), "insufficient gil is not an entry");
        Check(LotteryPayment.Confirmed(100, 50, 50), "exact payment confirms entry");
        Check(!LotteryPayment.Confirmed(100, 99, 50), "unrelated amount is ignored");
        var near = new FollowController();
        var trail = new DutyFollowTrail();
        trail.Observe(Vector3.Zero, 0);
        trail.Observe(new Vector3(0, 0, 4), 500);
        trail.Observe(new Vector3(4, 0, 4), 1000);
        Check(trail.TryGetTarget(new Vector3(0, 0, 1), 2, out var corner, out _) &&
            corner == new Vector3(0, 0, 4), "duty trail reaches the corner before turning");
        Check(trail.TryGetTarget(corner, 2, out var afterCorner, out _) &&
            afterCorner == new Vector3(2, 0, 4), "duty trail preserves spacing along the route");
        trail.Observe(new Vector3(4, 0, 6), 1050, inCombat: true);
        trail.Observe(new Vector3(4, 0, 10), 1100);
        Check(!trail.TryGetTarget(corner, 2, out _, out _), "combat clears the previous trail and waypoint");
        trail.Observe(new Vector3(4, 0, 14), 1200);
        Check(trail.TryGetTarget(new Vector3(4, 0, 9), 2, out var resumed, out _) &&
            resumed == new Vector3(4, 0, 12), "post-combat follow only uses new samples");
        var justPastWaypoint = new Vector3(4, 0, 12.5f);
        Check(trail.TryGetTarget(justPastWaypoint, 2, out var hold, out _) && hold == justPastWaypoint,
            "passing the spacing waypoint never sends the follower backward");
        var slope = new DutyFollowTrail();
        slope.Observe(Vector3.Zero, 0);
        slope.Observe(new(0, .4f, 2), 100);
        slope.Observe(new(0, .4f, 5), 200);
        Check(slope.TryGetTarget(new(0, 0, 1.8f), 1, out var uphill, out _) && uphill.Z > 3,
            "a small vertical step does not stall horizontal movement");
        var passed = new Vector3(0, .4f, 4.8f);
        Check(slope.TryGetTarget(passed, 2, out var stopped, out _) && stopped == passed,
            "overshooting the spacing cutoff by more than one unit holds position");
        var stairs = new DutyFollowTrail();
        stairs.Observe(Vector3.Zero, 0);
        stairs.Observe(new(0, 3, 2), 100);
        stairs.Observe(new(4, 3, 2), 200);
        Check(stairs.TryGetTarget(new(0, 0, 2), 1, out var lower, out _) && lower.X == 0,
            "another floor cannot advance the corner");
        var fullTrail = new DutyFollowTrail();
        for (var i = 0; i < 384; i++)
            fullTrail.Observe(new Vector3(i, 0, 0), i);
        Check(fullTrail.TryGetTarget(Vector3.Zero, 1f, out _, out _), "lagging follower acquires oldest segment");
        fullTrail.Observe(new Vector3(384, 0, 0), 384);
        Check(fullTrail.TryGetTarget(Vector3.Zero, 1f, out var afterEviction, out _) &&
            afterEviction.X == 2f, "lagging follower reacquires first surviving segment after eviction");

        var farFromTrail = new DutyFollowTrail();
        farFromTrail.Observe(Vector3.Zero, 0);
        farFromTrail.Observe(new Vector3(0, 0, 5), 500);
        farFromTrail.Observe(new Vector3(0, 0, 8), 1000);
        Check(!farFromTrail.TryGetTarget(new Vector3(37.4f, 0, 7), 4, out _, out _),
            "projection beyond the spacing cutoff cannot stop a distant follower");
        for (var i = 385; i <= 1536; i++) fullTrail.Observe(new(i, 0, 0), i);
        Check(fullTrail.TryGetTarget(new(1534, 0, 0), 1, out var wrapped, out _) && wrapped.X == 1535,
            "trail remains ordered across multiple buffer wraps");
        trail.Observe(new Vector3(100, 0, 100), 1300);
        Check(!trail.TryGetTarget(corner, 2, out _, out _), "a teleport breaks the old trail");
        var catchingUp = new FollowController();
        var farBehind = new Vector3(0, 0, -12);
        var towardLeader = catchingUp.Update(farBehind, Vector3.Zero, 0, 5, 0);
        var leaderTurned = catchingUp.Update(farBehind, Vector3.Zero, MathF.PI, 5, 100);
        Check(towardLeader.Target == leaderTurned.Target && leaderTurned.Direction.Z > 0,
            "leader facing does not swing the catch-up target");
        Check(!near.Update(new Vector3(2, 0, 0), Vector3.Zero, 0, 5, 0, true).ShouldMove, "nearby holds position");
        Check(!near.Update(new Vector3(2, 0, 0), Vector3.Zero, 3, 5, 100, true).ShouldMove, "leader turning does not circle");
        var approach = near.Update(new Vector3(10, 0, 0), Vector3.Zero, 0, 5, 200, true);
        Check(approach.ShouldMove && approach.Target == new Vector3(5, 0, 0), "nearby approaches nearest boundary");
        Check(!new Configuration().DistanceOnlyFollowEnabled, "distance-only mode defaults off");
        var leash = new FollowController();
        FollowDecision Step(float x, float rotation, long time) => leash.Update(
            new Vector3(x, 0, 0), Vector3.Zero, rotation, 3f, time,
            lateralOffset: 0.4f, holdNearbyDistance: true, distanceOnly: true);
        Check(!Step(2, 0, 0).ShouldMove && !Step(2, MathF.PI, 50).ShouldMove,
            "distance-only does not back out or orbit after the leader turns");
        Check(!Step(3.4f, 0, 100).ShouldMove, "distance-only ignores small boundary jitter");
        var pull = Step(4, 0, 150);
        Check(pull.ShouldMove && pull.Target == Step(4, MathF.PI, 200).Target &&
            pull.Target == new Vector3(3, 0, 0), "distance-only approaches the boundary on the current side");
        Check(Step(3.2f, 0, 250).ShouldMove && !Step(3, 0, 300).ShouldMove &&
            !Step(3.2f, 0, 350).ShouldMove, "distance-only uses distinct start and stop thresholds");
        Check(Step(4, 0, 400).ShouldMove && !Step(3.2f, 0, 1000).ShouldMove,
            "distance-only does not resume stale movement after a pause");
        Check(Step(4, 0, 1050).ShouldMove, "distance-only restarts on a fresh departure");
        leash.Reset();
        Check(!Step(3.2f, 0, 1100).ShouldMove, "explicit reset discards distance-only chase state");
        Check(FollowController.CanUseDistanceOnly(true, false, false, false, Vector3.Zero, new Vector3(4, 0, 0), 3),
            "nearby outdoor on-foot follower can use distance-only");
        Check(!FollowController.CanUseDistanceOnly(false, false, false, false, Vector3.Zero, new Vector3(4, 0, 0), 3) &&
            !FollowController.CanUseDistanceOnly(true, true, false, false, Vector3.Zero, new Vector3(4, 0, 0), 3) &&
            !FollowController.CanUseDistanceOnly(true, false, true, false, Vector3.Zero, new Vector3(4, 0, 0), 3) &&
            !FollowController.CanUseDistanceOnly(true, false, false, true, Vector3.Zero, new Vector3(4, 0, 0), 3) &&
            !FollowController.CanUseDistanceOnly(true, false, false, false, Vector3.Zero, new Vector3(4, 1, 0), 3) &&
            !FollowController.CanUseDistanceOnly(true, false, false, false, Vector3.Zero, new Vector3(20, 0, 0), 3),
            "disabled mode, combat, duties, mounts, height differences and long range retain ordinary follow");
        var waypoint = new Vector3(0, 0, 4);
        Check(leash.Update(Vector3.Zero, Vector3.UnitX, 0, 3f, 1150, trailTarget: waypoint, distanceOnly: true).Target == waypoint,
            "an explicit trail waypoint has priority over distance-only");
        var samples = new[] { 2UL, 3UL, 4UL }.Select(id => FollowOverrides.SamplePosition(id, 1)).ToArray();
        Check(samples.Select(x => x.DistanceFraction).Distinct().Count() == 3, "followers sample different distances");
        Check(samples[0] == FollowOverrides.SamplePosition(2, 1), "follow spacing is stable for the same pair");
        Check(FollowController.ResolveGroupSpacing(2f, 2f, 2, 3, 0.5f) > 3.7f,
            "fixed distance still separates three followers");
        var firstSpacing = FollowController.ResolveGroupSpacing(2f, 5f, 0, 3, 0.99f);
        var secondSpacing = FollowController.ResolveGroupSpacing(2f, 5f, 1, 3, 0f);
        var thirdSpacing = FollowController.ResolveGroupSpacing(2f, 5f, 2, 3, 0.99f);
        Check(firstSpacing >= 2f && secondSpacing - firstSpacing >= 0.89f && thirdSpacing <= 5f,
            "wide range preserves spacing and respects both distance bounds");
        foreach (var sample in samples)
        {
            var spacing = 2f + 3f * sample.DistanceFraction;
            Check(spacing >= 2f && spacing <= 5f && MathF.Abs(sample.LateralOffset) <= 0.4f,
                "sample stays within the requested distance and compact width");
            var target = new FollowController().Update(Vector3.Zero, Vector3.Zero, 0, spacing, 0,
                lateralOffset: sample.LateralOffset).Target;
            Check(MathF.Abs(target.Length() - spacing) < 0.001f && target.Z < 0,
                "rear offset preserves follow distance");
        }
        var piledUp = new Vector3(0, 0, 2);
        var nearby = new FollowController().Update(piledUp, Vector3.Zero, MathF.PI, 3, 0,
            nearby: true, lateralOffset: 0.4f, holdNearbyDistance: true);
        Check(nearby.ShouldMove && nearby.Target == new Vector3(0, 0, 3),
            "nearby distance separates followers on their approach side without lateral movement");
        foreach (var dc in new[] { "Elemental", "Gaia", "Mana", "Meteor", "Dynamis", "Chaos", "Light", "Aether", "Primal", "Crystal" })
        {
            var types = Enumerable.Range(1, 30).Select(w => HousingPurchaseTypes.Resolve(dc, w)).ToArray();
            Check(types.Count(x => x == "FC") == 7 && types.Count(x => x == "Solo") == 5 && types.Count(x => x == "FC/Solo") == 18, "ward type totals");
            Check(types[5] == "FC" && types[6] == "FC/Solo" && types[19] == "FC/Solo" && types[20] == "Solo" && types[24] == "FC" && types[25] == "FC/Solo" && types[29] == "Solo", "ward boundaries");
        }
        Check(HousingPurchaseTypes.Resolve("Materia", 9) == "FC" && HousingPurchaseTypes.Resolve("Materia", 10) == "Solo" && HousingPurchaseTypes.Resolve("Materia", 25) is null, "Materia exception");
        Check(HousingPurchaseTypes.Resolve("Unknown", 1) is null && HousingPurchaseTypes.Resolve("Mana", 0) is null && HousingPurchaseTypes.Resolve("Mana", 31) is null, "unverified wards stay unknown");
        long StuckAt(int fps)
        {
            var machine = new FollowStateMachine();
            for (var frame = 0; frame < fps * 5; frame++)
            {
                var time = (long)Math.Round(frame * 1000.0 / fps);
                if (machine.NeedsRecovery(new Vector3(1, 0, 1), 30, time)) return time;
            }
            throw new Exception("Stuck recovery never triggered");
        }
        Check(Math.Abs(StuckAt(30) - StuckAt(60)) <= 34, "30/60fps stuck detection uses elapsed time");
        var state = new FollowStateMachine();
        for (var t = 0; t <= 6000; t += 100)
            Check(!state.NeedsRecovery(new Vector3(t / 200f, 0, 0), 50 - t / 200f, t), "progress does not trigger recovery");
        state.ResetProgress();
        var divergence = false;
        for (var t = 0; t <= 4000; t += 100)
            divergence |= state.NeedsRecovery(new Vector3(t / 1000f, 0, 0), 20 + t / 500f, t);
        Check(divergence, "moving but falling behind triggers recovery");
        state.Enter(FollowState.Suspended);
        Check(!state.NeedsRecovery(Vector3.One, 30, 5000), "suspension resets stall evidence");
        Check(!state.NeedsRecovery(Vector3.One, 30, 15000), "long interruption resets stall evidence");
        Check(FollowStateMachine.ClassifyTransition(true, true, true, true, false) == FollowState.Aethernet, "aethernet has priority");
        Check(FollowStateMachine.ClassifyTransition(false, true, true, true, false) == FollowState.Teleport, "teleport before territory");
        Check(FollowStateMachine.ClassifyTransition(false, false, true, true, false) == FollowState.DutyTransition, "duty entry before boundary");
        Check(FollowStateMachine.ClassifyTransition(false, false, false, false, false) == FollowState.AwaitingLeader, "missing leader waits");
        var evidence = new AethernetEvidence();
        evidence.Observe(100, Vector3.One, 0);
        evidence.Observe(100, new Vector3(100, 1, 1), 100);
        evidence.Observe(100, new Vector3(100, 1, 1), 1100);
        Check(evidence.HasJump(2100), "jump survives delayed destination and IPC rejection");
        Check(evidence.Origin == Vector3.One && evidence.OriginTerritory == 100, "source retained for approach");
        Check(!evidence.HasJump(13000), "jump evidence expires");
        evidence.Reset();
        evidence.Observe(100, Vector3.One, 0);
        evidence.Observe(100, new Vector3(100, 1, 1), 10000);
        Check(!evidence.HasJump(10000), "stale samples never infer a transfer");
        evidence.Observe(101, Vector3.One, 10100);
        Check(evidence.HasJump(10100), "territory transition retained");
        evidence.Consume();
        Check(!evidence.HasJump(10100), "accepted transfer consumed");

        Vector3 PredictAt(int fps)
        {
            var controller = new FollowController();
            FollowDecision decision = default;
            for (var frame = 0; frame <= fps; frame++)
            {
                var time = (long)Math.Round(frame * 1000.0 / fps);
                decision = controller.Update(Vector3.Zero, new Vector3(0, 0, 10 + time * .006f), 0, 5, time);
            }
            return decision.Target;
        }
        Check(Vector3.Distance(PredictAt(30), PredictAt(60)) < .01f, "30/60fps prediction is stable");
        var follow = new FollowController();
        follow.Update(Vector3.Zero, new Vector3(0, 0, 10), 0, 5, 0);
        var teleported = follow.Update(Vector3.Zero, new Vector3(0, 0, 100), 0, 5, 100);
        Check(teleported.Target.Z == 95, "teleports are not extrapolated");
        follow.Reset();
        Check(!follow.Update(Vector3.Zero, new Vector3(0, 0, 5), 0, 5, 200).ShouldMove, "arrival stops movement");
        var config = new Configuration { FollowStartDistance = 8 };
        config.CharacterFollowOverrides[2] = new FollowOverrides { Distance = 6, Recovery = false };
        config.PairFollowOverrides[FollowOverrides.PairKey(2, 1)] = new FollowOverrides { Distance = 3 };
        Check(FollowOverrides.Resolve(config, 2, 1).Distance == 3, "pair beats character distance");
        Check(FollowOverrides.Resolve(config, 2, 1).Recovery == false, "unset pair field inherits character");
        Check(FollowOverrides.Resolve(config, 2, 3).Distance == 6, "other leader uses character defaults");
        Check(FollowOverrides.Resolve(config, 4, 1).Distance == 8, "other character uses global defaults");
        Check(FollowOverrides.Resolve(config, 4, 1).MaxDistance == 8, "legacy distance remains fixed");
        config.FollowMaxDistance = 11;
        Check(FollowOverrides.Resolve(config, 4, 1).MaxDistance == 11, "global maximum is retained");
        Check(FollowOverrides.Resolve(config, 2, 1).MaxDistance == 3, "legacy pair distance stays fixed");
        var boundary = new ZoneBoundaryEvidence();
        var start = new Vector3(0, 2, 0);
        var turnA = new Vector3(0, 2, 2);
        var turnB = new Vector3(2, 2, 2);
        var exit = new Vector3(4, 2, 2);
        boundary.Observe(101, start, 100);
        boundary.Observe(101, turnA, 300);
        boundary.Observe(101, turnB, 500);
        boundary.Observe(101, exit, 700);
        Check(boundary.TryCreate(101, 102, 5500, out var boundaryRoute) && boundaryRoute is not null,
            "recent leader trail survives the loading gap");
        Check(boundaryRoute!.TryGetTarget(start, out var boundaryTarget) && boundaryTarget == turnA,
            "a follower behind retraces the first corner, not a shortcut straight toward the guessed exit");
        Check(boundaryRoute.TryGetTarget(turnA, out boundaryTarget) && boundaryTarget == turnB,
            "follow the second waypoint in order");
        Check(boundaryRoute.TryGetTarget(turnB, out boundaryTarget) && boundaryTarget == exit,
            "walk along the actual final approach");
        Check(boundaryRoute.TryGetTarget(exit, out boundaryTarget) && boundaryTarget == exit + new Vector3(6, 0, 0),
            "cross only along the confirmed last segment");
        Check(!boundaryRoute.TryGetTarget(exit + new Vector3(6, 0, 0), out _),
            "an already traversed trail never causes a turn back");
        Check(boundary.TryCreate(101, 102, 5600, out var newRoute) && newRoute is not null &&
            !newRoute.TryGetTarget(exit + new Vector3(0, 8, 0), out _),
            "do not join a guessed path from a different floor");
        Check(boundary.TryCreate(101, 102, 5600, out var guessedEnd) && guessedEnd is not null &&
            !guessedEnd.TryGetTarget(exit + new Vector3(7, 0, 0), out _),
            "a follower cannot bootstrap the route from the speculative extension");
        Check(!boundary.TryCreate(101, 101, 5600, out _), "no boundary job in the same area");
        Check(!boundary.TryCreate(999, 102, 5600, out _), "a track from another source area cannot be reused");
        Check(!boundary.TryCreate(101, 102, 13000, out _), "expired transition observations are not reused");
        boundary.Observe(101, exit, 1200);
        boundary.Observe(101, exit, 1800);
        boundary.Observe(101, exit, 2300);
        Check(boundary.TryCreate(101, 102, 2500, out var stoppedRoute) && stoppedRoute?.End == exit,
            "can still retrace the real route, but never extend a stale direction");
        boundary.Observe(101, exit + new Vector3(20, 0, 0), 2400);
        Check(!boundary.TryCreate(101, 102, 2500, out _), "a position jump cannot be used as a breadcrumb");
        boundary.Observe(102, start, 2600);
        Check(!boundary.TryCreate(102, 103, 2700, out _), "clear breadcrumbs on territory changes");
        boundary.Reset();
        for (var i = 0; i <= 32; ++i)
            boundary.Observe(105, new Vector3(i * 2, 2, 4), 100 * i);
        Check(boundary.TryCreate(105, 106, 5900, out var longRoute) && longRoute is not null &&
            longRoute.TryGetTarget(new Vector3(2, 2, 4), out var firstStep) && firstStep == new Vector3(4, 2, 4),
            "a follower more than 60 yalms behind can use a nearby confirmed breadcrumb after losing sight");
        Console.WriteLine("PASS: follow timing, progress/divergence, transition priority, delayed Aethernet, prediction and bounded zone crossing.");
    }
}
