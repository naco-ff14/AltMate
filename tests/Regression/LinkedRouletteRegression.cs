using AltMate;

internal static class LinkedRouletteRegression
{
    internal static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        for (var flags = 0; flags < 8; flags++)
            Require(LinkedRouletteSession.FollowerConfigured((flags & 1) != 0, (flags & 2) != 0,
                (flags & 4) != 0) == (flags == 7), "all follower settings are required");
        Require(!LinkedRouletteSession.QueueChanged(false, true, false, false), "allow initial queue population");
        Require(LinkedRouletteSession.QueueChanged(true, true, false, false), "lost queue identity after readiness");
        Require(LinkedRouletteSession.QueueChanged(false, true, false, true), "wrong fixed dungeon");
        Require(LinkedRouletteSession.QueueChanged(true, false, false, false), "cancelled queue");
        Require(!LinkedRouletteSession.QueueChanged(true, true, true, true), "unchanged queue");

        var loop = new LinkedRouletteSession();
        ulong[] four = [11, 12, 13, 14];
        foreach (byte unsupported in new byte[] { 0, 4, 6, 7, 9, 15, 17 })
            Require(!loop.Begin(unsupported, 2, 11, four), "exclude 8-person, mixed, mentor and PvP roulettes");
        foreach (byte supported in new byte[] { 1, 2, 3, 5, 8 })
            Require(LinkedRouletteSession.IsSupported(supported), "support the five light-party categories");
        Require(!loop.Begin(5, 0, 11, four) && !loop.Begin(5, 21, 11, four), "bounded repeat count");
        Require(LinkedRouletteSession.CanRunDuty(2, true, false), "light-party dungeon");
        Require(LinkedRouletteSession.CanRunDuty(2, false, true), "light-party trial");
        Require(!LinkedRouletteSession.CanRunDuty(3, false, true), "no eight-player trials");
        Require(!LinkedRouletteSession.CanRunDuty(0, false, true), "unidentified trial is rejected");
        Require(!LinkedRouletteSession.CanRunDuty(2, false, false), "unidentified native instance is rejected");
        Require(!LinkedRouletteSession.CanFollowTrialExit(1048, 1048, false), "no trial exit after first boss alone");
        Require(!LinkedRouletteSession.CanFollowTrialExit(1048, 1043, true), "no exit from another duty");
        Require(!LinkedRouletteSession.CanFollowTrialExit(0, 1048, true), "unowned trial is not exited");
        Require(LinkedRouletteSession.CanFollowTrialExit(1048, 1048, true), "verified shared trial may follow after native clear");
        Require(LinkedRouletteSession.HasFourLinkedTrialMembers(four, 12, 11, id => id != 12),
            "manual-entry light trial with a verified linked party");
        Require(!LinkedRouletteSession.HasFourLinkedTrialMembers(four, 12, 11, id => id != 14),
            "no trial exit tracking with an unlinked or stale party member");
        Require(!LinkedRouletteSession.HasFourLinkedTrialMembers([11, 12, 13, 13], 12, 11, _ => true),
            "duplicate party members are rejected");
        Require(!LinkedRouletteSession.HasFourLinkedTrialMembers(four, 15, 11, _ => true),
            "local character must be in the party");
        Require(!LinkedRouletteSession.HasFourLinkedTrialMembers(four, 12, 15, _ => true),
            "selected leader must be in the party");
        Require(!loop.Begin(5, 2, 11, [11, 12, 13]), "three players cannot start");
        Require(!loop.Begin(5, 2, 11, [11, 12, 13, 13]), "duplicates cannot start");
        Require(!loop.Begin(5, 2, 99, four), "owner must be in the four-player party");
        Require(loop.Begin(5, 2, 11, four) && loop.SameParty([14, 13, 11, 12]), "start two expert clears");
        Require(!loop.SameParty([11, 12, 13, 15]), "replacement does not count");
        Require(!loop.Begin(1, 2, 11, four), "running session cannot be replaced");
        Require(!loop.StartDuty(100) && !loop.Cleared(100), "no unrelated duty ownership");
        loop.Submitted();
        loop.Entered();
        Require(loop.StartDuty(100), "enter a valid duty");
        // A boss death or a cinematic is not an input to the roulette state machine.
        loop.Returned();
        Require(loop.Active && loop.Completed == 0 && loop.Phase == LinkedRoulettePhase.Running,
            "do not advance during the break between bosses");
        Require(!loop.Cleared(101) && loop.Cleared(100), "only a matching duty clear counts");
        Require(!loop.Cleared(100) && loop.Completed == 1, "one count per admission");
        loop.Returned();
        Require(loop.Active && loop.Phase == LinkedRoulettePhase.Waiting, "requeue only after return");
        loop.Submitted();
        loop.Entered();
        Require(loop.StartDuty(100) && loop.Cleared(100), "same duty can be rolled for the next valid round");
        loop.Returned();
        Require(!loop.Active && loop.Completed == 2, "stop after selected clear count");
        Require(loop.Begin(1, 1, 11, four), "new leveling session");
        loop.Submitted();
        loop.Stop();
        loop.Entered();
        Require(!loop.StartDuty(101) && loop.Completed == 0, "stop does not queue or count a cancellation");
        Console.WriteLine("PASS: light-party roulette categories, fixed group, clear-only counts, repeated territory, and stop.");
    }
}
