using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace AltMate;

internal enum ItemStorageKind { Inventory, Saddlebag, Retainer, FreeCompanyChest, Armoire, GlamourDresser, ArmouryChest }

internal sealed class StoredItemRecord
{
    public string Id { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public string ItemName { get; set; } = string.Empty;
    public int Quantity { get; set; }
    public bool IsHq { get; set; }
    public ItemStorageKind StorageKind { get; set; }
    public string OwnerKey { get; set; } = string.Empty;
    public string OwnerName { get; set; } = string.Empty;
    public string WorldName { get; set; } = string.Empty;
    public string StorageName { get; set; } = string.Empty;
    public string StorageKey { get; set; } = string.Empty;
    public int ContainerIndex { get; set; }
    public DateTime ScannedAtUtc { get; set; }
}

internal sealed class ItemInventoryDatabase : IDisposable
{
    private readonly string path;
    private readonly string legacyJsonPath;
    private readonly object gate = new();
    private readonly Channel<SnapshotWrite> writes = Channel.CreateUnbounded<SnapshotWrite>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private readonly CancellationTokenSource cancellation = new();
    private readonly Task worker;
    private Dictionary<SnapshotKey, StoredItemRecord[]> snapshots = new();
    private Dictionary<uint, StoredItemRecord[]> byItemId = new();
    private StoredItemRecord[] allRows = Array.Empty<StoredItemRecord>();
    private long revision;
    private bool indexesDirty;

    // A missing snapshot means the retainer still needs inspection.
    internal bool MayHoldDeliveryItems(ulong retainerId, HashSet<uint> items)
    {
        var key = new SnapshotKey($"retainer:{retainerId}", ItemStorageKind.Retainer, "combined");
        lock (gate)
            return !snapshots.TryGetValue(key, out var rows) || rows.Any(r => r.Quantity > 0 && items.Contains(r.ItemId));
    }

    internal long Revision => Interlocked.Read(ref revision);

    internal ItemInventoryDatabase(string path, string legacyJsonPath)
    {
        this.path = path;
        this.legacyJsonPath = legacyJsonPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var connection = OpenConnection())
        {
            InitializeSchema(connection);
            MigrateLegacyJson(connection);
            ReplaceCache(LoadAll(connection));
        }
        worker = Task.Run(WriterLoopAsync);
    }

    internal void ReplaceSnapshot(string ownerKey, ItemStorageKind kind, string storageKey,
        IEnumerable<StoredItemRecord> snapshot)
    {
        var rows = snapshot.Where(x => x.ItemId != 0 && x.Quantity > 0).ToArray();
        var key = new SnapshotKey(ownerKey, kind, storageKey);
        lock (gate)
        {
            if (kind == ItemStorageKind.FreeCompanyChest && rows.Length > 0 &&
                !IsKnownFreeCompanyName(rows[0].OwnerName))
            {
                var knownName = snapshots.Where(x => x.Key.Kind == kind && x.Key.OwnerKey == ownerKey)
                    .SelectMany(x => x.Value)
                    .Where(x => IsKnownFreeCompanyName(x.OwnerName))
                    .OrderByDescending(x => x.ScannedAtUtc)
                    .FirstOrDefault()?.OwnerName;
                if (knownName is not null)
                    foreach (var row in rows) row.OwnerName = knownName;
            }
            if (snapshots.TryGetValue(key, out var previous) && SameContents(previous, rows)) return;
            snapshots[key] = rows;
            indexesDirty = true;
            Interlocked.Increment(ref revision);
            writes.Writer.TryWrite(new SnapshotWrite(key, rows));
        }
    }

    internal IReadOnlyList<StoredItemRecord> Search(string query)
    {
        var normalized = query.Trim();
        lock (gate)
        {
            if (indexesDirty) RebuildIndexesUnsafe();
            if (uint.TryParse(normalized, out var itemId))
                return byItemId.TryGetValue(itemId, out var rows) ? rows : Array.Empty<StoredItemRecord>();
            if (normalized.Length == 0) return allRows;
            return allRows.Where(x => x.ItemName.Contains(normalized,
                StringComparison.CurrentCultureIgnoreCase)).ToArray();
        }
    }

    internal IReadOnlyList<StoredItemRecord> GetAll()
    {
        lock (gate)
        {
            if (indexesDirty) RebuildIndexesUnsafe();
            return allRows;
        }
    }

