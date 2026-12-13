using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace AltMate;

internal sealed class SharedConfigurationStore : IDisposable
{
    private const string MutexName = "Local\\AltMate.SharedConfiguration.v1";
    private readonly Mutex mutex;
    private readonly string path;
    private readonly JsonSerializerOptions jsonOptions = new() { WriteIndented = true };
    private long knownRevision;
    private DateTime lastPollUtc;
    private DateTime lastFullPollUtc;
    private (DateTime ModifiedUtc, long Length)? observedFile;
    private Configuration settingsBaseline = new();

    internal SharedConfigurationStore() : this(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AltMate"), MutexName)
    {
    }

    internal SharedConfigurationStore(string directory, string mutexName)
    {
        Directory.CreateDirectory(directory);
        path = Path.Combine(directory, "shared-config.json");
        mutex = new Mutex(false, mutexName);
    }

    internal long LoadInto(Configuration target)
    {
        if (!TryEnter())
            return knownRevision;
        try
        {
            var shared = ReadUnsafe();
            if (shared is null)
            {
                var initial = new SharedDocument { Revision = 1, Configuration = Clone(target) };
                WriteUnsafe(initial);
                knownRevision = initial.Revision;
            }
            else
            {
                MergeInto(target, shared.Configuration, preferIncomingSettings: true);
                knownRevision = shared.Revision;
            }
            settingsBaseline = Clone(target);
            return knownRevision;
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal long SaveMerged(Configuration current, bool includeSharedSettings)
    {
        TrySaveMerged(current, includeSharedSettings, out var revision, wait: true);
        return revision;
    }

    internal bool TrySaveMerged(Configuration current, bool includeSharedSettings, out long revision,
        bool wait = false)
    {
        revision = knownRevision;
        if (!TryEnter(wait))
            return false;
        try
        {
            var document = ReadUnsafe() ?? new SharedDocument();
            var merged = document.Configuration ?? new Configuration();
            MergeInto(merged, current, preferIncomingSettings: false);
            if (includeSharedSettings)
                ApplyChangedSettings(merged, current, settingsBaseline);
            document.Configuration = merged;
            document.Revision = Math.Max(document.Revision, knownRevision) + 1;
            WriteUnsafe(document);
            // データのみの保存では、このクライアントで編集中の共通設定を
            // 共有ファイルの旧値で巻き戻さない。
            MergeInto(current, merged, preferIncomingSettings: includeSharedSettings);
            if (includeSharedSettings)
                settingsBaseline = Clone(current);
            knownRevision = document.Revision;
            revision = knownRevision;
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

    internal bool Poll(Configuration target, out long revision)
    {
        revision = knownRevision;
        var now = DateTime.UtcNow;
        if (now - lastPollUtc < TimeSpan.FromSeconds(3))
            return false;
        lastPollUtc = now;
        // A periodic full check also covers replacements with identical file metadata.
        var fullCheck = now - lastFullPollUtc >= TimeSpan.FromMinutes(1);
        if (!fullCheck && observedFile == FileStamp())
            return false;
        if (fullCheck) lastFullPollUtc = now;
        return ReloadIfNewer(target, knownRevision + 1, out revision);
    }

    internal bool ReloadIfNewer(Configuration target, long minimumRevision, out long revision)
    {
        revision = knownRevision;
        if (minimumRevision <= knownRevision) return false;
        if (!TryEnter(wait: false))
            return false;
        try
        {
            var document = ReadUnsafe();
            if (document is null || document.Revision < minimumRevision || document.Revision <= knownRevision)
                return false;
            MergeInto(target, document.Configuration, preferIncomingSettings: true);
            settingsBaseline = Clone(target);
            knownRevision = document.Revision;
            revision = knownRevision;
            return true;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private bool TryEnter(bool wait = true)
    {
        try { return mutex.WaitOne(wait ? TimeSpan.FromSeconds(2) : TimeSpan.Zero); }
        catch (AbandonedMutexException) { return true; }
    }

    private (DateTime ModifiedUtc, long Length)? FileStamp()
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private SharedDocument? ReadUnsafe()
    {
        try
        {
            var stamp = FileStamp();
            var document = File.Exists(path)
                ? JsonSerializer.Deserialize<SharedDocument>(File.ReadAllText(path), jsonOptions)
                : null;
            observedFile = stamp;
            return document;
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "AltMate共有設定を読み込めませんでした。直前の設定を維持します。");
            return null;
        }
    }

    private void WriteUnsafe(SharedDocument document)
    {
        var temporary = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(document, jsonOptions));
        if (File.Exists(path))
        {
            var backup = path + ".bak";
            try { File.Replace(temporary, path, backup, true); }
            catch (PlatformNotSupportedException) { File.Move(temporary, path, true); }
        }
        else
            File.Move(temporary, path);
        observedFile = FileStamp();
    }

    private static void MergeOverrideChanges<TKey>(Dictionary<TKey, FollowOverrides> target,
        Dictionary<TKey, FollowOverrides> current, Dictionary<TKey, FollowOverrides> baseline) where TKey : notnull
    {
        foreach (var key in current.Keys.Union(baseline.Keys))
        {
            current.TryGetValue(key, out var value);
            baseline.TryGetValue(key, out var before);
            if (JsonSerializer.Serialize(value) == JsonSerializer.Serialize(before)) continue;
            if (value is null) target.Remove(key);
            else target[key] = JsonSerializer.Deserialize<FollowOverrides>(JsonSerializer.Serialize(value))!;
        }
    }

    private static Configuration Clone(Configuration source) =>
        JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(source)) ?? new Configuration();

    private static void MergeInto(Configuration target, Configuration? incoming, bool preferIncomingSettings)
    {
        if (incoming is null) return;
        target.SubmarineCycleSupplySnapshots ??= new();
        if (incoming.SubmarineCycleSupplySnapshots is { } supplies)
        {
            foreach (var (characterId, stock) in supplies)
                if (!target.SubmarineCycleSupplySnapshots.TryGetValue(characterId, out var previous) ||
                    stock.ObservedAtUtc > previous.ObservedAtUtc)
                    target.SubmarineCycleSupplySnapshots[characterId] = stock;
        }
        var incomingCycleIsNewer = incoming.OpenPlotsCycleStartsAtUtc is { } incomingCycle &&
            (target.OpenPlotsCycleStartsAtUtc is null || incomingCycle > target.OpenPlotsCycleStartsAtUtc.Value);
        if (incomingCycleIsNewer)
            target.OpenPlots.Clear();
        foreach (var pair in incoming.Characters)
        {
            if (!target.Characters.TryGetValue(pair.Key, out var existing) ||
                pair.Value.LastCheckedAt >= existing.LastCheckedAt)
                target.Characters[pair.Key] = pair.Value;
        }
        foreach (var incomingWard in incoming.OpenPlots.GroupBy(x =>
                     (x.WorldId, x.TerritoryTypeId, x.WardNumber)))
        {
            var newestIncoming = incomingWard.Max(x => x.CheckedAt);
            var newestCurrent = target.OpenPlots
                .Where(x => x.WorldId == incomingWard.Key.WorldId &&
                            x.TerritoryTypeId == incomingWard.Key.TerritoryTypeId &&
                            x.WardNumber == incomingWard.Key.WardNumber)
                .Select(x => x.CheckedAt).DefaultIfEmpty(DateTime.MinValue).Max();
            if (newestIncoming < newestCurrent) continue;
            target.OpenPlots.RemoveAll(x => x.WorldId == incomingWard.Key.WorldId &&
                                            x.TerritoryTypeId == incomingWard.Key.TerritoryTypeId &&
                                            x.WardNumber == incomingWard.Key.WardNumber);
            target.OpenPlots.AddRange(incomingWard);
        }
        foreach (var pair in incoming.CharacterGil)
        {
            if (!target.CharacterGil.TryGetValue(pair.Key, out var current))
            {
                target.CharacterGil[pair.Key] = pair.Value;
                continue;
            }
            if (pair.Value.UpdatedAt >= current.UpdatedAt)
            {
                current.CharacterName = pair.Value.CharacterName;
                current.WorldName = pair.Value.WorldName;
                current.Gil = pair.Value.Gil;
                current.UpdatedAt = pair.Value.UpdatedAt;
            }
            foreach (var retainer in pair.Value.Retainers)
                if (!current.Retainers.TryGetValue(retainer.Key, out var existingRetainer) ||
                    retainer.Value.UpdatedAt >= existingRetainer.UpdatedAt)
                    current.Retainers[retainer.Key] = retainer.Value;
        }
        foreach (var pair in incoming.CustomDeliveryCharacters)
        {
            if (!target.CustomDeliveryCharacters.TryGetValue(pair.Key, out var existing) ||
                pair.Value.UpdatedAt >= existing.UpdatedAt)
                target.CustomDeliveryCharacters[pair.Key] = pair.Value;
        }
        foreach (var pair in incoming.CrafterLevelingCharacters)
        {
            if (!target.CrafterLevelingCharacters.TryGetValue(pair.Key, out var existing) ||
                pair.Value.Progress.UpdatedAt >= existing.Progress.UpdatedAt)
                target.CrafterLevelingCharacters[pair.Key] = pair.Value;
        }
        if (incoming.CraftPlans is { } incomingPlans &&
            (target.CraftPlans is null || incomingPlans.UpdatedAtUtc >= target.CraftPlans.UpdatedAtUtc))
            target.CraftPlans = incomingPlans;
        foreach (var pair in incoming.HousingDemolition)
        {
            if (!target.HousingDemolition.TryGetValue(pair.Key, out var existing) ||
                pair.Value.UpdatedAt >= existing.UpdatedAt)
                target.HousingDemolition[pair.Key] = pair.Value;
        }
        foreach (var pair in incoming.FreeCompanyGil)
        {
            if (!target.FreeCompanyGil.TryGetValue(pair.Key, out var current))
            {
                target.FreeCompanyGil[pair.Key] = pair.Value;
                continue;
            }
            if (pair.Value.UpdatedAt >= current.UpdatedAt &&
                (pair.Value.Gil != 0 || current.Gil == 0 || pair.Value.GilConfirmed))
            {
                current.FreeCompanyId = pair.Value.FreeCompanyId;
                current.Name = pair.Value.Name;
                current.WorldName = pair.Value.WorldName;
                current.Gil = pair.Value.Gil;
                current.GilConfirmed = pair.Value.GilConfirmed;
                current.UpdatedAt = pair.Value.UpdatedAt;
                current.LastCheckedByContentId = pair.Value.LastCheckedByContentId;
                current.LastCheckedByName = pair.Value.LastCheckedByName;
            }
            if (pair.Value.SubmarinesUpdatedAt >= current.SubmarinesUpdatedAt)
            {
                current.SubmarinesUpdatedAt = pair.Value.SubmarinesUpdatedAt;
                current.Submarines = pair.Value.Submarines;
            }
            if (pair.Value.CompanyCreditsUpdatedAt >= current.CompanyCreditsUpdatedAt &&
                pair.Value.CompanyCreditsConfirmed)
            {
                current.CompanyCredits = pair.Value.CompanyCredits;
                current.CompanyCreditsConfirmed = true;
                current.CompanyCreditsUpdatedAt = pair.Value.CompanyCreditsUpdatedAt;
            }
            if (pair.Value.TreasureVoyagesUpdatedAt >= current.TreasureVoyagesUpdatedAt)
            {
                current.TreasureVoyagesUpdatedAt = pair.Value.TreasureVoyagesUpdatedAt;
                current.TreasureVoyages = pair.Value.TreasureVoyages;
            }
        }
        target.Version = Math.Max(target.Version, incoming.Version);
        if (incomingCycleIsNewer || target.OpenPlotsCycleStartsAtUtc is null)
        {
            target.OpenPlotsCycleStartsAtUtc = incoming.OpenPlotsCycleStartsAtUtc;
            target.CycleAnchorUtc = incoming.CycleAnchorUtc;
        }
        if (!preferIncomingSettings) return;
        target.SubmarineCycleCharacters = incoming.SubmarineCycleCharacters;
        target.SubmarineCycleSellItems = incoming.SubmarineCycleSellItems;
        target.SubmarineCycleLastReport = incoming.SubmarineCycleLastReport;
        target.CharacterFollowOverrides = incoming.CharacterFollowOverrides;
        target.PairFollowOverrides = incoming.PairFollowOverrides;
        target.LinkEnabled = incoming.LinkEnabled;
        target.LinkLeaderContentId = incoming.LinkLeaderContentId;
        target.AutoFollowEnabled = incoming.AutoFollowEnabled;
        target.SyncJumpEnabled = incoming.SyncJumpEnabled;
        target.SyncSprintEnabled = incoming.SyncSprintEnabled;
        target.AutoRidePillionEnabled = incoming.AutoRidePillionEnabled;
        target.MountRouletteFallbackEnabled = incoming.MountRouletteFallbackEnabled;
        target.AutoAcceptPartyInviteEnabled = incoming.AutoAcceptPartyInviteEnabled;
        target.SyncSealedAreaTransferEnabled = incoming.SyncSealedAreaTransferEnabled;
        target.PauseLinkInCombat = incoming.PauseLinkInCombat;
        target.FollowStartDistance = incoming.FollowStartDistance;
        target.FollowMaxDistance = incoming.FollowMaxDistance;
        target.FollowNearby = incoming.FollowNearby;
        target.DistanceOnlyFollowEnabled = incoming.DistanceOnlyFollowEnabled;
        target.SpreadFollowers = incoming.SpreadFollowers;
        target.PreferBossModFollow = incoming.PreferBossModFollow;
        target.VnavmeshStuckRecoveryEnabled = incoming.VnavmeshStuckRecoveryEnabled;
        target.SyncLeaderInteractionEnabled = incoming.SyncLeaderInteractionEnabled;
        target.CombatLinkEnabled = incoming.CombatLinkEnabled;
        target.AutoLimitBreakEnabled = incoming.AutoLimitBreakEnabled;
        target.LimitBreakCharacterId = incoming.LimitBreakCharacterId;
        target.AutoTankStanceEnabled = incoming.AutoTankStanceEnabled;
        target.SageAutoKardiaOnTank = incoming.SageAutoKardiaOnTank;
        target.FollowerBmrAutoOnLinkStart = incoming.FollowerBmrAutoOnLinkStart;
        target.AutoBarrierLeaderEnabled = incoming.AutoBarrierLeaderEnabled;
        target.KeepCombatRangeEnabled = incoming.KeepCombatRangeEnabled;
        target.BossModRole = incoming.BossModRole;
        target.BmrRoleCombatDistanceEnabled = incoming.BmrRoleCombatDistanceEnabled;
        target.BmrTankCombatDistance = incoming.BmrTankCombatDistance;
        target.BmrHealerCombatDistance = incoming.BmrHealerCombatDistance;
        target.BmrMeleeCombatDistance = incoming.BmrMeleeCombatDistance;
        target.BmrRangedCombatDistance = incoming.BmrRangedCombatDistance;
        target.UseBossModReborn = incoming.UseBossModReborn;
        target.UseRotationSolverReborn = incoming.UseRotationSolverReborn;
        target.CombatStopDelaySeconds = incoming.CombatStopDelaySeconds;
        target.DeepDungeonCombatDelaySeconds = incoming.DeepDungeonCombatDelaySeconds;
        target.OccultAethernetSyncEnabled = incoming.OccultAethernetSyncEnabled;
        target.SyncReturnEnabled = incoming.SyncReturnEnabled;
        target.SyncDutyCommenceEnabled = incoming.SyncDutyCommenceEnabled;
        target.LinkedRouletteId = incoming.LinkedRouletteId;
        target.LinkedRouletteRuns = incoming.LinkedRouletteRuns;
        target.SyncTeleportInvitationEnabled = incoming.SyncTeleportInvitationEnabled;
        target.SyncRegularTeleportEnabled = incoming.SyncRegularTeleportEnabled;
        target.SyncCityAethernetEnabled = incoming.SyncCityAethernetEnabled;
        target.SyncResidentialAethernetEnabled = incoming.SyncResidentialAethernetEnabled;
        target.SyncZoneBoundaryEnabled = incoming.SyncZoneBoundaryEnabled;
        target.SyncFreeCompanyEstateEnabled = incoming.SyncFreeCompanyEstateEnabled;
        target.AutoOpenNearbyTreasureEnabled = incoming.AutoOpenNearbyTreasureEnabled;
        target.RoleBasedFpsEnabled = incoming.RoleBasedFpsEnabled;
        target.LeaderFpsLimit = incoming.LeaderFpsLimit;
        target.FollowerFpsLimit = incoming.FollowerFpsLimit;
        target.CustomDeliverySettings = incoming.CustomDeliverySettings ?? new CustomDeliverySettings();
        target.Language = incoming.Language;
        target.ShowChatMessages = incoming.ShowChatMessages;
        target.WindowBackgroundOpacity = incoming.WindowBackgroundOpacity;
        target.CompactWindowBackgroundOpacity = incoming.CompactWindowBackgroundOpacity;
        target.CompactMainMenu = incoming.CompactMainMenu;
        target.HiddenCompactMenuSections = incoming.HiddenCompactMenuSections is null
            ? new HashSet<int>()
            : new HashSet<int>(incoming.HiddenCompactMenuSections);
        if (!string.IsNullOrWhiteSpace(incoming.LocalLinkKey)) target.LocalLinkKey = incoming.LocalLinkKey;
    }

    private static void ApplyChangedSettings(Configuration target, Configuration current, Configuration baseline)
    {
        if (!current.SubmarineCycleCharacters.SequenceEqual(baseline.SubmarineCycleCharacters))
            target.SubmarineCycleCharacters = current.SubmarineCycleCharacters;
        if (!current.SubmarineCycleSellItems.SetEquals(baseline.SubmarineCycleSellItems))
            target.SubmarineCycleSellItems = current.SubmarineCycleSellItems;
        if (!current.SubmarineCycleLastReport.SequenceEqual(baseline.SubmarineCycleLastReport))
            target.SubmarineCycleLastReport = current.SubmarineCycleLastReport;
        if (current.LinkEnabled != baseline.LinkEnabled) target.LinkEnabled = current.LinkEnabled;
        if (current.LinkLeaderContentId != baseline.LinkLeaderContentId) target.LinkLeaderContentId = current.LinkLeaderContentId;
        if (current.AutoFollowEnabled != baseline.AutoFollowEnabled) target.AutoFollowEnabled = current.AutoFollowEnabled;
        if (current.SyncJumpEnabled != baseline.SyncJumpEnabled) target.SyncJumpEnabled = current.SyncJumpEnabled;
        if (current.SyncSprintEnabled != baseline.SyncSprintEnabled) target.SyncSprintEnabled = current.SyncSprintEnabled;
        if (current.AutoRidePillionEnabled != baseline.AutoRidePillionEnabled) target.AutoRidePillionEnabled = current.AutoRidePillionEnabled;
        if (current.MountRouletteFallbackEnabled != baseline.MountRouletteFallbackEnabled) target.MountRouletteFallbackEnabled = current.MountRouletteFallbackEnabled;
        if (current.AutoAcceptPartyInviteEnabled != baseline.AutoAcceptPartyInviteEnabled) target.AutoAcceptPartyInviteEnabled = current.AutoAcceptPartyInviteEnabled;
        if (current.SyncSealedAreaTransferEnabled != baseline.SyncSealedAreaTransferEnabled) target.SyncSealedAreaTransferEnabled = current.SyncSealedAreaTransferEnabled;
        if (current.PauseLinkInCombat != baseline.PauseLinkInCombat) target.PauseLinkInCombat = current.PauseLinkInCombat;
        if (Math.Abs(current.FollowStartDistance - baseline.FollowStartDistance) > 0.001f) target.FollowStartDistance = current.FollowStartDistance;
        if (current.FollowMaxDistance != baseline.FollowMaxDistance) target.FollowMaxDistance = current.FollowMaxDistance;
        MergeOverrideChanges(target.CharacterFollowOverrides, current.CharacterFollowOverrides, baseline.CharacterFollowOverrides);
        MergeOverrideChanges(target.PairFollowOverrides, current.PairFollowOverrides, baseline.PairFollowOverrides);
        if (current.FollowNearby != baseline.FollowNearby) target.FollowNearby = current.FollowNearby;
        if (current.DistanceOnlyFollowEnabled != baseline.DistanceOnlyFollowEnabled)
            target.DistanceOnlyFollowEnabled = current.DistanceOnlyFollowEnabled;
        if (current.SpreadFollowers != baseline.SpreadFollowers) target.SpreadFollowers = current.SpreadFollowers;
        if (current.PreferBossModFollow != baseline.PreferBossModFollow) target.PreferBossModFollow = current.PreferBossModFollow;
        if (current.VnavmeshStuckRecoveryEnabled != baseline.VnavmeshStuckRecoveryEnabled) target.VnavmeshStuckRecoveryEnabled = current.VnavmeshStuckRecoveryEnabled;
        if (current.SyncLeaderInteractionEnabled != baseline.SyncLeaderInteractionEnabled) target.SyncLeaderInteractionEnabled = current.SyncLeaderInteractionEnabled;
        if (current.CombatLinkEnabled != baseline.CombatLinkEnabled) target.CombatLinkEnabled = current.CombatLinkEnabled;
        if (current.AutoLimitBreakEnabled != baseline.AutoLimitBreakEnabled) target.AutoLimitBreakEnabled = current.AutoLimitBreakEnabled;
        if (current.LimitBreakCharacterId != baseline.LimitBreakCharacterId) target.LimitBreakCharacterId = current.LimitBreakCharacterId;
        if (current.AutoTankStanceEnabled != baseline.AutoTankStanceEnabled) target.AutoTankStanceEnabled = current.AutoTankStanceEnabled;
        if (current.SageAutoKardiaOnTank != baseline.SageAutoKardiaOnTank) target.SageAutoKardiaOnTank = current.SageAutoKardiaOnTank;
        if (current.FollowerBmrAutoOnLinkStart != baseline.FollowerBmrAutoOnLinkStart) target.FollowerBmrAutoOnLinkStart = current.FollowerBmrAutoOnLinkStart;
        if (current.AutoBarrierLeaderEnabled != baseline.AutoBarrierLeaderEnabled) target.AutoBarrierLeaderEnabled = current.AutoBarrierLeaderEnabled;
        if (current.KeepCombatRangeEnabled != baseline.KeepCombatRangeEnabled) target.KeepCombatRangeEnabled = current.KeepCombatRangeEnabled;
        if (current.BossModRole != baseline.BossModRole) target.BossModRole = current.BossModRole;
        if (current.BmrRoleCombatDistanceEnabled != baseline.BmrRoleCombatDistanceEnabled) target.BmrRoleCombatDistanceEnabled = current.BmrRoleCombatDistanceEnabled;
        if (current.BmrTankCombatDistance != baseline.BmrTankCombatDistance) target.BmrTankCombatDistance = current.BmrTankCombatDistance;
        if (current.BmrHealerCombatDistance != baseline.BmrHealerCombatDistance) target.BmrHealerCombatDistance = current.BmrHealerCombatDistance;
        if (current.BmrMeleeCombatDistance != baseline.BmrMeleeCombatDistance) target.BmrMeleeCombatDistance = current.BmrMeleeCombatDistance;
        if (current.BmrRangedCombatDistance != baseline.BmrRangedCombatDistance) target.BmrRangedCombatDistance = current.BmrRangedCombatDistance;
        if (current.UseBossModReborn != baseline.UseBossModReborn) target.UseBossModReborn = current.UseBossModReborn;
        if (current.UseRotationSolverReborn != baseline.UseRotationSolverReborn) target.UseRotationSolverReborn = current.UseRotationSolverReborn;
        if (current.DeepDungeonCombatDelaySeconds != baseline.DeepDungeonCombatDelaySeconds) target.DeepDungeonCombatDelaySeconds = current.DeepDungeonCombatDelaySeconds;
        if (Math.Abs(current.CombatStopDelaySeconds - baseline.CombatStopDelaySeconds) > 0.001f) target.CombatStopDelaySeconds = current.CombatStopDelaySeconds;
        if (current.OccultAethernetSyncEnabled != baseline.OccultAethernetSyncEnabled) target.OccultAethernetSyncEnabled = current.OccultAethernetSyncEnabled;
        if (current.SyncReturnEnabled != baseline.SyncReturnEnabled) target.SyncReturnEnabled = current.SyncReturnEnabled;
        if (current.SyncDutyCommenceEnabled != baseline.SyncDutyCommenceEnabled) target.SyncDutyCommenceEnabled = current.SyncDutyCommenceEnabled;
        if (current.LinkedRouletteId != baseline.LinkedRouletteId) target.LinkedRouletteId = current.LinkedRouletteId;
        if (current.LinkedRouletteRuns != baseline.LinkedRouletteRuns) target.LinkedRouletteRuns = current.LinkedRouletteRuns;
        if (current.SyncTeleportInvitationEnabled != baseline.SyncTeleportInvitationEnabled) target.SyncTeleportInvitationEnabled = current.SyncTeleportInvitationEnabled;
        if (current.SyncRegularTeleportEnabled != baseline.SyncRegularTeleportEnabled) target.SyncRegularTeleportEnabled = current.SyncRegularTeleportEnabled;
        if (current.SyncCityAethernetEnabled != baseline.SyncCityAethernetEnabled) target.SyncCityAethernetEnabled = current.SyncCityAethernetEnabled;
        if (current.SyncResidentialAethernetEnabled != baseline.SyncResidentialAethernetEnabled) target.SyncResidentialAethernetEnabled = current.SyncResidentialAethernetEnabled;
        if (current.SyncZoneBoundaryEnabled != baseline.SyncZoneBoundaryEnabled) target.SyncZoneBoundaryEnabled = current.SyncZoneBoundaryEnabled;
        if (current.SyncFreeCompanyEstateEnabled != baseline.SyncFreeCompanyEstateEnabled) target.SyncFreeCompanyEstateEnabled = current.SyncFreeCompanyEstateEnabled;
        if (current.AutoOpenNearbyTreasureEnabled != baseline.AutoOpenNearbyTreasureEnabled) target.AutoOpenNearbyTreasureEnabled = current.AutoOpenNearbyTreasureEnabled;
        if (current.RoleBasedFpsEnabled != baseline.RoleBasedFpsEnabled) target.RoleBasedFpsEnabled = current.RoleBasedFpsEnabled;
        if (current.LeaderFpsLimit != baseline.LeaderFpsLimit) target.LeaderFpsLimit = current.LeaderFpsLimit;
        if (current.FollowerFpsLimit != baseline.FollowerFpsLimit) target.FollowerFpsLimit = current.FollowerFpsLimit;
        if (JsonSerializer.Serialize(current.CustomDeliverySettings) !=
            JsonSerializer.Serialize(baseline.CustomDeliverySettings))
            target.CustomDeliverySettings = current.CustomDeliverySettings;
        if (current.Language != baseline.Language) target.Language = current.Language;
        if (current.ShowChatMessages != baseline.ShowChatMessages) target.ShowChatMessages = current.ShowChatMessages;
        if (Math.Abs(current.WindowBackgroundOpacity - baseline.WindowBackgroundOpacity) > 0.001f)
            target.WindowBackgroundOpacity = current.WindowBackgroundOpacity;
        if (Math.Abs(current.CompactWindowBackgroundOpacity - baseline.CompactWindowBackgroundOpacity) > 0.001f)
            target.CompactWindowBackgroundOpacity = current.CompactWindowBackgroundOpacity;
        if (current.CompactMainMenu != baseline.CompactMainMenu)
            target.CompactMainMenu = current.CompactMainMenu;
        if (!(current.HiddenCompactMenuSections ?? new HashSet<int>())
            .SetEquals(baseline.HiddenCompactMenuSections ?? new HashSet<int>()))
            target.HiddenCompactMenuSections = new HashSet<int>(current.HiddenCompactMenuSections ?? new HashSet<int>());
        if (current.LocalLinkKey != baseline.LocalLinkKey) target.LocalLinkKey = current.LocalLinkKey;
    }

    public void Dispose() => mutex.Dispose();

    private sealed class SharedDocument
    {
        public long Revision { get; set; }
        public Configuration Configuration { get; set; } = new();
    }
}
