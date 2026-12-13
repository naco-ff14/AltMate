using AltMate;

internal static class LinkedRouletteRegression
{
    internal static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        var loop = new LinkedRouletteSession();
        ulong[] four = [11, 12, 13, 14];
        foreach (byte unsupported in new byte[] { 0, 4, 6, 7, 9, 15, 17 })
            Require(!loop.Begin(unsupported, 2, 11, four), "exclude 8-person, mixed, mentor and PvP roulettes");
        foreach (byte supported in new byte[] { 1, 2, 3, 5, 8 })
            Require(LinkedRouletteSession.IsSupported(supported), "support the five light-party categories");
        Require(!loop.Begin(5, 0, 11, four) && !loop.Begin(5, 21, 11, four), "bounded repeat count");
        Require(!loop.Begin(5, 2, 11, [11, 12, 13]), "three players cannot start");
        Require(!loop.Begin(5, 2, 11, [11, 12, 13, 13]), "duplicates cannot start");
        Require(!loop.Begin(5, 2, 99, four), "owner must be in the four-player party");
        Require(loop.Begin(5, 2, 11, four) && loop.SameParty([14, 13, 11, 12]), "start two expert clears");
        Require(!loop.SameParty([11, 12, 13, 15]), "replacement does not count");
        Require(!loop.Begin(1, 2, 11, four), "running session cannot be replaced");
        Require(!loop.StartDuty(100) && !loop.Cleared(100), "no unrelated duty ownership");
        loop.Submitted();
        loop.Entered();
        Require(loop.StartDuty(100) && !loop.Cleared(101) && loop.Cleared(100), "only a matching duty clear counts");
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
