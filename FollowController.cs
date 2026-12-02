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
    private bool catchingUpToLeader;
    private Vector3 previousLeader;
    private Vector3 velocity;
    private long previousTick = -1;

    internal static float ResolveGroupSpacing(float minimum, float maximum, int index, int count, float sample)
    {
        if (count <= 1)
            return minimum + (maximum - minimum) * sample;

        const float minimumGap = 0.9f;
        var extra = MathF.Max(0f, maximum - minimum - (count - 1) * minimumGap);
        return minimum + index * minimumGap + extra * (index + sample) / count;
    }

    internal FollowDecision Update(Vector3 followerPosition, Vector3 leaderPosition,
        float leaderRotation, float spacing, long now = -1, bool nearby = false,
        float lateralOffset = 0f, bool holdNearbyDistance = false,
        Vector3? trailTarget = null, float trailRemaining = 0f)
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
        var leaderRight = new Vector3(leaderForward.Z, 0f, -leaderForward.X);
        var rearDistance = MathF.Sqrt(spacing * spacing - lateralOffset * lateralOffset);
        var target = leaderPosition - leaderForward * rearDistance + leaderRight * lateralOffset + velocity * 0.12f;
        var radial = followerPosition - leaderPosition;
        radial.Y = 0;
        var leaderDistance = radial.Length();
        catchingUpToLeader = !trailTarget.HasValue &&
            leaderDistance > spacing + (catchingUpToLeader ? 1f : CatchUpStartDistance);
        if (nearby || catchingUpToLeader)
        {
            target = !holdNearbyDistance && leaderDistance <= spacing
                ? followerPosition
                : leaderPosition + (leaderDistance < 0.001f ? -leaderForward : radial / leaderDistance) * spacing;
        }
        target = trailTarget ?? target;
        target.Y = followerPosition.Y;

        var offset = target - followerPosition;
        offset.Y = 0f;
        var targetDistance = offset.Length();

        if (moving)
        {
            if (targetDistance <= (trailTarget.HasValue ? 0.20f : DeadZoneRadius))
                moving = false;
        }
        else if (targetDistance >= (trailTarget.HasValue ? 0.25f : ResumeRadius))
        {
            moving = true;
        }

        if (!moving || targetDistance < 0.001f)
            return new FollowDecision(false, target, Vector3.Zero, 0f, false, targetDistance);

        var catchUp = Math.Clamp(
            (MathF.Max(targetDistance, trailRemaining) - CatchUpStartDistance) /
            (FullSpeedDistance - CatchUpStartDistance), 0f, 1f);
        var strength = 0.35f + catchUp * 0.65f;
        return new FollowDecision(true, target, offset, strength, catchUp > 0f, targetDistance);
    }

    internal void Reset()
    {
        moving = false;
        catchingUpToLeader = false;
        velocity = Vector3.Zero;
        previousTick = -1;
    }
}

internal readonly record struct FollowDecision(bool ShouldMove, Vector3 Target,
    Vector3 Direction, float Strength, bool IsCatchingUp, float DistanceToTarget);
