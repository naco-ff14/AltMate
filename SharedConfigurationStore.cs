using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using System.Threading;

namespace AltMate;

internal sealed class SharedConfigurationStore : IDisposable
{
    private const string MutexName = "Local\\AltMate.SharedConfiguration.v1";
    private readonly Mutex mutex;
    private readonly string path;
    private long knownRevision;
    private Guid? knownRecoveryGeneration;
    private DateTime nextReadWarningUtc;
    internal bool LastWriteBlockedByUnreadableSharedFile { get; private set; }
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
            var source = ReadForWrite();
            var document = source.Document;
            try
            {
                if (source.CanInitialize)
                {
                    document = new SharedDocument { Revision = 1, Configuration = Clone(target) };
                    WriteUnsafe(document, source.Primary);
                }
                else if (source.FromBackup && document is not null)
                {
                    AdvanceRevision(document, fromBackup: true);
                    WriteUnsafe(document, source.Primary);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                settingsBaseline = Clone(target);
                WarnUnreadable(error);
                return knownRevision;
            }
            if (document is not null)
            {
                if (!source.CanInitialize)
                    MergeInto(target, document.Configuration, preferIncomingSettings: true);
                knownRevision = document.Revision;
                knownRecoveryGeneration = document.RecoveryGeneration;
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
        LastWriteBlockedByUnreadableSharedFile = false;
        if (!TryEnter(wait))
            return false;
        try
        {
            var source = ReadForWrite();
            if (source.Document is null && !source.CanInitialize)
            {
                LastWriteBlockedByUnreadableSharedFile = true;
                return false;
            }
            var document = source.Document ?? new SharedDocument();
            var merged = document.Configuration ?? new Configuration();
            MergeInto(merged, current, preferIncomingSettings: false);
            if (includeSharedSettings)
                ApplyChangedSettings(merged, current, settingsBaseline);
            document.Configuration = merged;
            AdvanceRevision(document, source.FromBackup);
            WriteUnsafe(document, source.Primary);
            // データのみの保存では、このクライアントで編集中の共通設定を
            // 共有ファイルの旧値で巻き戻さない。
            MergeInto(current, merged, preferIncomingSettings: includeSharedSettings);
            if (includeSharedSettings)
                settingsBaseline = Clone(current);
            knownRevision = document.Revision;
            knownRecoveryGeneration = document.RecoveryGeneration;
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
        return TryReload(target, knownRevision + 1, out revision);
    }

    internal bool ReloadIfNewer(Configuration target, long minimumRevision, out long revision)
    {
        revision = knownRevision;
        if (minimumRevision <= knownRevision)
            return false;
        return TryReload(target, minimumRevision, out revision);
    }

    private bool TryReload(Configuration target, long minimumRevision, out long revision)
    {
        revision = knownRevision;
        if (!TryEnter(wait: false))
            return false;
        using var diagnostic = AltMatePerf.Measure(AltMatePerfStage.SharedReload);
        try
        {
            var primary = ReadDocument(path);
            if (primary.Document is not { } document)
            {
                if (primary.State != ReadState.Missing)
                    WarnUnreadable(primary.Error);
                return false;
            }
            observedFile = FileStamp();
            // A reader never imports a bare backup. It can accept a successfully installed
            // recovery generation via its regular poll even if the clock or revision went backwards.
            var newRecovery = document.RecoveryGeneration.HasValue &&
                document.RecoveryGeneration != knownRecoveryGeneration;
            if (!newRecovery && (document.Revision < minimumRevision || document.Revision <= knownRevision))
                return false;
            MergeInto(target, document.Configuration, preferIncomingSettings: true);
            settingsBaseline = Clone(target);
            knownRevision = document.Revision;
            knownRecoveryGeneration = document.RecoveryGeneration;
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

    private WriteSource ReadForWrite()
    {
        var primary = ReadDocument(path);
        if (primary.Document is { } document)
        {
            observedFile = FileStamp();
            return new(primary.State, document);
        }

        // A transient sharing or permission error is not proof of corruption.
        // In that case do not attempt to replace the primary, even with a good backup.
        if (primary.State == ReadState.Unavailable)
        {
            WarnUnreadable(primary.Error);
            return new(primary.State, null);
        }

        var backup = ReadDocument(path + ".bak");
        if (backup.Document is { } recovered)
            return new(primary.State, recovered, FromBackup: true);

        if (primary.State == ReadState.Missing && backup.State == ReadState.Missing && knownRevision == 0)
            return new(primary.State, null, CanInitialize: true);

        WarnUnreadable(primary.Error ?? backup.Error);
        return new(primary.State, null);
    }

    private (ReadState State, SharedDocument? Document, Exception? Error) ReadDocument(string file)
    {
        try
        {
            var text = File.ReadAllText(file);
            // Json.NET accepts extensions such as trailing commas. Reject them before
            // promoting a file that older clients and the sync exporter cannot read.
            using var validated = SyncContracts.SyncContract.TryParseSharedDocument(text)
                ?? throw new JsonException("Invalid shared configuration envelope.");
            var document = PluginJson.Deserialize<SharedDocument>(text);
            if (document?.Configuration is null || document.Revision is <= 0 or >= 9_007_199_254_740_990L)
                throw new JsonException("Shared configuration envelope or revision is invalid.");
            if (File.Exists(PlannerPath))
            {
                try
                {
                    var protectedPlan = PluginJson.Deserialize<CraftPlanSettings>(File.ReadAllText(PlannerPath));
                    document.Configuration.CraftPlans = MergePlans(document.Configuration.CraftPlans, protectedPlan);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
                {
                    Plugin.Log.Warning(error, "AltMate: failed to read FC planner snapshot.");
                }
            }
            return (ReadState.Ready, document, null);
        }
        catch (FileNotFoundException) { return (ReadState.Missing, null, null); }
        catch (JsonException error) { return (ReadState.Corrupt, null, error); }
        catch (IOException error) { return (ReadState.Unavailable, null, error); }
        catch (UnauthorizedAccessException error) { return (ReadState.Unavailable, null, error); }
    }

    private void WarnUnreadable(Exception? error)
    {
        var now = DateTime.UtcNow;
        if (now < nextReadWarningUtc)
            return;
        nextReadWarningUtc = now.AddSeconds(30);
        Plugin.Log.Warning(error ?? new IOException("Shared configuration disappeared after it was loaded."),
            "AltMate共有設定を安全に読み書きできません。既存ファイルと設定を維持して再試行します。");
    }

    private void AdvanceRevision(SharedDocument document, bool fromBackup)
    {
        var previous = Math.Max(document.Revision, knownRevision);
        if (fromBackup)
        {
            // A previous backup normally trails its primary by one. The time floor also
            // outruns ordinary pre-recovery revisions. The generation handles clock rollback.
            document.Revision = Math.Max(previous + 2, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            document.RecoveryGeneration = Guid.NewGuid();
        }
        else
            document.Revision = previous + 1;
    }

    // Older game clients rewrite shared-config without the FC planner fields.
    // Keep their latest explicit values under the same cross-process mutex.
    private string PlannerPath => Path.Combine(Path.GetDirectoryName(path)!, "fc-planner.json");
    private DateTime protectedPlanStamp;

    private static CraftPlanSettings MergePlans(CraftPlanSettings? current, CraftPlanSettings? incoming)
    {
        if (incoming == null) return current ?? new();
        if (current == null) return incoming;
        var plan = incoming.UpdatedAtUtc >= current.UpdatedAtUtc ? incoming : current;
        var other = ReferenceEquals(plan, incoming) ? current : incoming;
        bool migrate = plan.DetailsUpdatedAtUtc == default && other.DetailsUpdatedAtUtc == default &&
            plan.UpdatedAtUtc == other.UpdatedAtUtc && plan.ReusableParts.Count == 0 &&
            plan.CompanyWorkers.Count == 0 && plan.WorkOrders == null;
        if (other.DetailsUpdatedAtUtc > plan.DetailsUpdatedAtUtc || migrate)
        {
            plan.ReusableParts = other.ReusableParts;
            plan.CompanyWorkers = other.CompanyWorkers;
            plan.WorkOrders = plan.CompanyCrafts.Select(x => (x.SequenceId, x.Quantity))
                .SequenceEqual(other.CompanyCrafts.Select(x => (x.SequenceId, x.Quantity))) ? other.WorkOrders : null;
            plan.DetailsUpdatedAtUtc = other.DetailsUpdatedAtUtc;
        }
        if (plan.WorkOrders != null && other.WorkOrders != null &&
            !ReferenceEquals(plan.WorkOrders, other.WorkOrders))
        {
            foreach (var worker in plan.WorkOrders)
            {
                var peer = other.WorkOrders.FirstOrDefault(w => w.Id == worker.Id && w.AssignmentId == worker.AssignmentId);
                if (peer == null || ReferenceEquals(worker, peer)) continue;
                foreach (var (item, progress) in peer.Progress)
                    if (!worker.Progress.TryGetValue(item, out var saved) || progress.UpdatedAtUtc > saved.UpdatedAtUtc)
                        worker.Progress[item] = progress;
            }
        }
        return plan;
    }

    private void WriteUnsafe(SharedDocument document, ReadState primaryState)
    {
        var temporary = path + "." + Environment.ProcessId + ".tmp";
        try
        {
            var plan = document.Configuration.CraftPlans;
            if (plan != null && plan.DetailsUpdatedAtUtc == default &&
                (plan.CompanyWorkers.Count > 0 || plan.ReusableParts.Count > 0 || plan.WorkOrders != null))
                plan.DetailsUpdatedAtUtc = plan.UpdatedAtUtc;
            if (plan != null && plan.DetailsUpdatedAtUtc > protectedPlanStamp)
            {
                var plannerTemp = PlannerPath + ".tmp";
                File.WriteAllText(plannerTemp, PluginJson.Serialize(plan));
                File.Move(plannerTemp, PlannerPath, overwrite: true);
                protectedPlanStamp = plan.DetailsUpdatedAtUtc;
            }
            File.WriteAllText(temporary, PluginJson.Serialize(document, indented: true));
            if (primaryState == ReadState.Missing)
            {
                File.Move(temporary, path);
            }
            else if (primaryState is ReadState.Ready or ReadState.Corrupt)
            {
                // File.Replace backs up the OLD primary. A failed primary must never rotate over .bak.
                var backup = primaryState == ReadState.Ready ? path + ".bak" :
                    path + ".corrupt." + Guid.NewGuid().ToString("N");
                try { File.Replace(temporary, path, backup, true); }
                catch (PlatformNotSupportedException)
                {
                    File.Copy(path, backup, overwrite: primaryState == ReadState.Ready);
                    File.Move(temporary, path, overwrite: true);
                }
            }
            else
                throw new InvalidOperationException("Cannot replace an unverified primary file.");
            observedFile = FileStamp();
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private enum ReadState { Missing, Ready, Corrupt, Unavailable }

    private readonly record struct WriteSource(ReadState Primary, SharedDocument? Document,
        bool FromBackup = false, bool CanInitialize = false);

    private static void MergeOverrideChanges<TKey>(Dictionary<TKey, FollowOverrides> target,
        Dictionary<TKey, FollowOverrides> current, Dictionary<TKey, FollowOverrides> baseline) where TKey : notnull
    {
        foreach (var key in current.Keys.Union(baseline.Keys))
        {
            current.TryGetValue(key, out var value);
            baseline.TryGetValue(key, out var before);
            if (PluginJson.Serialize(value) == PluginJson.Serialize(before)) continue;
            if (value is null) target.Remove(key);
            else target[key] = PluginJson.Deserialize<FollowOverrides>(PluginJson.Serialize(value))!;
        }
    }

    private static Configuration Clone(Configuration source) =>
        PluginJson.Deserialize<Configuration>(PluginJson.Serialize(source)) ?? new Configuration();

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
        target.CraftPlans = MergePlans(target.CraftPlans, incoming.CraftPlans);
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
        ApplySharedScalarSettings(target, incoming);
        target.SubmarineCycleCharacters = incoming.SubmarineCycleCharacters;
        target.SubmarineCycleSellItems = incoming.SubmarineCycleSellItems;
        target.SubmarineCycleLastReport = incoming.SubmarineCycleLastReport;
        target.CharacterFollowOverrides = incoming.CharacterFollowOverrides;
        target.PairFollowOverrides = incoming.PairFollowOverrides;
        target.CustomDeliverySettings = incoming.CustomDeliverySettings ?? new CustomDeliverySettings();
        target.HiddenCompactMenuSections = incoming.HiddenCompactMenuSections is null
            ? new HashSet<int>()
            : new HashSet<int>(incoming.HiddenCompactMenuSections);
    }

    private static void ApplyChangedSettings(Configuration target, Configuration current, Configuration baseline)
    {
        ApplySharedScalarSettings(target, current, baseline);
        if (!current.SubmarineCycleCharacters.SequenceEqual(baseline.SubmarineCycleCharacters))
            target.SubmarineCycleCharacters = current.SubmarineCycleCharacters;
        if (!current.SubmarineCycleSellItems.SetEquals(baseline.SubmarineCycleSellItems))
            target.SubmarineCycleSellItems = current.SubmarineCycleSellItems;
        if (!current.SubmarineCycleLastReport.SequenceEqual(baseline.SubmarineCycleLastReport))
            target.SubmarineCycleLastReport = current.SubmarineCycleLastReport;
        MergeOverrideChanges(target.CharacterFollowOverrides, current.CharacterFollowOverrides, baseline.CharacterFollowOverrides);
        MergeOverrideChanges(target.PairFollowOverrides, current.PairFollowOverrides, baseline.PairFollowOverrides);
        if (PluginJson.Serialize(current.CustomDeliverySettings) !=
            PluginJson.Serialize(baseline.CustomDeliverySettings))
            target.CustomDeliverySettings = current.CustomDeliverySettings;
        if (!(current.HiddenCompactMenuSections ?? new HashSet<int>())
            .SetEquals(baseline.HiddenCompactMenuSections ?? new HashSet<int>()))
            target.HiddenCompactMenuSections = new HashSet<int>(current.HiddenCompactMenuSections ?? new HashSet<int>());
    }

    // One list for a full incoming snapshot and for a stale writer's field-level delta.
    // When baseline is absent, copy the incoming values except for an empty link key.
    private static void ApplySharedScalarSettings(Configuration target, Configuration source, Configuration? baseline = null)
    {
        if (baseline is null || source.LinkEnabled != baseline.LinkEnabled)
            target.LinkEnabled = source.LinkEnabled;
        if (baseline is null || source.LinkLeaderContentId != baseline.LinkLeaderContentId)
            target.LinkLeaderContentId = source.LinkLeaderContentId;
        if (baseline is null || source.AutoFollowEnabled != baseline.AutoFollowEnabled)
            target.AutoFollowEnabled = source.AutoFollowEnabled;
        if (baseline is null || source.SyncJumpEnabled != baseline.SyncJumpEnabled)
            target.SyncJumpEnabled = source.SyncJumpEnabled;
        if (baseline is null || source.SyncSprintEnabled != baseline.SyncSprintEnabled)
            target.SyncSprintEnabled = source.SyncSprintEnabled;
        if (baseline is null || source.AutoRidePillionEnabled != baseline.AutoRidePillionEnabled)
            target.AutoRidePillionEnabled = source.AutoRidePillionEnabled;
        if (baseline is null || source.MountRouletteFallbackEnabled != baseline.MountRouletteFallbackEnabled)
            target.MountRouletteFallbackEnabled = source.MountRouletteFallbackEnabled;
        if (baseline is null || source.AutoAcceptPartyInviteEnabled != baseline.AutoAcceptPartyInviteEnabled)
            target.AutoAcceptPartyInviteEnabled = source.AutoAcceptPartyInviteEnabled;
        if (baseline is null || source.SyncSealedAreaTransferEnabled != baseline.SyncSealedAreaTransferEnabled)
            target.SyncSealedAreaTransferEnabled = source.SyncSealedAreaTransferEnabled;
        if (baseline is null || source.PauseLinkInCombat != baseline.PauseLinkInCombat)
            target.PauseLinkInCombat = source.PauseLinkInCombat;
        if (baseline is null || Math.Abs(source.FollowStartDistance - baseline.FollowStartDistance) > 0.001f)
            target.FollowStartDistance = source.FollowStartDistance;
        if (baseline is null || source.FollowMaxDistance != baseline.FollowMaxDistance)
            target.FollowMaxDistance = source.FollowMaxDistance;
        if (baseline is null || source.FollowNearby != baseline.FollowNearby)
            target.FollowNearby = source.FollowNearby;
        if (baseline is null || source.DistanceOnlyFollowEnabled != baseline.DistanceOnlyFollowEnabled)
            target.DistanceOnlyFollowEnabled = source.DistanceOnlyFollowEnabled;
        if (baseline is null || source.SpreadFollowers != baseline.SpreadFollowers)
            target.SpreadFollowers = source.SpreadFollowers;
        if (baseline is null || source.PreferBossModFollow != baseline.PreferBossModFollow)
            target.PreferBossModFollow = source.PreferBossModFollow;
        if (baseline is null || source.VnavmeshStuckRecoveryEnabled != baseline.VnavmeshStuckRecoveryEnabled)
            target.VnavmeshStuckRecoveryEnabled = source.VnavmeshStuckRecoveryEnabled;
        if (baseline is null || source.SyncLeaderInteractionEnabled != baseline.SyncLeaderInteractionEnabled)
            target.SyncLeaderInteractionEnabled = source.SyncLeaderInteractionEnabled;
        if (baseline is null || source.CombatLinkEnabled != baseline.CombatLinkEnabled)
            target.CombatLinkEnabled = source.CombatLinkEnabled;
        if (baseline is null || source.AutoLimitBreakEnabled != baseline.AutoLimitBreakEnabled)
            target.AutoLimitBreakEnabled = source.AutoLimitBreakEnabled;
        if (baseline is null || source.LimitBreakCharacterId != baseline.LimitBreakCharacterId)
            target.LimitBreakCharacterId = source.LimitBreakCharacterId;
        if (baseline is null || source.AutoTankStanceEnabled != baseline.AutoTankStanceEnabled)
            target.AutoTankStanceEnabled = source.AutoTankStanceEnabled;
        if (baseline is null || source.SageAutoKardiaOnTank != baseline.SageAutoKardiaOnTank)
            target.SageAutoKardiaOnTank = source.SageAutoKardiaOnTank;
        if (baseline is null || source.FollowerBmrAutoOnLinkStart != baseline.FollowerBmrAutoOnLinkStart)
            target.FollowerBmrAutoOnLinkStart = source.FollowerBmrAutoOnLinkStart;
        if (baseline is null || source.AutoBarrierLeaderEnabled != baseline.AutoBarrierLeaderEnabled)
            target.AutoBarrierLeaderEnabled = source.AutoBarrierLeaderEnabled;
        if (baseline is null || source.KeepCombatRangeEnabled != baseline.KeepCombatRangeEnabled)
            target.KeepCombatRangeEnabled = source.KeepCombatRangeEnabled;
        if (baseline is null || source.BossModRole != baseline.BossModRole)
            target.BossModRole = source.BossModRole;
        if (baseline is null || source.BmrRoleCombatDistanceEnabled != baseline.BmrRoleCombatDistanceEnabled)
            target.BmrRoleCombatDistanceEnabled = source.BmrRoleCombatDistanceEnabled;
        if (baseline is null || source.BmrTankCombatDistance != baseline.BmrTankCombatDistance)
            target.BmrTankCombatDistance = source.BmrTankCombatDistance;
        if (baseline is null || source.BmrHealerCombatDistance != baseline.BmrHealerCombatDistance)
            target.BmrHealerCombatDistance = source.BmrHealerCombatDistance;
        if (baseline is null || source.BmrMeleeCombatDistance != baseline.BmrMeleeCombatDistance)
            target.BmrMeleeCombatDistance = source.BmrMeleeCombatDistance;
        if (baseline is null || source.BmrRangedCombatDistance != baseline.BmrRangedCombatDistance)
            target.BmrRangedCombatDistance = source.BmrRangedCombatDistance;
        if (baseline is null || source.UseBossModReborn != baseline.UseBossModReborn)
            target.UseBossModReborn = source.UseBossModReborn;
        if (baseline is null || source.UseRotationSolverReborn != baseline.UseRotationSolverReborn)
            target.UseRotationSolverReborn = source.UseRotationSolverReborn;
        if (baseline is null || source.DeepDungeonCombatDelaySeconds != baseline.DeepDungeonCombatDelaySeconds)
            target.DeepDungeonCombatDelaySeconds = source.DeepDungeonCombatDelaySeconds;
        if (baseline is null || Math.Abs(source.CombatStopDelaySeconds - baseline.CombatStopDelaySeconds) > 0.001f)
            target.CombatStopDelaySeconds = source.CombatStopDelaySeconds;
        if (baseline is null || source.OccultAethernetSyncEnabled != baseline.OccultAethernetSyncEnabled)
            target.OccultAethernetSyncEnabled = source.OccultAethernetSyncEnabled;
        if (baseline is null || source.SyncReturnEnabled != baseline.SyncReturnEnabled)
            target.SyncReturnEnabled = source.SyncReturnEnabled;
        if (baseline is null || source.SyncDutyCommenceEnabled != baseline.SyncDutyCommenceEnabled)
            target.SyncDutyCommenceEnabled = source.SyncDutyCommenceEnabled;
        if (baseline is null || source.LinkedUseFixedDungeon != baseline.LinkedUseFixedDungeon)
            target.LinkedUseFixedDungeon = source.LinkedUseFixedDungeon;
        if (baseline is null || source.LinkedDungeonId != baseline.LinkedDungeonId)
            target.LinkedDungeonId = source.LinkedDungeonId;
        if (baseline is null || source.LinkedRouletteId != baseline.LinkedRouletteId)
            target.LinkedRouletteId = source.LinkedRouletteId;
        if (baseline is null || source.LinkedRouletteRuns != baseline.LinkedRouletteRuns)
            target.LinkedRouletteRuns = source.LinkedRouletteRuns;
        if (baseline is null || source.SyncTeleportInvitationEnabled != baseline.SyncTeleportInvitationEnabled)
            target.SyncTeleportInvitationEnabled = source.SyncTeleportInvitationEnabled;
        if (baseline is null || source.SyncRegularTeleportEnabled != baseline.SyncRegularTeleportEnabled)
            target.SyncRegularTeleportEnabled = source.SyncRegularTeleportEnabled;
        if (baseline is null || source.SyncCityAethernetEnabled != baseline.SyncCityAethernetEnabled)
            target.SyncCityAethernetEnabled = source.SyncCityAethernetEnabled;
        if (baseline is null || source.SyncResidentialAethernetEnabled != baseline.SyncResidentialAethernetEnabled)
            target.SyncResidentialAethernetEnabled = source.SyncResidentialAethernetEnabled;
        if (baseline is null || source.SyncZoneBoundaryEnabled != baseline.SyncZoneBoundaryEnabled)
            target.SyncZoneBoundaryEnabled = source.SyncZoneBoundaryEnabled;
        if (baseline is null || source.SyncFreeCompanyEstateEnabled != baseline.SyncFreeCompanyEstateEnabled)
            target.SyncFreeCompanyEstateEnabled = source.SyncFreeCompanyEstateEnabled;
        if (baseline is null || source.AutoOpenNearbyTreasureEnabled != baseline.AutoOpenNearbyTreasureEnabled)
            target.AutoOpenNearbyTreasureEnabled = source.AutoOpenNearbyTreasureEnabled;
        if (baseline is null || source.RoleBasedFpsEnabled != baseline.RoleBasedFpsEnabled)
            target.RoleBasedFpsEnabled = source.RoleBasedFpsEnabled;
        if (baseline is null || source.LeaderFpsLimit != baseline.LeaderFpsLimit)
            target.LeaderFpsLimit = source.LeaderFpsLimit;
        if (baseline is null || source.FollowerFpsLimit != baseline.FollowerFpsLimit)
            target.FollowerFpsLimit = source.FollowerFpsLimit;
        if (baseline is null || source.Language != baseline.Language)
            target.Language = source.Language;
        if (baseline is null || source.ShowChatMessages != baseline.ShowChatMessages)
            target.ShowChatMessages = source.ShowChatMessages;
        if (baseline is null || Math.Abs(source.WindowBackgroundOpacity - baseline.WindowBackgroundOpacity) > 0.001f)
            target.WindowBackgroundOpacity = source.WindowBackgroundOpacity;
        if (baseline is null || Math.Abs(source.CompactWindowBackgroundOpacity - baseline.CompactWindowBackgroundOpacity) > 0.001f)
            target.CompactWindowBackgroundOpacity = source.CompactWindowBackgroundOpacity;
        if (baseline is null || source.CompactMainMenu != baseline.CompactMainMenu)
            target.CompactMainMenu = source.CompactMainMenu;
        if (baseline is null ? !string.IsNullOrWhiteSpace(source.LocalLinkKey) : source.LocalLinkKey != baseline.LocalLinkKey)
            target.LocalLinkKey = source.LocalLinkKey;
    }

    public void Dispose() => mutex.Dispose();

    private sealed class SharedDocument
    {
        [JsonRequired]
        public long Revision { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public Guid? RecoveryGeneration { get; set; }
        [JsonRequired]
        public Configuration Configuration { get; set; } = new();
    }
}
