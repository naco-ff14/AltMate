using AltMate;
using System.Diagnostics;
using System.Reflection;

{
    var line = new SaleLine(42, true, "test", 3);
    var confirmed = new SalePreview(1, [line]);
    if (!confirmed.Matches(new(1, [line])) || confirmed.Matches(new(2, [line])) ||
        confirmed.Matches(new(1, [line with { Hq = false }])) ||
        confirmed.Matches(new(1, [line with { Quantity = 4 }])) ||
        confirmed.Matches(new(1, [line with { Id = 43 }])) ||
        confirmed.Matches(new(1, [])) || confirmed.Matches(new(1, [line, line])))
        throw new Exception("Sale confirmation mismatch");
    Console.WriteLine("PASS: sell-only confirmation checks owner, HQ, quantity and item list.");
}
JsonCompatibilityRegression.Run();
FollowRegression.Run();
ZoneFollowHandoffRegression.Run();
DutySectionFollowRegression.Run();
FollowOptionsRegression.Run();
SharedSettingsScopeRegression.Run();
SharedConfigurationRecoveryRegression.Run();
CombatRegression.Run();
SageKardiaRegression.Run();
LinkedRouletteRegression.Run();
BmrCombatDistanceRegression.Run();
BmrPresetDistanceCopyRegression.Run();
SealedAreaTransferRegression.Run();
LinkedFramePriorityRegression.Run();
AltMatePerfRegression.Run();
foreach (var job in new uint[] { 2, 4, 20, 22, 29, 30, 34, 39, 41 })
    Require(BmrRoleDodgePolicy.ForJob(job) == "Small", "melee cushion");
foreach (var job in new uint[] { 6, 24, 28, 33, 40 })
    Require(BmrRoleDodgePolicy.ForJob(job) == "Medium", "healer cushion");
foreach (var job in new uint[] { 5, 7, 23, 25, 26, 27, 31, 35, 36, 38, 42 })
    Require(BmrRoleDodgePolicy.ForJob(job) == "Large", "ranged cushion");
foreach (var job in new uint[] { 0, 1, 3, 19, 21, 32, 37, 8, 43, 9999 })
    Require(BmrRoleDodgePolicy.ForJob(job) == null, "tank and unsupported job unchanged");
Require(!new Configuration().BmrRoleDodgeEnabled, "BMR role dodge defaults off");
MovementActionRegression.Run();
CompanyCreditRegression.Run();
var pullGate = new DeepDungeonPullGate();
Require(!pullGate.Update(false, true, 3, 1, 1, 0), "outside DD no delay");
Require(pullGate.Update(true, true, 3, 1, 1, 100), "combat starts timer");
Require(pullGate.Update(true, true, 3, 1, 1, 3099), "wait before three seconds");
Require(!pullGate.Update(true, true, 3, 1, 1, 3100), "release exactly at three seconds");
Require(!pullGate.Update(true, true, 15, 1, 1, 3200), "no relock in same encounter");
Require(!pullGate.Update(true, false, 3, 1, 1, 4000), "combat end resets");
Require(pullGate.Update(true, true, 5, 1, 1, 5000), "configured delay");
Require(!pullGate.Update(true, true, 5, 1, 1, 10000), "configured release");
Require(pullGate.Update(true, true, 3, 2, 1, 11000), "leader change resets");
Require(!pullGate.Update(true, true, 0, 2, 2, 12000), "zero disables delay");
Console.WriteLine("PASS: DD configurable combat delay, boundaries, reset and disabled behavior.");

