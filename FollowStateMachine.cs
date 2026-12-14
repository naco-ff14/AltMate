using System;
using System.Numerics;
using System.Collections.Generic;

namespace AltMate;

internal enum FollowState
{
    Idle, Following, CatchUp, Recovery, AwaitingLeader, Aethernet, Teleport,
    TerritoryTransition, DutyTransition, Suspended, Mounted, Flying,
}

// No game or IPC dependencies: elapsed time and observations drive every decision.
internal sealed class FollowStateMachine
{
    internal FollowState State { get; private set; }
    private long sampleAt = -1;
    private Vector3 samplePosition;
    private float sampleDistance;
    private long stalledAt = -1;
    private long divergingAt = -1;

    internal void Enter(FollowState state)
    {
        State = state;
        if (state is not (FollowState.Following or FollowState.CatchUp or FollowState.Recovery))
            ResetProgress();
    }

    internal bool NeedsRecovery(Vector3 position, float distance, long now)
    {
        if (!float.IsFinite(distance) || !float.IsFinite(position.LengthSquared()) || distance <= 2)
        {
            ResetProgress();
            return false;
        }
        if (sampleAt < 0 || now < sampleAt || now - sampleAt > 3000)
        {
            ResetProgress();
            Sample(position, distance, now);
            return false;
        }
        if (now - sampleAt < 500) return false;
        var elapsed = (now - sampleAt) / 1000f;
        var speed = Vector3.Distance(position, samplePosition) / elapsed;
        var growing = (distance - sampleDistance) / elapsed > 1f;
        stalledAt = speed < 0.3f ? (stalledAt < 0 ? sampleAt : stalledAt) : -1;
        divergingAt = growing ? (divergingAt < 0 ? sampleAt : divergingAt) : -1;
        Sample(position, distance, now);
        return (stalledAt >= 0 && now - stalledAt >= 2000) ||
               (distance >= 15 && divergingAt >= 0 && now - divergingAt >= 2500);
    }

    internal void ResetProgress()
    {
        sampleAt = stalledAt = divergingAt = -1;
    }

    private void Sample(Vector3 position, float distance, long now)
    {
        sampleAt = now;
        samplePosition = position;
        sampleDistance = distance;
    }

    internal static FollowState ClassifyTransition(bool aethernet, bool teleport,
        bool duty, bool territory, bool visible) =>
        aethernet ? FollowState.Aethernet : teleport ? FollowState.Teleport :
        duty ? FollowState.DutyTransition : territory ? FollowState.TerritoryTransition :
        !visible ? FollowState.AwaitingLeader : FollowState.Following;
}

// A jump and the destination ID can arrive in different network packets.
internal sealed class AethernetEvidence
{
    private long jumpUntil;
    private uint territory;
    private Vector3 previous;
    private long observedAt = -1;
    internal Vector3 Origin { get; private set; }
    internal uint OriginTerritory { get; private set; }
    internal void Observe(uint zone, Vector3 position, long now)
    {
        if (!float.IsFinite(position.LengthSquared())) { Reset(); return; }
        if (observedAt >= 0 && now >= observedAt && now - observedAt <= 3000 &&
            (zone != territory || Vector3.Distance(position, previous) >= 12))
        {
            Origin = previous;
            OriginTerritory = territory;
            jumpUntil = now + 12000;
        }
        previous = position;
        territory = zone;
        observedAt = now;
    }
    internal bool HasJump(long now) => jumpUntil > now;
    internal void Reset() { observedAt = -1; jumpUntil = 0; }
    internal void Consume() => jumpUntil = 0;
}

// Capture the leader's reported positions without requiring a rendered player object.
// Only the actual source trail survives into the exit job; destination positions do not.
internal sealed class ZoneBoundaryEvidence
{
    private const int MaxPoints = 128;
    private const long TrailAge = 24000;
    private readonly List<(Vector3 Position, long At)> points = new(MaxPoints);
    private uint area;
    private long sampleAt = -1;
    private long directionAt = -1;
    private Vector3 lastPosition;
    private Vector2 direction;
    private bool consistent;

    internal void Reset()
    {
        points.Clear();
        area = 0;
        sampleAt = directionAt = -1;
        consistent = false;
    }

