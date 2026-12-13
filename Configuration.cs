using Dalamud.Configuration;
using System;
using System.Collections.Generic;

namespace AltMate;

[Serializable]
public readonly record struct SubmarineSupplySnapshot(int Fuel, int Repair, DateTimeOffset ObservedAtUtc);

[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public List<ulong> SubmarineCycleCharacters { get; set; } = new();
    public HashSet<uint> SubmarineCycleSellItems { get; set; } = new();
    public List<string> SubmarineCycleLastReport { get; set; } = new();
    public Dictionary<ulong, SubmarineSupplySnapshot> SubmarineCycleSupplySnapshots { get; set; } = new();

    public int Version { get; set; } = 7;
    public Dictionary<ulong, CharacterLotteryRecord> Characters { get; set; } = new();
    public List<OpenPlotRecord> OpenPlots { get; set; } = new();
    public Dictionary<ulong, CharacterGilRecord> CharacterGil { get; set; } = new();
    public Dictionary<ulong, CustomDeliveryCharacterRecord> CustomDeliveryCharacters { get; set; } = new();
    public Dictionary<ulong, FreeCompanyGilRecord> FreeCompanyGil { get; set; } = new();
    public Dictionary<string, HousingDemolitionRecord> HousingDemolition { get; set; } = new();
    public CustomDeliverySettings CustomDeliverySettings { get; set; } = new();
    public CrafterLevelingSettings CrafterLeveling { get; set; } = new();
    public CraftPlanSettings CraftPlans { get; set; } = new();
    public Dictionary<ulong, CrafterLevelingSettings> CrafterLevelingCharacters { get; set; } = new();
    public DateTime? OpenPlotsCycleStartsAtUtc { get; set; }
    // 2026-08-13 00:00 JST: beginning of an entry period.
    public DateTime CycleAnchorUtc { get; set; } = new(2026, 8, 12, 15, 0, 0, DateTimeKind.Utc);
    public bool LinkEnabled { get; set; }
    public ulong LinkLeaderContentId { get; set; }
    public bool AutoFollowEnabled { get; set; } = true;
    public bool SyncJumpEnabled { get; set; }
    public bool SyncSprintEnabled { get; set; }
    public bool AutoRidePillionEnabled { get; set; } = true;
    public bool MountRouletteFallbackEnabled { get; set; } = true;
    public bool AutoAcceptPartyInviteEnabled { get; set; } = true;
    public bool SyncSealedAreaTransferEnabled { get; set; } = true;
    public bool PauseLinkInCombat { get; set; } = true;
    public bool FollowNearby { get; set; }
    public bool DistanceOnlyFollowEnabled { get; set; }
    public bool SpreadFollowers { get; set; } = true;
    public float FollowStartDistance { get; set; } = 5f;
    public float? FollowMaxDistance { get; set; }
    public bool PreferBossModFollow { get; set; }
    public Dictionary<ulong, FollowOverrides> CharacterFollowOverrides { get; set; } = new();
    public Dictionary<string, FollowOverrides> PairFollowOverrides { get; set; } = new();
    public bool VnavmeshStuckRecoveryEnabled { get; set; } = true;
    public bool SyncLeaderInteractionEnabled { get; set; }
    public bool CombatLinkEnabled { get; set; }
    public bool AutoLimitBreakEnabled { get; set; }
    public ulong LimitBreakCharacterId { get; set; }
    public bool AutoTankStanceEnabled { get; set; }
    public bool SageAutoKardiaOnTank { get; set; }
    public bool FollowerBmrAutoOnLinkStart { get; set; }
    public bool AutoBarrierLeaderEnabled { get; set; } = true;
    public bool KeepCombatRangeEnabled { get; set; }
    public bool UseBossModReborn { get; set; } = true;
    public bool SyncBmrControls { get; set; }
    public bool BmrRoleDodgeEnabled { get; set; }
    public bool BmrRoleCombatDistanceEnabled { get; set; }
    public float BmrTankCombatDistance { get; set; } = 1.5f;
    public float BmrHealerCombatDistance { get; set; } = 6f;
    public float BmrMeleeCombatDistance { get; set; } = 2f;
    public float BmrRangedCombatDistance { get; set; } = 10f;
    public BossModCombatRole BossModRole { get; set; } = BossModCombatRole.PreserveExisting;
    public bool UseRotationSolverReborn { get; set; } = true;
    public float DeepDungeonCombatDelaySeconds { get; set; } = 3f;
    public float CombatStopDelaySeconds { get; set; } = 3f;
    public bool OccultAethernetSyncEnabled { get; set; } = true;
    public bool SyncReturnEnabled { get; set; } = true;
    public bool SyncDutyCommenceEnabled { get; set; } = true;
    public byte LinkedRouletteId { get; set; } = 1;
    public int LinkedRouletteRuns { get; set; } = 1;
    public bool SyncTeleportInvitationEnabled { get; set; } = true;
    public bool SyncRegularTeleportEnabled { get; set; } = true;
    public bool SyncCityAethernetEnabled { get; set; } = true;
    public bool SyncResidentialAethernetEnabled { get; set; } = true;
    public bool SyncZoneBoundaryEnabled { get; set; } = true;
    public bool SyncFreeCompanyEstateEnabled { get; set; } = true;
    public bool AutoOpenNearbyTreasureEnabled { get; set; } = true;
    public bool RoleBasedFpsEnabled { get; set; }
    public int LeaderFpsLimit { get; set; } = 60;
    public int FollowerFpsLimit { get; set; } = 30;
    public string Language { get; set; } = "ja";
    public bool ShowChatMessages { get; set; }
    // Local installation opt-in. Deliberately not copied by SharedConfigurationStore settings merges.
    public bool WebSyncEnabled { get; set; }
    public string LocalLinkKey { get; set; } = string.Empty;
    public bool WindowCompactMode { get; set; }
    public float WindowBackgroundOpacity { get; set; } = 0.96f;
    public float CompactWindowBackgroundOpacity { get; set; } = 0.96f;
    public bool CompactMainMenu { get; set; }
    public HashSet<int> HiddenCompactMenuSections { get; set; } = new();
    public bool HasExpandedWindowPlacement { get; set; }
    public float ExpandedWindowX { get; set; }
    public float ExpandedWindowY { get; set; }
    public float ExpandedWindowWidth { get; set; } = 940f;
    public float ExpandedWindowHeight { get; set; } = 520f;
    public bool HasCompactWindowPosition { get; set; }
    public float CompactWindowX { get; set; }
    public float CompactWindowY { get; set; }
    public int LastMainSection { get; set; }
    public int LastHousingSection { get; set; }

    public void Save() => Plugin.SaveConfiguration(this);
}