    private async Task WriterLoopAsync()
    {
        // Keep failed writes ahead of new scans, even when reopening SQLite.
        var pending = new Dictionary<SnapshotKey, SnapshotWrite>();
        var token = cancellation.Token;
        var retryMs = 500;
        try
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var connection = OpenConnection();
                    long? dataVersion = null;
                    using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
                    do
                    {
                        while (writes.Reader.TryRead(out var write)) pending[write.Key] = write;
                        if (pending.Count > 0)
                        {
                            PersistBatch(connection, pending.Values);
                            pending.Clear();
                        }
                        if (writes.Reader.Completion.IsCompleted) return;
                        if (!writes.Reader.TryPeek(out _))
                        {
                            var currentVersion = ReadDataVersion(connection);
                            if (currentVersion != dataVersion)
                            {
                                var expectedRevision = Revision;
                                if (TryReplaceCache(LoadAll(connection), expectedRevision))
                                    dataVersion = currentVersion;
                            }
                        }
                        retryMs = 500;
                    } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
                }
                catch (Exception exception) when (!token.IsCancellationRequested)
                {
                    Plugin.Log.Warning(exception, "アイテム管理DBの処理を再試行します。");
                    await Task.Delay(retryMs, token).ConfigureAwait(false);
                    retryMs = Math.Min(4000, retryMs * 2);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "アイテム管理DBの終了処理に失敗しました。");
        }
    }

    private SqliteConnection OpenConnection()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            // The writer owns one long-lived connection. Close bootstrap and writer
            // connections directly so a pool timer cannot close them after plugin unload.
            DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false,
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout=3000; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }

    }

    private static void InitializeSchema(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS inventory_items (
                owner_key TEXT NOT NULL, storage_kind INTEGER NOT NULL, storage_key TEXT NOT NULL,
                item_id INTEGER NOT NULL, is_hq INTEGER NOT NULL, item_name TEXT NOT NULL,
                quantity INTEGER NOT NULL, owner_name TEXT NOT NULL, world_name TEXT NOT NULL,
                storage_name TEXT NOT NULL, container_index INTEGER NOT NULL, scanned_at_utc TEXT NOT NULL,
                PRIMARY KEY (owner_key, storage_kind, storage_key, item_id, is_hq)
            );
            CREATE INDEX IF NOT EXISTS ix_inventory_item_id ON inventory_items(item_id);
            CREATE INDEX IF NOT EXISTS ix_inventory_item_name ON inventory_items(item_name);
            """;
        command.ExecuteNonQuery();
    }

    private void PersistBatch(SqliteConnection connection, IEnumerable<SnapshotWrite> batch)
    {
        using var transaction = connection.BeginTransaction();
        foreach (var write in batch)
        {
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM inventory_items WHERE owner_key=$owner AND storage_kind=$kind AND storage_key=$storage";
                delete.Parameters.AddWithValue("$owner", write.Key.OwnerKey);
                delete.Parameters.AddWithValue("$kind", (int)write.Key.Kind);
                delete.Parameters.AddWithValue("$storage", write.Key.StorageKey);
                delete.ExecuteNonQuery();
            }
            foreach (var row in write.Rows)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO inventory_items
                    (owner_key, storage_kind, storage_key, item_id, is_hq, item_name, quantity,
                     owner_name, world_name, storage_name, container_index, scanned_at_utc)
                    VALUES ($owner, $kind, $storage, $item, $hq, $name, $quantity,
                            $ownerName, $world, $storageName, $container, $scanned)
                    """;
                AddRowParameters(insert, row, write.Key);
                insert.ExecuteNonQuery();
            }
        }
        transaction.Commit();
    }

    private static void AddRowParameters(SqliteCommand command, StoredItemRecord row, SnapshotKey key)
    {
        command.Parameters.AddWithValue("$owner", key.OwnerKey);
        command.Parameters.AddWithValue("$kind", (int)key.Kind);
        command.Parameters.AddWithValue("$storage", key.StorageKey);
        command.Parameters.AddWithValue("$item", (long)row.ItemId);
        command.Parameters.AddWithValue("$hq", row.IsHq ? 1 : 0);
        command.Parameters.AddWithValue("$name", row.ItemName);
        command.Parameters.AddWithValue("$quantity", row.Quantity);
        command.Parameters.AddWithValue("$ownerName", row.OwnerName);
        command.Parameters.AddWithValue("$world", row.WorldName);
        command.Parameters.AddWithValue("$storageName", row.StorageName);
        command.Parameters.AddWithValue("$container", row.ContainerIndex);
        command.Parameters.AddWithValue("$scanned", row.ScannedAtUtc.ToString("O", CultureInfo.InvariantCulture));
    }

    private static List<StoredItemRecord> LoadAll(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT owner_key, storage_kind, storage_key, item_id, is_hq, item_name, quantity,
                   owner_name, world_name, storage_name, container_index, scanned_at_utc FROM inventory_items
            """;
        using var reader = command.ExecuteReader();
        var rows = new List<StoredItemRecord>();
        while (reader.Read())
        {
            var ownerKey = reader.GetString(0);
            var kind = (ItemStorageKind)reader.GetInt32(1);
            var storageKey = reader.GetString(2);
            var itemId = checked((uint)reader.GetInt64(3));
            var isHq = reader.GetInt32(4) != 0;
            rows.Add(new StoredItemRecord
            {
                Id = $"{ownerKey}:{(int)kind}:{storageKey}:{itemId}:{isHq}",
                OwnerKey = ownerKey, StorageKind = kind, StorageKey = storageKey,
                ItemId = itemId, IsHq = isHq, ItemName = reader.GetString(5), Quantity = reader.GetInt32(6),
                OwnerName = reader.GetString(7), WorldName = reader.GetString(8), StorageName = reader.GetString(9),
                ContainerIndex = reader.GetInt32(10),
                ScannedAtUtc = DateTime.Parse(reader.GetString(11), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind),
            });
        }
        return rows;
    }

    private void ReplaceCache(IEnumerable<StoredItemRecord> rows)
    {
        var grouped = rows.GroupBy(x => new SnapshotKey(x.OwnerKey, x.StorageKind, x.StorageKey))
            .ToDictionary(x => x.Key, x => x.ToArray());
        lock (gate)
        {
            snapshots = grouped;
            RebuildIndexesUnsafe();
            Interlocked.Increment(ref revision);
        }
    }

    private bool TryReplaceCache(IEnumerable<StoredItemRecord> rows, long expectedRevision)
    {
        var grouped = rows.GroupBy(x => new SnapshotKey(x.OwnerKey, x.StorageKind, x.StorageKey))
            .ToDictionary(x => x.Key, x => x.ToArray());
        lock (gate)
        {
            if (revision != expectedRevision || writes.Reader.TryPeek(out _)) return false;
            snapshots = grouped;
            RebuildIndexesUnsafe();
            Interlocked.Increment(ref revision);
            return true;
        }
    }

    private void RebuildIndexesUnsafe()
    {
        allRows = snapshots.Values.SelectMany(x => x)
            .OrderBy(x => x.ItemName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.OwnerName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.StorageKind).ThenBy(x => x.StorageName).ToArray();
        byItemId = allRows.GroupBy(x => x.ItemId).ToDictionary(x => x.Key, x => x.ToArray());
        indexesDirty = false;
    }

    private void MigrateLegacyJson(SqliteConnection connection)
    {
        using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM inventory_items";
        if (Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture) != 0 ||
            !File.Exists(legacyJsonPath)) return;
        try
        {
            var rows = PluginJson.Deserialize<List<StoredItemRecord>>(File.ReadAllText(legacyJsonPath)) ?? new();
            var grouped = rows.GroupBy(x => new SnapshotKey(x.OwnerKey, x.StorageKind, x.StorageKey));
            PersistBatch(connection, grouped.Select(x => new SnapshotWrite(x.Key, x.ToArray())));
            File.Move(legacyJsonPath, legacyJsonPath + ".migrated", true);
        }
        catch (Exception exception)
        {
            Plugin.Log.Warning(exception, "旧アイテム管理JSONをSQLiteへ移行できませんでした。");
        }
    }

    private static long ReadDataVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA data_version";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal static bool IsKnownFreeCompanyName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name != "不明なFC" && name != "Unknown FC";

    private static bool SameContents(IReadOnlyCollection<StoredItemRecord> left,
        IReadOnlyCollection<StoredItemRecord> right)
    {
        if (left.Count != right.Count) return false;
        var expected = left.ToDictionary(x => (x.ItemId, x.IsHq), x => (x.Quantity, x.OwnerName));
        return right.All(x => expected.TryGetValue((x.ItemId, x.IsHq), out var row) &&
            row.Quantity == x.Quantity && row.OwnerName == x.OwnerName);
    }

    public void Dispose()
    {
        writes.Writer.TryComplete();
        if (!worker.Wait(TimeSpan.FromSeconds(3)))
        {
            Plugin.Log.Warning(new TimeoutException(), "アイテム管理DBの終了待ちがタイムアウトしました。未保存の変更が残っている可能性があります。");
            cancellation.Cancel();
            try { worker.Wait(TimeSpan.FromSeconds(1)); } catch { }
        }
        cancellation.Dispose();
    }

    private readonly record struct SnapshotKey(string OwnerKey, ItemStorageKind Kind, string StorageKey);
    private sealed record SnapshotWrite(SnapshotKey Key, StoredItemRecord[] Rows);
}
