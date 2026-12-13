using AltMate;

internal static class SharedSettingsScopeRegression
{
    internal static void Run()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AltMate-shared-settings-" + Guid.NewGuid());
        var gate = "Local\\AltMate.SharedSettingsRegression." + Guid.NewGuid();
        try
        {
            using var first = new SharedConfigurationStore(directory, gate);
            using var second = new SharedConfigurationStore(directory, gate);
            var a = new Configuration { LocalLinkKey = "test-key", SyncBmrControls = true, BmrRoleDodgeEnabled = true };
            var b = new Configuration { WebSyncEnabled = true, WindowCompactMode = true };
            first.LoadInto(a);
            second.LoadInto(b);
            Check(a.SyncBmrControls && a.BmrRoleDodgeEnabled && !b.SyncBmrControls && !b.BmrRoleDodgeEnabled,
                "client-local BMR settings are not copied");
            Check(b.LocalLinkKey == "test-key", "nonempty local link key copied between clients");
            Check(b.WebSyncEnabled && !a.WebSyncEnabled && b.WindowCompactMode && !a.WindowCompactMode,
                "web opt-in and compact mode remain local");

            var originalDistance = a.FollowStartDistance;
            a.FollowStartDistance += 0.0005f;
            a.WindowBackgroundOpacity = 0.8f;
            a.FollowMaxDistance = 12;
            Check(first.TrySaveMerged(a, true, out _), "author publishes shared changes");
            b.SageAutoKardiaOnTank = true;
            Check(second.TrySaveMerged(b, true, out var revision), "independent stale client publishes");
            Check(first.ReloadIfNewer(a, revision, out _), "first reloads latest revision");
            Check(a.SageAutoKardiaOnTank && a.FollowMaxDistance == 12 && a.WindowBackgroundOpacity == 0.8f,
                "stale writes preserve independent nullable and numeric settings");
            Check(a.FollowStartDistance == originalDistance, "sub-tolerance delta is ignored");
            Check(!a.WebSyncEnabled && !a.WindowCompactMode && a.SyncBmrControls && a.BmrRoleDodgeEnabled,
                "settings reload preserves local switches");

            a.SageAutoKardiaOnTank = false;
            a.FollowMaxDistance = null;
            Check(first.TrySaveMerged(a, false, out revision), "data-only save succeeds");
            Check(!a.SageAutoKardiaOnTank && a.FollowMaxDistance is null, "data-only save keeps pending local settings");
            Check(second.ReloadIfNewer(b, revision, out _), "other client reloads after data-only save");
            Check(b.SageAutoKardiaOnTank && b.FollowMaxDistance == 12, "data-only save did not publish shared switches");
        }
        finally
        {
            // This directory was created solely for this regression run and only contains the store files.
            if (Directory.Exists(directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory))
                    File.Delete(file);
                Directory.Delete(directory);
            }
        }
        Console.WriteLine("PASS: shared scalar setting scopes, local flags, stale writes, numeric tolerance and data-only saves.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
