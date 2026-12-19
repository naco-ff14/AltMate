using AltMate;
using System.Text.Json;

internal static class SharedConfigurationRecoveryRegression
{
    internal static void Run()
    {
        WithStore((directory, gate) =>
        {
            using var store = new SharedConfigurationStore(directory, gate);
            var configuration = Sample(240);
            store.LoadInto(configuration);
            var plans = configuration.CraftPlans;
            plans.ReusableParts[10] = 2;
            plans.CompanyWorkers.Add(123);
            plans.WorkOrders = [new(123, "Worker", [new(77, 2, 6)], new() { [89] = 4 })];
            plans.DetailsUpdatedAtUtc = plans.UpdatedAtUtc = DateTime.UtcNow;
            Check(store.TrySaveMerged(configuration, false, out _), "save FC assignments");
            var path = Path.Combine(directory, "shared-config.json");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))!;
            var legacy = json["Configuration"]!["CraftPlans"]!.AsObject();
            foreach (var key in new[] { "ReusableParts", "CompanyWorkers", "WorkOrders", "DetailsUpdatedAtUtc" })
                legacy.Remove(key);
            File.WriteAllText(path, json.ToJsonString());
            using var restarted = new SharedConfigurationStore(directory, gate);
            var restored = new Configuration();
            restarted.LoadInto(restored);
            Check(restored.CraftPlans.ReusableParts[10] == 2 && restored.CraftPlans.CompanyWorkers.Contains(123)
                && restored.CraftPlans.WorkOrders![0].Jobs[0].Output == 6, "restore FC details after legacy rewrite");
        });

        WithStore((directory, gate) =>
        {
            var path = Path.Combine(directory, "shared-config.json");
            using var store = new SharedConfigurationStore(directory, gate);
            var config = Sample(240);
            Check(store.LoadInto(config) == 1, "initializes only when neither file exists");
            Check(Rev(path) == 1 && !File.Exists(path + ".bak"), "initial envelope and no fake backup");
            Check(store.TrySaveMerged(config, false, out var current) && current == 2, "first normal write");
            Check(Rev(path + ".bak") == 1, "normal save rotates previously valid primary");
            using var peer = new SharedConfigurationStore(directory, gate);
            var live = new Configuration();
            Check(peer.LoadInto(live) == current && live.SubmarineCycleSupplySnapshots[123].Fuel == 240,
                "peer knows the last primary");
            var oldBackup = File.ReadAllBytes(path + ".bak");
            const string damaged = "{\"Revision\":2,\"Configuration\":";
            File.WriteAllText(path, damaged);
            Check(!peer.Poll(live, out _) && live.SubmarineCycleSupplySnapshots[123].Fuel == 240,
                "poll never imports a bare backup");
            using var starter = new SharedConfigurationStore(directory, gate);
            var fresh = new Configuration();
            var recoveredRevision = starter.LoadInto(fresh);
            Check(recoveredRevision > current && Rev(path) == recoveredRevision, "restore promotes a new revision");
            Check(fresh.Characters[123].PlotAddress == "test plot" &&
                fresh.SubmarineCycleSupplySnapshots[123].Fuel == 240, "housing and stock records restored");
            Check(File.ReadAllBytes(path + ".bak").SequenceEqual(oldBackup), "valid backup preserved byte for byte");
            var quarantined = Directory.GetFiles(directory, "shared-config.json.corrupt.*");
            Check(quarantined.Length == 1 && File.ReadAllText(quarantined[0]) == damaged, "corrupt primary preserved separately");
            Check(peer.ReloadIfNewer(live, recoveredRevision, out _), "running peer accepts the promoted version");
            fresh.SageAutoKardiaOnTank = true;
            Check(starter.TrySaveMerged(fresh, true, out var next) && next > recoveredRevision,
                "legitimate saves continue after recovery");
            Check(peer.ReloadIfNewer(live, next, out _) && live.SageAutoKardiaOnTank, "existing peer sees a later edit");
            Check(Rev(path + ".bak") == recoveredRevision && File.ReadAllText(quarantined[0]) == damaged,
                "following normal save rotates only a good primary");
        });

        WithStore((directory, gate) =>
        {
            var path = Path.Combine(directory, "shared-config.json");
            WriteDocument(path + ".bak", 14, Sample(184));
            File.WriteAllText(path, "{}");
            var backup = File.ReadAllBytes(path + ".bak");
            using var store = new SharedConfigurationStore(directory, gate);
            var target = new Configuration { SageAutoKardiaOnTank = true };
            Check(store.TrySaveMerged(target, true, out var revision) && revision > 14,
                "save, not just startup, can recover a syntactically valid but incomplete primary");
            Check(target.SageAutoKardiaOnTank && target.SubmarineCycleSupplySnapshots[123].Fuel == 184,
                "explicit setting edit and archived records survive together");
            Check(File.ReadAllBytes(path + ".bak").SequenceEqual(backup), "save-side recovery preserves backup bytes");
        });

        WithStore((directory, gate) =>
        {
            var path = Path.Combine(directory, "shared-config.json");
            WriteDocument(path + ".bak", 10, Sample(130));
            var backup = File.ReadAllBytes(path + ".bak");
            using var store = new SharedConfigurationStore(directory, gate);
            var target = new Configuration();
            Check(store.LoadInto(target) > 10 && target.SubmarineCycleSupplySnapshots[123].Fuel == 130,
                "missing primary is not first run when a good backup exists");
            Check(File.ReadAllBytes(path + ".bak").SequenceEqual(backup) &&
                Directory.GetFiles(directory, "*.corrupt.*").Length == 0,
                "missing primary does not rotate or invent bad bytes");
        });

        WithStore((directory, gate) =>
        {
            var path = Path.Combine(directory, "shared-config.json");
            var backup = path + ".bak";
            File.WriteAllText(path, "{}");
            File.WriteAllText(backup, "{\"Revision\":3,\"Configuration\": null}");
            using var store = new SharedConfigurationStore(directory, gate);
            var local = Sample(95);
            Check(store.LoadInto(local) == 0 && local.SubmarineCycleSupplySnapshots[123].Fuel == 95,
                "two invalid envelopes retain the in-memory snapshot");
            Check(!store.TrySaveMerged(local, false, out var revision) && revision == 0 &&
                store.LastWriteBlockedByUnreadableSharedFile, "two invalid copies block save, not an empty success");
            Check(File.ReadAllText(path) == "{}" && File.ReadAllText(backup) == "{\"Revision\":3,\"Configuration\": null}",
                "invalid files are not replaced");
        });

        WithStore((directory, gate) =>
        {
            var path = Path.Combine(directory, "shared-config.json");
            // A deliberately high previous revision models an old restored backup or a clock rollback.
            const long oldHigh = 8_000_000_000_000;
            WriteDocument(path, oldHigh, Sample(299));
            WriteDocument(path + ".bak", 3, Sample(140));
            using var peer = new SharedConfigurationStore(directory, gate);
            var live = new Configuration();
            Check(peer.LoadInto(live) == oldHigh, "running peer starts with much larger revision");
            File.WriteAllText(path, "broken");
            using var restoring = new SharedConfigurationStore(directory, gate);
            var restored = new Configuration();
            var revision = restoring.LoadInto(restored);
            Check(revision < oldHigh, "fixture really supplies a numerically lower recovered revision");
            Check(!peer.ReloadIfNewer(live, revision, out _), "ordinary duplicate fast-path still skips a lower notice");
            Check(peer.Poll(live, out var observed) && observed == revision,
                "verified recovery generation resets the running peer's revision floor");
            restored.SageAutoKardiaOnTank = true;
            Check(restoring.TrySaveMerged(restored, true, out var next) && peer.ReloadIfNewer(live, next, out _) &&
                live.SageAutoKardiaOnTank, "running peer accepts subsequent changes in the recovered lineage");
        });

        if (OperatingSystem.IsWindows())
        {
            WithStore((directory, gate) =>
            {
                var path = Path.Combine(directory, "shared-config.json");
                WriteDocument(path, 7, Sample(205));
                WriteDocument(path + ".bak", 6, Sample(150));
                var backup = File.ReadAllBytes(path + ".bak");
                using var store = new SharedConfigurationStore(directory, gate);
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    var config = new Configuration();
                    Check(store.LoadInto(config) == 0, "locked primary is not treated as corrupt or absent");
                    Check(!store.TrySaveMerged(config, true, out _) && store.LastWriteBlockedByUnreadableSharedFile,
                        "lock does not authorize backup promotion");
                }
                Check(Rev(path) == 7 && File.ReadAllBytes(path + ".bak").SequenceEqual(backup) &&
                    Directory.GetFiles(directory, "*.corrupt.*").Length == 0, "sharing failure leaves files untouched");
            });
        }
        Console.WriteLine("PASS: shared configuration initialization, protected-backup recovery, failed-read preservation and live-peer revision continuity.");
    }

    private static Configuration Sample(int fuel)
    {
        var c = new Configuration();
        c.Characters[123] = new CharacterLotteryRecord
        {
            ContentId = 123, CharacterName = "fixture", PlotAddress = "test plot", LastCheckedAt = DateTime.Now,
        };
        c.SubmarineCycleSupplySnapshots[123] = new(fuel, 270, DateTimeOffset.UtcNow);
        return c;
    }

    private static long Rev(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.GetProperty("Revision").GetInt64();
    }

    private static void WriteDocument(string path, long revision, Configuration settings) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new { Revision = revision, Configuration = settings }));

    private static void WithStore(Action<string, string> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), "AltMate-recovery-regression-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { test(directory, "Local\\AltMate.RecoveryRegression." + Guid.NewGuid().ToString("N")); }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(directory))
                File.Delete(file);
            Directory.Delete(directory);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