[Serializable]
public sealed class CraftPlanSettings
{
    public List<SavedRecipePlanEntry> Recipes { get; set; } = new();
    public List<SavedCompanyCraftPlanEntry> CompanyCrafts { get; set; } = new();
    public DateTime UpdatedAtUtc { get; set; }
}

[Serializable]
public sealed class SavedRecipePlanEntry
{
    public uint RecipeId { get; set; }
    public int CraftCount { get; set; } = 1;
}

[Serializable]
public sealed class SavedCompanyCraftPlanEntry
{
    public uint SequenceId { get; set; }
    public int Quantity { get; set; } = 1;
}

[Serializable]
public sealed class FollowOverrides
{
    public float? Distance { get; set; }
    public float? MaxDistance { get; set; }
    public bool? PreferBossMod { get; set; }
    public bool? Recovery { get; set; }
    public bool? MountFallback { get; set; }

    public static string PairKey(ulong follower, ulong leader) => $"{follower}:{leader}";

    public static FollowOverrides Resolve(Configuration config, ulong follower, ulong leader)
    {
        config.CharacterFollowOverrides.TryGetValue(follower, out var character);
        config.PairFollowOverrides.TryGetValue(PairKey(follower, leader), out var pair);
        var distanceProfile = pair?.Distance is not null ? pair : character;
        var distance = distanceProfile?.Distance ?? config.FollowStartDistance;
        var maxDistance = distanceProfile?.Distance is not null
            ? distanceProfile.MaxDistance : config.FollowMaxDistance;
        distance = float.IsFinite(distance) ? Math.Clamp(distance, 1f, 15f) : 5f;
        return new FollowOverrides
        {
            Distance = distance,
            MaxDistance = maxDistance is float max && float.IsFinite(max) ? Math.Clamp(max, distance, 15f) : distance,
            PreferBossMod = pair?.PreferBossMod ?? character?.PreferBossMod ?? config.PreferBossModFollow,
            Recovery = pair?.Recovery ?? character?.Recovery ?? config.VnavmeshStuckRecoveryEnabled,
            MountFallback = pair?.MountFallback ?? character?.MountFallback ?? config.MountRouletteFallbackEnabled,
        };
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

public enum OwnedEstateKind
{
    Personal,
    FreeCompany,
}

[Serializable]
public sealed class HousingDemolitionRecord
{
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明なキャラクター";
    public string WorldName { get; set; } = "不明";
    public OwnedEstateKind EstateKind { get; set; }
    public bool IsOwned { get; set; }
    public ulong HouseId { get; set; }
    public ushort HouseWorldId { get; set; }
    public ushort HouseTerritoryTypeId { get; set; }
    public byte HouseWard { get; set; }
    public byte HousePlot { get; set; }
    public DateTime? LastEnteredAt { get; set; }
    public DateTime LastOwnershipCheckedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public static string Key(ulong contentId, OwnedEstateKind kind) => $"{contentId}:{kind}";
}

[Serializable]
public sealed class CustomDeliverySettings
{
    public CustomDeliveryJobType JobType { get; set; } = CustomDeliveryJobType.Crafter;
    public CustomDeliveryScripPreference ScripPreference { get; set; } = CustomDeliveryScripPreference.Orange;
    public uint PreferredNpcId { get; set; }
    public bool PrioritizeBonus { get; set; } = true;
    public bool AutoExchangeEnabled { get; set; }
    [Obsolete("Use PurpleExchangeItemId and OrangeExchangeItemId.")]
    public uint ExchangeItemId { get; set; }
    public uint PurpleExchangeItemId { get; set; }
    public uint OrangeExchangeItemId { get; set; }
    public int ExchangeThreshold { get; set; } = 3500;
    public bool RunUntilWeeklyLimit { get; set; } = true;
    public uint CrafterJobId { get; set; } = 8;
    public uint GathererJobId { get; set; } = 16;
}

public enum CustomDeliveryJobType
{
    Crafter,
    Gatherer,
}

public enum CustomDeliveryScripPreference
{
    Orange,
    Purple,
    HighestTotal,
}

[Serializable]
public sealed class CustomDeliveryCharacterRecord
{
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明";
    public string WorldName { get; set; } = "不明";
    public int RemainingWeeklyAllowances { get; set; }
    public uint PurpleCrafterScrip { get; set; }
    public uint PurpleGathererScrip { get; set; }
    public uint OrangeCrafterScrip { get; set; }
    public uint OrangeGathererScrip { get; set; }
    public DateTime UpdatedAt { get; set; }
}

[Serializable]
public sealed class CharacterGilRecord
{
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明";
    public string WorldName { get; set; } = "不明";
    public uint Gil { get; set; }
    public DateTime UpdatedAt { get; set; }
    public Dictionary<ulong, RetainerGilRecord> Retainers { get; set; } = new();
}

[Serializable]
public sealed class RetainerGilRecord
{
    public ulong RetainerId { get; set; }
    public string Name { get; set; } = "不明なリテイナー";
    public uint Gil { get; set; }
    public DateTime UpdatedAt { get; set; }
}

[Serializable]
public sealed class FreeCompanyGilRecord
{
    public ulong FreeCompanyId { get; set; }
    public string Name { get; set; } = "不明なFC";
    public string WorldName { get; set; } = "不明";
    public uint Gil { get; set; }
    public bool GilConfirmed { get; set; }
    public DateTime UpdatedAt { get; set; }
    public ulong LastCheckedByContentId { get; set; }
    public string LastCheckedByName { get; set; } = "不明";
    public uint CompanyCredits { get; set; }
    public bool CompanyCreditsConfirmed { get; set; }
    public DateTime CompanyCreditsUpdatedAt { get; set; }
    public DateTime SubmarinesUpdatedAt { get; set; }
    public Dictionary<string, SubmarineRecord> Submarines { get; set; } = new();
    public DateTime TreasureVoyagesUpdatedAt { get; set; }
    public List<SubmarineTreasureVoyageRecord> TreasureVoyages { get; set; } = new();
}

[Serializable]
public sealed class SubmarineRecord
{
    public string Name { get; set; } = "不明な潜水艦";
    public uint ReturnTimeUnix { get; set; }
    public byte[] RoutePointIds { get; set; } = [];
}

[Serializable]
public sealed class SubmarineTreasureVoyageRecord
{
    public string Id { get; set; } = string.Empty;
    public string SubmarineName { get; set; } = "不明な潜水艦";
    public uint DepartedAtUnix { get; set; }
    public uint ReturnedAtUnix { get; set; }
    public ulong TreasureGil { get; set; }
    public Dictionary<uint, uint>? OtherItems { get; set; }
    public Dictionary<uint, uint> TreasureItems { get; set; } = new();
}

[Serializable]
public sealed class OpenPlotRecord
{
    public ushort WorldId { get; set; }
    public string WorldName { get; set; } = "不明";
    public ushort TerritoryTypeId { get; set; }
    public string DistrictName { get; set; } = "不明";
    public int WardNumber { get; set; }
    public int PlotNumber { get; set; }
    public string Size { get; set; } = "不明";
    public uint Price { get; set; }
    public DateTime CheckedAt { get; set; }
}

[Serializable]
public sealed class CharacterLotteryRecord
{
    public ulong ContentId { get; set; }
    public string CharacterName { get; set; } = "不明なキャラクター";
    public string WorldName { get; set; } = "不明";
    public string? PlotAddress { get; set; }
    public DateTime? EntryPhaseEndsAt { get; set; }
    public bool ResultChecked { get; set; }
    public DateTime LastCheckedAt { get; set; }
    public bool EnabledForDisplay { get; set; }
    public bool EnabledForDemolitionDisplay { get; set; }
    public ushort BidWorldId { get; set; }
    public ushort BidTerritoryTypeId { get; set; }
    public int BidWardNumber { get; set; }
    public int BidPlotNumber { get; set; }
    public uint BidGilDeposited { get; set; }
}

public enum LotteryPhase
{
    Entry,
    Results,
}

public readonly record struct LotteryCycle(
    LotteryPhase Phase,
    DateTime CycleStartsAt,
    DateTime EntryEndsAt,
    DateTime ResultsEndAt)
{
    public static LotteryCycle Current(DateTime now, DateTime anchorUtc)
    {
        var anchor = anchorUtc.Kind == DateTimeKind.Utc ? anchorUtc : anchorUtc.ToUniversalTime();
        var nowUtc = now.ToUniversalTime();
        var cycleIndex = Math.Floor((nowUtc - anchor).TotalDays / 9d);
        var startUtc = anchor.AddDays(cycleIndex * 9d);
        var entryEndUtc = startUtc.AddDays(5);
        var resultsEndUtc = startUtc.AddDays(9);
        return new LotteryCycle(
            nowUtc < entryEndUtc ? LotteryPhase.Entry : LotteryPhase.Results,
            startUtc.ToLocalTime(), entryEndUtc.ToLocalTime(), resultsEndUtc.ToLocalTime());
    }

    public bool HasEntry(CharacterLotteryRecord record) =>
        record.EntryPhaseEndsAt is { } end && Math.Abs((end - EntryEndsAt).TotalMinutes) < 5;
}