var directory = Path.Combine(Path.GetTempPath(), "AltMate-regression-" + Guid.NewGuid());
var mutexName = "Local\\AltMate.Regression." + Guid.NewGuid();
var observation = new StableGilObservation();
Require(!observation.Observe(1, 42, 1_000_000), "first FC sample is tentative");
Require(observation.Observe(1, 42, 1_000_000), "repeated FC sample is stable");
Require(!observation.Observe(1, 42, 0), "zero transition is tentative");
Require(observation.Observe(1, 42, 0), "confirmed zero is valid");
observation.Reset();
Require(!observation.Observe(1, 42, 0), "unavailable sample resets confirmation");
Require(!observation.Observe(2, 42, 0), "character switch resets confirmation");
Require(!observation.Observe(2, 43, 0), "FC switch resets confirmation");
Require(!observation.Observe(2, 0, 0), "unknown FC is not confirmed");
var chestSession = new FreeCompanyChestSession();
var closeTime = DateTime.UtcNow;
Require(!chestSession.ObserveOpen(1, 42, 100, 1_000_000, false), "first chest read waits");
Require(chestSession.ObserveOpen(1, 42, 100, 1_000_000, false), "chest identity confirmed");
Require(chestSession.ObserveOpen(1, 42, 100, 0, true), "close immediately after withdrawal captures zero");
chestSession.Close(closeTime);
Require(chestSession.CanAcceptLateUpdate(1, 42, 100, closeTime.AddSeconds(1)), "late transfer accepted for same session");
Require(!chestSession.CanAcceptLateUpdate(2, 42, 100, closeTime.AddSeconds(1)), "late event rejected for other character");
Require(!chestSession.CanAcceptLateUpdate(1, 43, 100, closeTime.AddSeconds(1)), "late event rejected for other FC");
Require(!chestSession.CanAcceptLateUpdate(1, 42, 101, closeTime.AddSeconds(1)), "late event rejected after zoning");
Require(!chestSession.CanAcceptLateUpdate(1, 42, 100, closeTime.AddSeconds(3)), "late window expires");
chestSession.Reset();
Require(!chestSession.CanAcceptLateUpdate(1, 42, 100, closeTime.AddSeconds(1)), "logout clears late context");
Require(!chestSession.ObserveOpen(1, 42, 100, 0, true), "uninitialized zero at close is not confirmed");
chestSession.Close(closeTime);
Require(!chestSession.CanAcceptLateUpdate(1, 42, 100, closeTime.AddSeconds(1)), "unconfirmed chest cannot authorize late update");
Directory.CreateDirectory(directory);
try
{
    using var first = new SharedConfigurationStore(directory, mutexName);
    using var second = new SharedConfigurationStore(directory, mutexName);
    var a = new Configuration();
    var b = new Configuration();
    first.LoadInto(a);
    second.LoadInto(b);

    a.FollowStartDistance = 12;
    a.SyncJumpEnabled = true;
    a.SageAutoKardiaOnTank = true;
    a.BmrRoleCombatDistanceEnabled = true;
    a.BmrHealerCombatDistance = 8f;
    a.LinkedRouletteId = 5;
    a.BossModRole = BossModCombatRole.MovementAndActions;
    Require(first.TrySaveMerged(a, true, out var revision), "initial save");
    // This client still has the older baseline. Its independent edit must not
    // overwrite the first client's change during the eventual deferred merge.
    b.Language = "en";
    b.SyncSprintEnabled = true;
    b.LinkedRouletteRuns = 4;
    Require(second.TrySaveMerged(b, true, out revision), "stale-baseline save");
    Require(b.FollowStartDistance == 12 && b.Language == "en", "independent settings merge");
    Require(b.SyncJumpEnabled && b.SyncSprintEnabled, "independent movement sync settings merge");
    Require(b.SageAutoKardiaOnTank, "stale client preserves the Sage job setting");
    Require(b.BmrRoleCombatDistanceEnabled && b.BmrHealerCombatDistance == 8f,
        "stale client preserves the boss-distance profile");
    Require(b.LinkedRouletteId == 5 && b.LinkedRouletteRuns == 4,
        "parallel roulette category and count edits merge independently");

    Require(b.BossModRole == BossModCombatRole.MovementAndActions, "BMR role survives another client's save");
    Require(first.ReloadIfNewer(a, revision, out _), "revision notification reload");
    Require(a.Language == "en" && a.FollowStartDistance == 12, "reload contents");
    Require(a.LinkedRouletteId == 5 && a.LinkedRouletteRuns == 4 && a.SageAutoKardiaOnTank,
        "job and roulette settings survive a shared reload");
    b.SageAutoKardiaOnTank = false;
    Require(second.TrySaveMerged(b, true, out revision), "disable Sage setting");
    Require(first.ReloadIfNewer(a, revision, out _) && !a.SageAutoKardiaOnTank, "Sage setting can turn off across clients");

    a.CharacterFollowOverrides[1] = new FollowOverrides { Distance = 4 };
    Require(first.TrySaveMerged(a, true, out revision), "save character follow override");
    b.PairFollowOverrides["2:1"] = new FollowOverrides { PreferBossMod = true };
    Require(second.TrySaveMerged(b, true, out revision), "merge independent pair override");
    Require(b.CharacterFollowOverrides[1].Distance == 4 && b.PairFollowOverrides["2:1"].PreferBossMod == true,
        "stale client does not erase another character profile");
    Require(first.ReloadIfNewer(a, revision, out _), "reload follow overrides");
    a.CharacterFollowOverrides.Remove(1);
    Require(first.TrySaveMerged(a, true, out revision), "remove character override");
    Require(second.ReloadIfNewer(b, revision, out _), "reload removed override");
    Require(!b.CharacterFollowOverrides.ContainsKey(1) && b.PairFollowOverrides.ContainsKey("2:1"),
        "profile deletion preserves independent pair");

    a.CrafterLevelingCharacters[123] = new CrafterLevelingSettings();
    a.CrafterLevelingCharacters[123].GearCraftingSelections[987] = 4;
    a.CrafterLevelingCharacters[123].Progress.UpdatedAt = DateTime.Now;
    using var acquired = new ManualResetEventSlim();
    using var release = new ManualResetEventSlim();
    var holder = new Thread(() =>
    {
        using var gate = new Mutex(false, mutexName);
        gate.WaitOne();
        acquired.Set();
        release.Wait();
        gate.ReleaseMutex();
    });
    holder.Start();
    acquired.Wait();
    try
    {
        var watch = Stopwatch.StartNew();
        Require(!first.TrySaveMerged(a, false, out _), "busy save defers");
        Require(!first.ReloadIfNewer(a, long.MaxValue, out _), "busy reload defers");
        Require(watch.Elapsed < TimeSpan.FromMilliseconds(500), "no two-second lock wait");
    }
    finally { release.Set(); holder.Join(); }
    Require(first.TrySaveMerged(a, false, out revision), "retry succeeds");
    Require(second.ReloadIfNewer(b, revision, out _), "retry notification reload");
    Require(b.CrafterLevelingCharacters[123].GearCraftingSelections[987] == 4, "pending gear quantity preserved");

    // Prime the periodic fallback, then prevent opening the file. An unchanged
    // metadata poll must neither deserialize nor emit an I/O warning.
    first.Poll(a, out _);
    typeof(SharedConfigurationStore).GetField("lastPollUtc", BindingFlags.NonPublic | BindingFlags.Instance)!
        .SetValue(first, DateTime.MinValue);
    var warningCount = Plugin.Log.Warnings;
    using (var lockedFile = new FileStream(Path.Combine(directory, "shared-config.json"),
               FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Require(!first.Poll(a, out _), "unchanged poll");
        Require(Plugin.Log.Warnings == warningCount, "unchanged poll avoids file contents");
        Require(!first.ReloadIfNewer(a, revision, out _), "duplicate notification skips read");
        Require(Plugin.Log.Warnings == warningCount, "duplicate notification avoids file contents");
    }

    b.CrafterLevelingCharacters[123].GearCraftingSelections[987] = 15;
    b.CrafterLevelingCharacters[123].Progress.UpdatedAt = DateTime.Now.AddSeconds(1);
    Require(second.TrySaveMerged(b, false, out _), "external update");
    typeof(SharedConfigurationStore).GetField("lastPollUtc", BindingFlags.NonPublic | BindingFlags.Instance)!
        .SetValue(first, DateTime.MinValue);
    Require(first.Poll(a, out _), "metadata change triggers reload");
    Require(a.CrafterLevelingCharacters[123].GearCraftingSelections[987] == 15, "external quantity reflected");
    // A confirmed empty chest must replace an older nonzero balance, even if
    // another client later saves its stale copy of the FC record.
    const ulong fcId = 42;
    var checkedAt = DateTime.Now;
    a.FreeCompanyGil[fcId] = new FreeCompanyGilRecord
    {
        FreeCompanyId = fcId, Name = "flower", Gil = 1_000_000,
        GilConfirmed = true, UpdatedAt = checkedAt,
    };
    Require(first.TrySaveMerged(a, false, out revision), "save nonzero FC balance");
    Require(second.ReloadIfNewer(b, revision, out _), "load previous FC balance");
    a.FreeCompanyGil[fcId].Gil = 0;
    a.FreeCompanyGil[fcId].UpdatedAt = checkedAt.AddSeconds(1);
    Require(first.TrySaveMerged(a, false, out _), "save confirmed empty chest");
    Require(second.TrySaveMerged(b, false, out revision), "save stale FC balance");
    Require(b.FreeCompanyGil[fcId].Gil == 0 && b.FreeCompanyGil[fcId].GilConfirmed,
        "stale nonzero balance cannot resurrect");
    Require(first.ReloadIfNewer(a, revision, out _), "reload merged empty chest");
    Require(a.FreeCompanyGil[fcId].Gil == 0, "zero FC balance survives reload");
    Require(!a.WebSyncEnabled && !b.WebSyncEnabled, "web uploads default to OFF");
    a.WebSyncEnabled = true;
    Require(first.TrySaveMerged(a, true, out revision), "save with local web sync opt-in");
    Require(second.ReloadIfNewer(b, revision, out _), "reload after local web sync opt-in");
    Require(a.WebSyncEnabled && !b.WebSyncEnabled, "web upload consent must not enable another installation");
    var countedUtc = new DateTimeOffset(2026, 12, 9, 3, 0, 0, TimeSpan.Zero);
    Require(a.SubmarineCycleSupplySnapshots.Count == 0, "legacy shared settings have no inferred supply snapshots");
    a.SubmarineCycleSupplySnapshots[101] = new(100, 125, countedUtc);
    Require(first.TrySaveMerged(a, false, out _), "save first character supply counts without setting changes");
    b.SubmarineCycleSupplySnapshots[202] = new(0, 99, countedUtc);
    Require(second.TrySaveMerged(b, false, out revision), "stale client's independent character supply count");
    Require(b.SubmarineCycleSupplySnapshots[101].Fuel == 100 && b.SubmarineCycleSupplySnapshots[202].Fuel == 0,
        "supply rows merge by character, preserving a recorded zero");
    Require(first.ReloadIfNewer(a, revision, out _), "load both character observations");
    a.SubmarineCycleSupplySnapshots[101] = new(94, 124, countedUtc.AddMinutes(1));
    Require(first.TrySaveMerged(a, false, out _), "save newer character supply count");
    Require(second.TrySaveMerged(b, false, out revision) && b.SubmarineCycleSupplySnapshots[101].Fuel == 94,
        "stale local count cannot overwrite a newer post-dispatch snapshot");
    using (var reopened = new SharedConfigurationStore(directory, mutexName))
    {
        var restored = new Configuration();
        reopened.LoadInto(restored);
        Require(restored.SubmarineCycleSupplySnapshots[101] == new SubmarineSupplySnapshot(94, 124, countedUtc.AddMinutes(1)) &&
                restored.SubmarineCycleSupplySnapshots[202] == new SubmarineSupplySnapshot(0, 99, countedUtc),
            "recorded counts and UTC timestamp survive reopening");
        Require(!restored.SubmarineCycleSupplySnapshots.ContainsKey(303), "missing character remains unrecorded");
    }

    Console.WriteLine("PASS: settings merge, lock contention/retry, quantities, unchanged polling, external reload, confirmed zero FC balance and per-character submarine supply snapshots.");
}
finally
{
    // Only this test's explicitly created, unique temporary directory is removed.
    Directory.Delete(directory, recursive: true);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new Exception("FAILED: " + message);
}
