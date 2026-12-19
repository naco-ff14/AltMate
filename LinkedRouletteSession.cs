using System;
using System.Collections.Generic;
using System.Linq;

namespace AltMate;

internal enum LinkedRoulettePhase { Idle, Waiting, Matching, Arriving, Running, Returning }

internal sealed class LinkedRouletteSession
{
    internal static bool FollowerConfigured(bool follow, bool combat, bool commence) =>
        follow && combat && commence;

    internal static bool QueueChanged(bool observed, bool active, bool matches, bool hasQueueId) =>
        active ? !matches && (observed || hasQueueId) : observed;

    internal const int MaxRuns = 20;
    internal LinkedRoulettePhase Phase { get; private set; }
    internal bool Active => Phase != LinkedRoulettePhase.Idle;
    internal int Count { get; private set; }
    internal int Completed { get; private set; }
    internal uint DungeonId { get; private set; }
    internal byte RouletteId { get; private set; }
    internal uint Territory { get; private set; }
    private ulong[] roster = [];

    // These five roulette rows have ContentMemberType 2 (Light Party).
    internal static bool IsSupported(byte roulette) => roulette is 1 or 2 or 3 or 5 or 8;

    internal static bool CanRunDuty(uint memberType, bool dungeon, bool trial) =>
        memberType == 2 && (dungeon || trial);

    internal static bool CanFollowTrialExit(uint sharedTerritory, uint currentTerritory, bool haveCompleteEvent) =>
        sharedTerritory != 0 && sharedTerritory == currentTerritory && haveCompleteEvent;

    internal static bool HasFourLinkedTrialMembers(IReadOnlyCollection<ulong> members, ulong localId,
        ulong leaderId, Func<ulong, bool> hasLinkedState) =>
        localId != 0 && leaderId != 0 && localId != leaderId &&
        members.Count == 4 && !members.Contains(0ul) && members.Distinct().Count() == 4 &&
        members.Contains(localId) && members.Contains(leaderId) &&
        members.All(id => id == localId || hasLinkedState(id));

    internal bool Begin(byte roulette, int count, ulong owner, IReadOnlyCollection<ulong> members, uint dungeonId = 0)
    {
        if (Active || (dungeonId == 0 ? !IsSupported(roulette) : roulette != 0) || count is < 1 or > MaxRuns ||
            owner == 0 || members.Count != 4 || members.Contains(0ul) ||
            !members.Contains(owner) || members.Distinct().Count() != 4)
            return false;

        DungeonId = dungeonId;
        RouletteId = roulette;
        Count = count;
        Completed = 0;
        Territory = 0;
        roster = members.OrderBy(id => id).ToArray();
        Phase = LinkedRoulettePhase.Waiting;
        return true;
    }

    internal bool SameParty(IReadOnlyCollection<ulong> members) =>
        Active && members.Count == 4 && members.OrderBy(id => id).SequenceEqual(roster);

    internal void Submitted() => Move(LinkedRoulettePhase.Waiting, LinkedRoulettePhase.Matching);
    internal void Entered() => Move(LinkedRoulettePhase.Matching, LinkedRoulettePhase.Arriving);

    internal bool StartDuty(uint territory)
    {
        if (Phase != LinkedRoulettePhase.Arriving || territory == 0)
            return false;
        Territory = territory;
        Phase = LinkedRoulettePhase.Running;
        return true;
    }

    internal bool Cleared(uint territory)
    {
        if (Phase != LinkedRoulettePhase.Running || Territory != territory)
            return false;
        Completed++;
        Phase = LinkedRoulettePhase.Returning;
        return true;
    }

    internal void Returned()
    {
        if (Phase != LinkedRoulettePhase.Returning)
            return;
        Territory = 0;
        Phase = Completed == Count ? LinkedRoulettePhase.Idle : LinkedRoulettePhase.Waiting;
    }

    internal void Stop() => Phase = LinkedRoulettePhase.Idle;

    private void Move(LinkedRoulettePhase from, LinkedRoulettePhase to)
    {
        if (Phase == from)
            Phase = to;
    }
}
