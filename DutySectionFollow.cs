using System;
using System.Numerics;

namespace AltMate;

/// <summary>A generation changes only after a native loading phase and a large same-duty relocation.</summary>
internal struct DutySectionSignal
{
    private uint territory;
    private Vector3 lastStable;
    private long lastStableAt;
    private bool loading;
    private long settleUntil;
    internal uint Generation { get; private set; }
    internal bool Loading => loading;

    internal void ObserveLoad(uint observedTerritory, long now)
    {
        // The client may briefly report territory zero during the load.
        if (Generation != 0 && (observedTerritory == 0 || observedTerritory == territory) &&
            now >= lastStableAt && now - lastStableAt <= 12000)
        {
            loading = true;
            settleUntil = 0;
        }
    }

    internal void ObserveStable(uint current, Vector3 position, long now)
    {
        if (current == 0 || !float.IsFinite(position.LengthSquared()))
        {
            Reset();
            return;
        }
        if (territory != current || Generation == 0)
        {
            Generation = 1;
            territory = current;
        }
        else if (loading && now >= lastStableAt && now - lastStableAt <= 12000)
        {
            if (DutySectionFollow.LooksLikeSectionJump(lastStable, position))
            {
                // Skip zero; older peers without this field remain unsupported.
                Generation = Generation == uint.MaxValue ? 1u : Generation + 1;
            }
            else
            {
                // The condition can clear before the player object updates.
                // Keep the pre-load origin across a short settling window.
                if (settleUntil == 0) settleUntil = now + 1500;
                if (now < settleUntil) return;
            }
        }
        loading = false;
        settleUntil = 0;
        lastStable = position;
        lastStableAt = now;
    }

    internal void Reset() => this = default;
}

internal sealed class DutySectionFollow
{
    private readonly ZoneBoundaryEvidence evidence = new();
    private uint territory;
    private uint generation;
    private Vector3 lastStable;
    private long lastStableAt;
    internal DutySectionHandoff? Handoff { get; private set; }

    internal void Observe(uint current, uint marker, Vector3 position, long now, bool inCombat)
    {
        if (current == 0 || marker == 0 || !float.IsFinite(position.LengthSquared()))
        {
            Reset();
            return;
        }
        if (territory != current)
        {
            Reset();
            territory = current;
        }
        if (generation != 0 && marker != generation)
        {
            // Never walk an assumption across missed hops, reused generations or stale history.
            var next = generation == uint.MaxValue ? 1u : generation + 1;
            if (marker == next && now >= lastStableAt && now - lastStableAt <= 12000 &&
                LooksLikeSectionJump(lastStable, position))
            {
                evidence.TryCreateFromRecordedTrail(territory, now, out var route);
                Handoff = new DutySectionHandoff(lastStable, position, route, now);
            }
            else
                Handoff = null;
            evidence.Reset();
        }
        generation = marker;
        lastStable = position;
        lastStableAt = now;
        if (inCombat)
            evidence.Reset();
        else
            evidence.Observe(current, position, now);
    }

    internal static bool LooksLikeSectionJump(Vector3 a, Vector3 b)
        => Vector3.DistanceSquared(a, b) >= 40f * 40f;

    internal void Complete() => Handoff = null;

    internal void Reset()
    {
        evidence.Reset();
        territory = generation = 0;
        lastStableAt = 0;
        Handoff = null;
    }
}

internal sealed class DutySectionHandoff(Vector3 source, Vector3 arrival, ZoneBoundaryRoute? route, long startedAt)
{
    internal ZoneBoundaryRoute? Route { get; private set; } = route;

    internal bool HasArrived(Vector3 local, Vector3 currentLeader)
    {
        // An early follower may already be across. Confirm it near the observed
        // arrival or near the current leader, well beyond the old source.
        if (!float.IsFinite(local.LengthSquared()) ||
            Vector3.DistanceSquared(local, source) <= 24f * 24f)
            return false;
        return Vector3.DistanceSquared(local, arrival) <= 24f * 24f ||
               (Vector3.DistanceSquared(local, currentLeader) <= 12f * 12f &&
                Vector3.DistanceSquared(currentLeader, source) >= 40f * 40f);
    }

    internal bool CanMove(long now) => Route is not null && now >= startedAt && now - startedAt < 45000;
    internal void Stop() => Route = null;
}