    internal void Observe(uint territory, Vector3 position, long now)
    {
        if (territory == 0 || !float.IsFinite(position.LengthSquared()))
        {
            Reset();
            return;
        }
        if (sampleAt >= 0 && (territory != area || now < sampleAt || now - sampleAt > 1250 ||
            Vector3.DistanceSquared(lastPosition, position) > 8f * 8f))
            Reset();
        area = territory;
        while (points.Count > 0 && (now - points[0].At > TrailAge || points.Count >= MaxPoints))
            points.RemoveAt(0);

        if (points.Count == 0)
        {
            directionAt = -1;
            consistent = false;
            points.Add((position, now));
        }
        else
        {
            var delta = position - points[^1].Position;
            var horizontal = new Vector2(delta.X, delta.Z);
            if (horizontal.LengthSquared() >= 0.65f * 0.65f)
            {
                var heading = Vector2.Normalize(horizontal);
                consistent = directionAt >= 0 && now - directionAt <= 1250 &&
                    Vector2.Dot(direction, heading) >= 0.5f;
                direction = heading;
                directionAt = now;
                points.Add((position, now));
            }
        }
        lastPosition = position;
        sampleAt = now;
    }

    internal void ObserveSource(uint followerTerritory, uint sampleTerritory, Vector3 position, long now, bool nonWalking)
    {
        // Consume source samples before the peer's latest coordinates can be replaced
        // by an unrelated destination from the next packet in the same frame.
        if (sampleTerritory == 0 || sampleTerritory != followerTerritory)
            return;
        if (nonWalking)
            Reset();
        else
            Observe(sampleTerritory, position, now);
    }

    internal bool TryCreate(uint source, uint destination, long now, out ZoneBoundaryRoute? route)
    {
        route = null;
        if (source == 0 || destination == 0 || source == destination)
            return false;
        return TryCreateFromRecordedTrail(source, now, out route);
    }

    // An independently confirmed same-duty load can also use the old trail.
    internal bool TryCreateFromRecordedTrail(uint source, long now, out ZoneBoundaryRoute? route)
    {
        route = null;
        if (source == 0 || source != area || points.Count < 2 || now < sampleAt || now - sampleAt > 12000)
            return false;
        var waypoints = new List<Vector3>(points.Count + 2);
        foreach (var point in points)
            waypoints.Add(point.Position);
        if (Vector3.DistanceSquared(waypoints[^1], lastPosition) >= 0.25f * 0.25f)
            waypoints.Add(lastPosition);
        // Enter the boundary trigger just beyond the last observed spot, and only
        // along the confirmed last leg. After a stop/turn, retrace to the real spot
        // but do not extend it arbitrarily.
        var recordedCount = waypoints.Count;
        if (consistent && sampleAt - directionAt <= 1250)
            waypoints.Add(lastPosition + new Vector3(direction.X, 0, direction.Y) * 6f);
        route = new ZoneBoundaryRoute(waypoints.ToArray(), recordedCount);
        return true;
    }
}

internal sealed class ZoneBoundaryRoute(Vector3[] points, int recordedCount)
{
    private const float JoinDistance = 6f;
    private const float LeaveDistance = 7f;
    private int next = -1;
    internal Vector3 End => points[^1];
    internal int Count => points.Length;

    internal bool TryGetTarget(Vector3 follower, out Vector3 target)
    {
        target = default;
        if (!float.IsFinite(follower.LengthSquared()) || points.Length < 2) return false;

        if (next < 0 && IsAheadOnExitLeg(follower, out var onExtension))
        {
            // A follower can already be ahead of the last breadcrumb when the first
            // destination packet arrives. Never send it backward to that breadcrumb.
            if (!onExtension)
                return false;
            next = recordedCount;
        }

        if (next < 0)
        {
            var nearest = JoinDistance * JoinDistance;
            // Pick a nearby segment of the real route, not the endpoint across
            // an obstacle. Progress through the path only in order after joining.
            for (var i = 1; i < recordedCount; i++)
            {
                var distance = DistanceToSegmentSquared(follower, points[i - 1], points[i]);
                if (distance >= nearest) continue;
                next = i;
                nearest = distance;
            }
        }
        if (next < 0) return false;
        while (next < points.Length && Reached(follower, points[next - 1], points[next]))
            next++;
        if (next >= points.Length ||
            DistanceToSegmentSquared(follower, points[next - 1], points[next]) > LeaveDistance * LeaveDistance)
            return false;

        target = points[next];
        return true;
    }

