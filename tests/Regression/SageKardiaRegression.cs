using AltMate;

internal static class SageKardiaRegression
{
    internal static void Run()
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        var leaderTank = new KardiaTank(1, 101, 19, true, true, false, false);
        var otherTank = new KardiaTank(2, 102, 32, true, true, false, true);
        var leaderDps = new KardiaTank(1, 0, 41, false, false, false, false);
        Require(!new Configuration().SageAutoKardiaOnTank, "Sage automation defaults off");
        Require(SageKardiaPolicy.CanRun(true, true, false, 40, 1, false), "linked Sage setting on");
        Require(!SageKardiaPolicy.CanRun(false, true, false, 40, 1, false), "setting off");
        Require(!SageKardiaPolicy.CanRun(true, false, false, 40, 1, false), "link off");
        Require(!SageKardiaPolicy.CanRun(true, true, true, 40, 1, false), "link stopped");
        Require(!SageKardiaPolicy.CanRun(true, true, false, 40, 0, false), "no configured leader");
        Require(!SageKardiaPolicy.CanRun(true, true, false, 40, 1, true), "not in PvP");
        foreach (var job in new uint[] { 1, 19, 24, 28, 33, 39, 41 })
            Require(!SageKardiaPolicy.CanRun(true, true, false, job, 1, false), "Sage only");

        Require(SageKardiaPolicy.SelectTarget(1, [otherTank, leaderTank]) == 101, "tank leader first");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderDps, leaderTank with { ContentId = 3 }, otherTank]) == 102,
            "stance tank favored when leader is not a tank");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderDps, otherTank with { HasTankStance = false }]) == 102,
            "tank without stance is a valid fallback");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderTank with { Alive = false }, otherTank]) == 102, "skip KO");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderTank with { Reachable = false }]) == 0, "wait outside range");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderTank, otherTank with { HasOwnKardion = true, Reachable = false }]) == 0,
            "preserve own application even when tank is not targetable");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderTank, otherTank with { HasOwnKardion = true, Alive = false }]) == 101,
            "dead tank does not block reassignment");
        Require(SageKardiaPolicy.SelectTarget(1, [otherTank]) == 0, "unrelated party");
        Require(SageKardiaPolicy.SelectTarget(1, [leaderDps]) == 0, "no tank, skip");
        Console.WriteLine("PASS: opt-in Sage Kardia, linked party, tank priority, reachable/alive targets and existing own status.");
    }
}
