using System;
using System.Collections.Generic;
using System.Numerics;

namespace AltMate;

internal sealed class DutyFollowTrail
{
    private const float SampleDistance = 0.55f;
    private const float ArrivalDistance = 0.28f;
    private const int Capacity = 384;
    private readonly List<(Vector3 Position, float Distance)> points = new(Capacity);
    private int next = -1;
    private long lastSeen;

    internal void Observe(Vector3 position, long now)
    {
        if (points.Count > 0 && now - lastSeen > 1500)
            Reset();
        lastSeen = now;
        if (points.Count > 0)
        {
            var last = points[^1];
            var distance = Vector3.Distance(last.Position, position);
            if (distance < SampleDistance) return;
            if (distance <= 8f)
            {
                if (points.Count == Capacity)
                {
                    points.RemoveAt(0);
                    next = next > 0 ? next - 1 : -1;
                }
                points.Add((position, last.Distance + distance));
                return;
            }
            Reset();
        }
        points.Add((position, 0f));
    }

    internal bool TryGetTarget(Vector3 follower, float spacing, out Vector3 target, out float remaining)
    {
        target = follower;
        remaining = 0f;
        if (points.Count < 2) return false;

        if (next < 0)
        {
            var nearest = float.MaxValue;
            for (var i = 1; i < points.Count; i++)
            {
                var start = points[i - 1].Position;
                var delta = points[i].Position - start;
                var fraction = Math.Clamp(Vector3.Dot(follower - start, delta) / delta.LengthSquared(), 0f, 1f);
                var distance = Vector3.DistanceSquared(follower, start + delta * fraction);
                if (distance >= nearest) continue;
                nearest = distance;
                next = i;
            }
        }

        var limit = points[^1].Distance - spacing;
        while (next < points.Count - 1 && points[next].Distance <= limit &&
               Vector3.DistanceSquared(follower, points[next].Position) <= ArrivalDistance * ArrivalDistance)
            next++;

        var before = points[next - 1];
        var after = points[next];
        if (limit <= before.Distance)
        {
            if (limit <= 0f && Vector3.DistanceSquared(follower, points[^1].Position) > spacing * spacing)
                target = points[0].Position;
            return true;
        }
        var targetDistance = MathF.Min(limit, after.Distance);
        target = Vector3.Lerp(before.Position, after.Position,
            (targetDistance - before.Distance) / (after.Distance - before.Distance));
        remaining = MathF.Max(0f, limit - targetDistance) + Vector3.Distance(follower, target);
        return true;
    }

    internal void Reset()
    {
        points.Clear();
        next = -1;
    }
}
