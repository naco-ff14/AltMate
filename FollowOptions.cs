using System;

namespace AltMate;

// Persisted profile. Null fields inherit the next applicable scope.
[Serializable]
public sealed class FollowOverrides
{
    public float? Distance { get; set; }
    public float? MaxDistance { get; set; }
    public bool? PreferBossMod { get; set; }
    public bool? Recovery { get; set; }
    public bool? MountFallback { get; set; }

    public static string PairKey(ulong follower, ulong leader) => $"{follower}:{leader}";

    public static FollowOverrides Resolve(Configuration config, ulong follower, ulong leader) =>
        ResolveValues(config, follower, PairKey(follower, leader)).ToEditableProfile();

    internal static EffectiveFollowOptions ResolveValues(Configuration config, ulong follower, string pairKey)
    {
        config.CharacterFollowOverrides.TryGetValue(follower, out var character);
        config.PairFollowOverrides.TryGetValue(pairKey, out var pair);
        var distanceProfile = pair?.Distance is not null ? pair : character;
        var distance = distanceProfile?.Distance ?? config.FollowStartDistance;
        var maxDistance = distanceProfile?.Distance is not null
            ? distanceProfile.MaxDistance : config.FollowMaxDistance;
        distance = float.IsFinite(distance) ? Math.Clamp(distance, 1f, 15f) : 5f;
        return new EffectiveFollowOptions(
            distance,
            maxDistance is float max && float.IsFinite(max) ? Math.Clamp(max, distance, 15f) : distance,
            pair?.PreferBossMod ?? character?.PreferBossMod ?? config.PreferBossModFollow,
            pair?.Recovery ?? character?.Recovery ?? config.VnavmeshStuckRecoveryEnabled,
            pair?.MountFallback ?? character?.MountFallback ?? config.MountRouletteFallbackEnabled);
    }

    internal static (float DistanceFraction, float LateralOffset) SamplePosition(ulong follower, ulong leader)
    {
        // Keep the pseudo-random position stable for this pair across frames and clients.
        var bits = unchecked(follower * 0x9E3779B97F4A7C15UL ^ leader);
        bits = unchecked((bits ^ (bits >> 30)) * 0xBF58476D1CE4E5B9UL);
        bits = unchecked((bits ^ (bits >> 27)) * 0x94D049BB133111EBUL);
        bits ^= bits >> 31;
        return ((bits >> 40) / 16777216f, ((bits & 0xFFFFFF) / 16777216f - 0.5f) * 0.8f);
    }
}

internal readonly record struct EffectiveFollowOptions(
    float Distance, float MaxDistance, bool PreferBossMod, bool Recovery, bool MountFallback)
{
    internal FollowOverrides ToEditableProfile() => new()
    {
        Distance = Distance,
        MaxDistance = MaxDistance,
        PreferBossMod = PreferBossMod,
        Recovery = Recovery,
        MountFallback = MountFallback,
    };
}

internal struct FollowOptionsLookup
{
    private (ulong Follower, ulong Leader) pair;
    private string? pairKey;

    internal EffectiveFollowOptions Resolve(Configuration config, ulong follower, ulong leader)
    {
        // Cache only the stable dictionary key, never a profile or its values.
        // Local edits and shared dictionary replacements are visible on the next call.
        if (pairKey is null || pair != (follower, leader))
        {
            pair = (follower, leader);
            pairKey = FollowOverrides.PairKey(follower, leader);
        }
        return FollowOverrides.ResolveValues(config, follower, pairKey);
    }
}
