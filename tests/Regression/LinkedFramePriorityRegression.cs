using AltMate;

internal static class LinkedFramePriorityRegression
{
    internal static void Run()
    {
        var both = new Probe(transfer: true, exit: true, external: true);
        Check(LinkedFramePriority.Resolve(ref both) == LinkedFrameStage.SealedTransfer &&
            both.Calls.SequenceEqual(new[] { "transfer" }), "accepted sealed transfer beats exit, combat and other paths");

        var time = DateTime.UnixEpoch.AddDays(1);
        var hold = new SealedTransferHold();
        hold.Submitted(101, 1048, time);
        var next = new Probe(transfer: hold.OwnsFrame(101, 1048, time.AddMilliseconds(500)), exit: true, external: true);
        Check(LinkedFramePriority.Resolve(ref next) == LinkedFrameStage.SealedTransfer && next.Calls.Count == 1,
            "do not restart movement during the short wait after pressing Yes");
        Check(!hold.OwnsFrame(101, 1048, time.AddSeconds(2)), "never hold past the confirmation deadline");
        hold.Submitted(101, 1048, time);
        Check(!hold.OwnsFrame(102, 1048, time), "different leader releases transfer ownership");
        hold.Submitted(101, 1048, time);
        Check(!hold.OwnsFrame(101, 1049, time), "different area releases transfer ownership");

        var stageOne = new Probe(false, LinkedRouletteSession.CanFollowTrialExit(1048, 1048, false), false);
        Check(LinkedFramePriority.Resolve(ref stageOne) == LinkedFrameStage.Follow &&
            stageOne.Calls.SequenceEqual(new[] { "transfer", "exit", "section", "combat", "external" }),
            "between Ultima phases: no native clear means no linked exit");
        var cleared = new Probe(false, LinkedRouletteSession.CanFollowTrialExit(1048, 1048, true), true);
        Check(LinkedFramePriority.Resolve(ref cleared) == LinkedFrameStage.DutyExit &&
            cleared.Calls.SequenceEqual(new[] { "transfer", "exit" }), "real clear and linked departure outrank vnavmesh");
        var section = new Probe(false, false, true, section: true);
        Check(LinkedFramePriority.Resolve(ref section) == LinkedFrameStage.DutySection &&
            section.Calls.SequenceEqual(new[] { "transfer", "exit", "section" }),
            "the same-duty section handoff prevents ordinary combat and movement setup");
        var bothSectionAndExit = new Probe(false, true, true, section: true);
        Check(LinkedFramePriority.Resolve(ref bothSectionAndExit) == LinkedFrameStage.DutyExit &&
            bothSectionAndExit.Calls.SequenceEqual(new[] { "transfer", "exit" }),
            "confirmed native departure beats a section handoff");
        var navigates = new Probe(false, false, true);
        Check(LinkedFramePriority.Resolve(ref navigates) == LinkedFrameStage.ExternalNavigation &&
            navigates.Calls.SequenceEqual(new[] { "transfer", "exit", "section", "combat", "external" }),
            "no native action: observe BMR setup before yielding to external navigation");
        Console.WriteLine("PASS: linked frame ownership, sealed-confirmation hold, and Ultima intermission/clear priority.");
    }

    private static void Check(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }

    private readonly struct Probe(bool transfer, bool exit, bool external, bool section = false) : ILinkedFrameProbes
    {
        internal List<string> Calls { get; } = new();
        public bool TrySealedTransfer() { Calls.Add("transfer"); return transfer; }
        public bool TryDutyExit() { Calls.Add("exit"); return exit; }
        public bool TryDutySection() { Calls.Add("section"); return section; }
        public void PrepareCombatBackend() => Calls.Add("combat");
        public bool ExternalNavigationOwnsMovement() { Calls.Add("external"); return external; }
    }
}
