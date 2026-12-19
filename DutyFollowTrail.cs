using System;
using System.Numerics;

namespace AltMate;

internal sealed class DutyFollowTrail
{
    private const float SampleDistance = 0.55f;
    private const float ArrivalDistance = 0.28f;
    private const float HoldDistanceTolerance = 1f;
    private const int Capacity = 384;
    private readonly (Vector3 Position, float Distance)[] samples = new (Vector3, float)[Capacity];
    private int head;
    private int count;
    private ref (Vector3 Position, float Distance) this[int index] => ref samples[(head + index) % Capacity];
    private int next = -1;
    private long lastSeen;

    internal void Observe(Vector3 position, long now, bool inCombat = false)
    {
        if (inCombat)
        {
            Reset();
            return;
        }
        if (count > 0 && now - lastSeen > 1500)
            Reset();
        lastSeen = now;
        if (count > 0)
        {
            var last = this[count - 1];
            var distance = Vector3.Distance(last.Position, position);
            if (distance < SampleDistance) return;
            if (distance <= 8f)
            {
                if (count == Capacity)
                {
                    head = (head + 1) % Capacity;
                    count--;
                    // A segment ends at index 1 or later. If its start was evicted,
                    // reacquire the nearest surviving segment on the next update.
                    next = next > 1 ? next - 1 : -1;
                }
                this[count++] = (position, last.Distance + distance);
                return;
            }
            Reset();
        }
        this[count++] = (position, 0f);
    }

    internal bool TryGetTarget(Vector3 follower, float spacing, out Vector3 target, out float remaining)
    {
        target = follower;
        remaining = 0f;
        if (count < 2) return false;

        if (next < 0)
        {
            var nearest = float.MaxValue;
            for (var i = 1; i < count; i++)
            {
                var start = this[i - 1].Position;
                var delta = this[i].Position - start;
                var fraction = Math.Clamp(Vector3.Dot(follower - start, delta) / delta.LengthSquared(), 0f, 1f);
                var distance = Vector3.DistanceSquared(follower, start + delta * fraction);
                if (distance >= nearest) continue;
                nearest = distance;
                next = i;
            }
        }

        var limit = this[count - 1].Distance - spacing;
        while (next < count - 1 && this[next].Distance <= limit &&
               ReachedWaypoint(follower, this[next - 1].Position, this[next].Position))
            next++;

        var before = this[next - 1];
        var after = this[next];
        var maximumHoldDistance = spacing + HoldDistanceTolerance;
        var canHold = Vector3.DistanceSquared(follower, this[count - 1].Position) <=
            maximumHoldDistance * maximumHoldDistance;
        if (limit <= before.Distance)
        {
            // A nearby segment can project ahead of the spacing cutoff even when the
            // follower is far to the side. Let normal catch-up handle that case.
            return canHold;
        }
        var targetDistance = MathF.Min(limit, after.Distance);
        var waypoint = Vector3.Lerp(before.Position, after.Position,
            (targetDistance - before.Distance) / (after.Distance - before.Distance));
        if (targetDistance == limit && ReachedWaypoint(follower, before.Position, waypoint))
            return canHold;
        target = waypoint;
        remaining = MathF.Max(0f, limit - targetDistance) + Vector3.Distance(follower, target);
        return true;
    }

    private static bool ReachedWaypoint(Vector3 follower, Vector3 start, Vector3 waypoint)
    {
        var offset = follower - waypoint;
        // Movement is horizontal. Accept small steps without skipping another floor.
        if (MathF.Abs(offset.Y) > 1.25f) return false;
        offset.Y = 0;
        if (offset.LengthSquared() <= ArrivalDistance * ArrivalDistance)
            return true;

        // Forward overshoot on the same segment should not produce a reverse input.
        var segment = waypoint - start;
        segment.Y = 0;
        if (segment.LengthSquared() < 0.0001f)
            return false;
        var direction = Vector3.Normalize(segment);
        var ahead = Vector3.Dot(offset, direction);
        return ahead > 0f && (offset - ahead * direction).LengthSquared() <= ArrivalDistance * ArrivalDistance;
    }

    internal void Reset()
    {
        head = count = 0;
        next = -1;
    }
}