    // A distant follower must first plan a walk to a point the leader actually
    // stood on. Never route to the synthetic extension or to a different floor.
    internal bool TryGetRejoinPoint(Vector3 follower, out Vector3 target)
    {
        target = default;
        if (next >= 0 || !float.IsFinite(follower.LengthSquared()) ||
            recordedCount < 2 || IsAheadOnExitLeg(follower, out _))
            return false;

        var best = 35f * 35f;
        var found = false;
        for (var i = 0; i < recordedCount - 1; i++)
        {
            var offset = points[i] - follower;
            if (MathF.Abs(offset.Y) > 1.5f)
                continue;
            var distance = offset.LengthSquared();
            if (distance >= best)
                continue;
            best = distance;
            target = points[i];
            found = true;
        }
        return found;
    }

    private bool IsAheadOnExitLeg(Vector3 follower, out bool onExtension)
    {
        onExtension = false;
        if (recordedCount < 2)
            return false;
        var last = points[recordedCount - 1];
        var hasExtension = points.Length > recordedCount;
        var leg = hasExtension ? points[recordedCount] - last : last - points[recordedCount - 2];
        var horizontal = new Vector2(leg.X, leg.Z);
        if (horizontal.LengthSquared() < 0.001f)
            return false;

        var heading = Vector2.Normalize(horizontal);
        var offset = follower - last;
        var flat = new Vector2(offset.X, offset.Z);
        var along = Vector2.Dot(flat, heading);
        if (along <= 0.12f || MathF.Abs(offset.Y) > 1.25f ||
            (flat - heading * along).LengthSquared() > 0.9f * 0.9f)
            return false;

        if (hasExtension && along <= horizontal.Length())
            onExtension = true;
        return hasExtension || along > 1.2f;
    }

    private static float DistanceToSegmentSquared(Vector3 position, Vector3 a, Vector3 b)
    {
        var segment = b - a;
        var length = segment.LengthSquared();
        var t = length > 0.001f ? Math.Clamp(Vector3.Dot(position - a, segment) / length, 0f, 1f) : 0f;
        return Vector3.DistanceSquared(position, a + t * segment);
    }

    private static bool Reached(Vector3 position, Vector3 a, Vector3 waypoint)
    {
        var offset = position - waypoint;
        if (offset.LengthSquared() <= 0.44f * 0.44f) return true;
        var segment = waypoint - a;
        if (segment.LengthSquared() < 0.001f || offset.LengthSquared() > 1.2f * 1.2f) return false;
        var heading = Vector3.Normalize(segment);
        var overshoot = Vector3.Dot(offset, heading);
        return overshoot >= 0 && (offset - heading * overshoot).LengthSquared() <= 0.6f * 0.6f;
    }
}

internal sealed class ZoneBoundaryRejoinPlan(Vector3[] points)
{
    private int next;

    // The planner can return an empty/partial path. Only consume a bounded
    // route that really ends at the selected source breadcrumb.
    internal static bool TryCreate(Vector3 start, Vector3 goal, IReadOnlyList<Vector3> waypoints,
        out ZoneBoundaryRejoinPlan? plan)
    {
        plan = null;
        if (waypoints.Count is < 1 or > 256 ||
            !float.IsFinite(start.LengthSquared()) || !float.IsFinite(goal.LengthSquared()) ||
            Vector3.DistanceSquared(waypoints[^1], goal) > 1.25f * 1.25f)
            return false;

        var length = 0f;
        var previous = start;
        var copy = new Vector3[waypoints.Count];
        for (var i = 0; i < waypoints.Count; i++)
        {
            var point = waypoints[i];
            if (!float.IsFinite(point.LengthSquared()))
                return false;
            length += Vector3.Distance(previous, point);
            if (length > 65f)
                return false;
            copy[i] = point;
            previous = point;
        }
        plan = new ZoneBoundaryRejoinPlan(copy);
        return true;
    }

    internal bool TryGetTarget(Vector3 current, out Vector3 target)
    {
        while (next < points.Length)
        {
            target = points[next];
            var offset = target - current;
            if (offset.X * offset.X + offset.Z * offset.Z > 0.5f * 0.5f ||
                MathF.Abs(offset.Y) > 1f)
                return true;
            next++;
        }
        target = default;
        return false;
    }
}
