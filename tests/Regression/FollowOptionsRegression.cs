using AltMate;
using System.Text.Json;

internal static class FollowOptionsRegression
{
    internal static void Run()
    {
        var config = new Configuration
        {
            FollowStartDistance = 8, FollowMaxDistance = 11, PreferBossModFollow = true,
            MountRouletteFallbackEnabled = false,
        };
        const ulong follower = 354_440_030_321_600_000;
        const ulong leader = 354_440_030_321_700_001;
        var lookup = new FollowOptionsLookup();
        void Expect(ulong f, ulong l, EffectiveFollowOptions expected, string message)
        {
            Check(lookup.Resolve(config, f, l) == expected, message);
            var editor = FollowOverrides.Resolve(config, f, l);
            Check(editor.Distance == expected.Distance && editor.MaxDistance == expected.MaxDistance &&
                editor.PreferBossMod == expected.PreferBossMod && editor.Recovery == expected.Recovery &&
                editor.MountFallback == expected.MountFallback, "editor and runtime agree: " + message);
        }

        Expect(follower, leader, new(8, 11, true, true, false), "global values");
        config.CharacterFollowOverrides[follower] = new FollowOverrides { Distance = 7, Recovery = false, MountFallback = true };
        var pair = new FollowOverrides { Distance = 4, MaxDistance = 6, PreferBossMod = false };
        var key = FollowOverrides.PairKey(follower, leader);
        config.PairFollowOverrides[key] = pair;
        Expect(follower, leader, new(4, 6, false, false, true), "pair distance and partial inheritance");
        Expect(follower, leader + 1, new(7, 7, true, false, true), "leader changes key; legacy fixed distance stays fixed");
        Expect(follower + 1, leader, new(8, 11, true, true, false), "follower changes key");
        Expect(follower, leader, new(4, 6, false, false, true), "original pair can be selected again");
        pair.Distance = 9;
        Expect(follower, leader, new(9, 9, false, false, true), "live edit; reversed maximum is clamped");
        pair.MaxDistance = float.PositiveInfinity;
        Expect(follower, leader, new(9, 9, false, false, true), "nonfinite maximum becomes fixed");
        FollowOverrides.Resolve(config, follower, leader).Distance = 2;
        Expect(follower, leader, new(9, 9, false, false, true), "editable result does not mutate the saved profile");
        config.PairFollowOverrides = new() { [key] = new FollowOverrides { Distance = -5, MaxDistance = 40 } };
        Expect(follower, leader, new(1, 15, true, false, true), "replaced dictionary and clamping");
        config.PairFollowOverrides[key].Distance = float.NaN;
        Expect(follower, leader, new(5, 15, true, false, true), "nonfinite distance falls back to five");
        config.PairFollowOverrides[key].Distance = null;
        Expect(follower, leader, new(7, 7, true, false, true), "partial pair inherits the character distance pair");
        config.PairFollowOverrides.Remove(key);
        config.CharacterFollowOverrides.Remove(follower);
        Expect(follower, leader, new(8, 11, true, true, false), "removed profiles immediately fall back");

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new FollowOverrides { Distance = 4, PreferBossMod = true }));
        Check(doc.RootElement.EnumerateObject().Select(p => p.Name).Order().SequenceEqual(
            new[] { "Distance", "MaxDistance", "MountFallback", "PreferBossMod", "Recovery" }),
            "persisted property names unchanged");
        Check(key == "354440030321600000:354440030321700001", "persisted pair key format unchanged");

        config.PairFollowOverrides[key] = new FollowOverrides { Distance = 4 };
        // The old frame path used the editable resolver, including formatting and allocating the result.
        float checksum = 0;
        const int warmup = 2048;
        const int iterations = 100_000;
        for (var i = 0; i < warmup; i++)
        {
            checksum += FollowOverrides.Resolve(config, follower, leader).Distance!.Value;
            checksum += lookup.Resolve(config, follower, leader).Distance;
        }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
            checksum += FollowOverrides.Resolve(config, follower, leader).Distance!.Value;
        var editableBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < iterations; i++)
            checksum += lookup.Resolve(config, follower, leader).Distance;
        var runtimeBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Check(checksum == 4f * (iterations + warmup) * 2, "both hot paths resolved the same distance");
        Check(runtimeBytes == 0 && editableBytes > 0, "steady same-pair lookups allocate zero bytes");
        Console.WriteLine($"PASS: follow options (inheritance, live edits, key scope, old JSON); {iterations:N0} lookups allocate {editableBytes:N0} to {runtimeBytes:N0} bytes.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
