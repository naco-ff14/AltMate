using System;
using System.Numerics;

namespace AltMate;

/// <summary>
/// Calculates a stable follow target behind the leader. Movement input itself is
/// supplied by <see cref="SmoothFollowController"/>.
/// </summary>
internal sealed class FollowController
{
    private const float DeadZoneRadius = 0.40f;
    private const float ResumeRadius = 0.65f;
    private const float CatchUpStartDistance = 3.0f;
    private const float FullSpeedDistance = 10.0f;
    private bool moving;
    private Vector3 previousLeader;
    private Vector3 velocity;
    private long previousTick = -1;

    internal FollowDecision Update(Vector3 followerPosition, Vector3 leaderPosition,
        float leaderRotation, float spacing, long now = -1, bool nearby = false, int formationSlot = -1,
        Vector3? formationAnchor = null)
    {
        now = now < 0 ? Environment.TickCount64 : now;
        if (previousTick >= 0 && now > previousTick && now - previousTick <= 500)
        {
            var seconds = (now - previousTick) / 1000f;
            var observed = (leaderPosition - previousLeader) / seconds;
            // Teleports must never become extrapolated movement targets.
            velocity = observed.LengthSquared() <= 400f
                ? Vector3.Lerp(velocity, observed, 1f - MathF.Exp(-seconds / 0.12f))
                : Vector3.Zero;
        }
        else velocity = Vector3.Zero;
        previousTick = now;
        previousLeader = leaderPosition;
        spacing = MathF.Max(0.5f, spacing);

        // Dalamud/FFXIV rotations use X=sin(rotation), Z=cos(rotation) as forward.
        var leaderForward = new Vector3(MathF.Sin(leaderRotation), 0f, MathF.Cos(leaderRotation));
        var target = leaderPosition - leaderForward * spacing + velocity * 0.12f;
        if (!nearby && formationSlot > 0)
        {
            const float separation = 1.4f;
            var column = formationSlot % 3;
            var lateral = column == 0 ? 0f : column == 1 ? -separation : separation;
            var leaderRight = new Vector3(leaderForward.Z, 0f, -leaderForward.X);
            target += leaderRight * lateral - leaderForward * (formationSlot / 3 * separation);
        }
        if (nearby)
        {
            var radial = followerPosition - leaderPosition;
            radial.Y = 0;
            var distance = radial.Length();
            target = distance <= spacing ? followerPosition
                : leaderPosition + radial / distance * spacing;

            if (formationSlot > 0 && formationAnchor is { } anchor)
            {
                var approach = anchor - leaderPosition;
                approach.Y = 0f;
                var anchorDistance = approach.Length();
                if (anchorDistance > 0.1f)
                {
                    // Arrange the group on the side it approached from, independently of leader rotation.
                    var outward = approach / anchorDistance;
                    var sideways = new Vector3(outward.Z, 0f, -outward.X);
                    var column = formationSlot % 3;
                    var row = formationSlot / 3;
                    var angle = column == 0 ? 0f : column == 1 ? -0.65f : 0.65f;
                    var radius = Math.Clamp(anchorDistance, Math.Min(spacing, 1.5f), spacing) + row * 1.4f;
                    target = leaderPosition + (outward * MathF.Cos(angle) + sideways * MathF.Sin(angle)) * radius;
                }
            }
        }
        target.Y = followerPosition.Y;

        var offset = target - followerPosition;
        offset.Y = 0f;
        var targetDistance = offset.Length();

        if (moving)
        {
            if (targetDistance <= DeadZoneRadius)
                moving = false;
        }
        else if (targetDistance >= ResumeRadius)
        {
            moving = true;
        }

        if (!moving || targetDistance < 0.001f)
            return new FollowDecision(false, target, Vector3.Zero, 0f, false, targetDistance);

        var catchUp = Math.Clamp(
            (targetDistance - CatchUpStartDistance) /
            (FullSpeedDistance - CatchUpStartDistance), 0f, 1f);
        var strength = 0.35f + catchUp * 0.65f;
        return new FollowDecision(true, target, offset, strength, catchUp > 0f, targetDistance);
    }

    internal void Reset()
    {
        moving = false;
        velocity = Vector3.Zero;
        previousTick = -1;
    }
}

internal readonly record struct FollowDecision(bool ShouldMove, Vector3 Target,
    Vector3 Direction, float Strength, bool IsCatchingUp, float DistanceToTarget);
