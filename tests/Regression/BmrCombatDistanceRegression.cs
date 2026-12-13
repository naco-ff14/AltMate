using AltMate;

internal static class BmrCombatDistanceRegression
{
    internal static void Run()
    {
        static void Require(bool ok, string intent)
        {
            if (!ok) throw new InvalidOperationException(intent);
        }

        var config = new Configuration();
        Require(!config.BmrRoleCombatDistanceEnabled, "new distance option defaults off");
        Require(BmrCombatDistance.ForJob(config, 21) == new BmrDistance(1, 2), "tank distance");
        Require(BmrCombatDistance.ForJob(config, 40) == new BmrDistance(5.5f, 6.5f), "healer distance");
        Require(BmrCombatDistance.ForJob(config, 41) == new BmrDistance(1.5f, 2.5f), "melee distance");
        Require(BmrCombatDistance.ForJob(config, 38) == new BmrDistance(9.5f, 10.5f) &&
            BmrCombatDistance.ForJob(config, 31) == new BmrDistance(9.5f, 10.5f), "physical and magical ranged");
        Require(BmrCombatDistance.ForJob(config, 43) is null, "unsupported job is untouched");
        config.BmrMeleeCombatDistance = 100;
        Require(BmrCombatDistance.ForJob(config, 41)?.Max == 3, "melee distance capped");
        config.BmrHealerCombatDistance = float.NaN;
        Require(BmrCombatDistance.ForJob(config, 40)?.Max == 6.5f, "invalid preference uses a safe default");

        var lease = new BmrDistanceLease();
        var initial = new BmrDistance(0, 2.6f);
        var live = initial;
        var commands = new List<(bool Min, float Value, bool Transient)>();
        bool Write(bool min, float value, bool transient)
        {
            commands.Add((min, value, transient));
            live = min ? live with { Min = value } : live with { Max = value };
            return true;
        }

        var ranged = new BmrDistance(8, 9);
        Require(lease.Acquire(ranged, () => live, Write) && live == ranged, "apply using transient writes");
        Require(commands[0] == (false, 9, true) && commands[1] == (true, 8, true),
            "change outer bound first for a larger band");
        Require(lease.Release(() => live, Write) && live == initial && lease.Applied is null, "restore both fields");
        Require(!commands[2].Transient && !commands[3].Transient, "release named fields only");
        Require(lease.Acquire(ranged, () => live, Write), "reacquire after release");
        live = live with { Max = 12 };
        Require(lease.Release(() => live, Write) && live == new BmrDistance(0, 12), "external edit preserved");
        live = initial;
        var writes = 0;
        bool FailSecond(bool min, float value, bool transient)
        {
            if (++writes == 2)
                return false;
            return Write(min, value, transient);
        }
        Require(!lease.Acquire(ranged, () => live, FailSecond) && live == initial && lease.Applied is null,
            "roll back partial write");
        Console.WriteLine("PASS: four boss-role ranges, normalized values, scoped BMR restore, and manual edits.");
    }
}
