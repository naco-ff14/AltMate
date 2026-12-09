using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace AltMate;

internal static class SubmarineHouseApproach
{
    internal const float InteractionRange = 4f;
    internal const float RouteTolerance = 0.4f;
    private const float StandRange = 3.5f;
    private const float StagingRange = 12f;
    private const float MinStep = 0.75f;

    internal static IReadOnlyList<Vector3> GetGoals(Vector3 player, Vector3 door,
        Func<Vector3, float, float, Vector3?> nearestPoint)
    {
        var stand = new List<Vector3>(8);
        var stage = new List<Vector3>(4);
        var direction = new Vector2(player.X - door.X, player.Z - door.Z);
        var angle = direction.LengthSquared() > 0.01f ? MathF.Atan2(direction.Y, direction.X) : 0;
        void Add(Vector3? candidate)
        {
            if (candidate is not { } point || !float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
                !float.IsFinite(point.Z) || Vector3.DistanceSquared(player, point) < MinStep * MinStep ||
                Vector3.DistanceSquared(door, point) > StagingRange * StagingRange)
                return;

            var options = Vector3.DistanceSquared(door, point) <= StandRange * StandRange ? stand : stage;
            if (!options.Any(p => Vector3.DistanceSquared(p, point) < 0.5f * 0.5f))
                options.Add(point);
        }

        // Sample the approach side first. The door object itself can be outside the navigation mesh.
        foreach (var offset in new[] { 0, -1, 1, -2, 2, -3, 3, 4 })
        {
            var heading = angle + offset * MathF.PI / 4f;
            var probe = door + new Vector3(MathF.Cos(heading) * 3f, 0f, MathF.Sin(heading) * 3f);
            Add(nearestPoint(probe, 1.5f, 3.5f));
        }

        Add(nearestPoint(door, 10f, 3.5f));
        return [.. stand, .. stage.OrderBy(p => Vector3.DistanceSquared(p, door))];
    }

    internal static bool AcceptRoute(IReadOnlyList<Vector3> path, Vector3 goal, Vector3 door) =>
        path.Count > 0 && (Vector3.DistanceSquared(path[^1], goal) <= 0.65f * 0.65f ||
            Vector3.DistanceSquared(path[^1], door) <= StandRange * StandRange);
}
