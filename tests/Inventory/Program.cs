using AltMate;
using Microsoft.Data.Sqlite;

var directory = Directory.CreateTempSubdirectory();
try
{
    var path = Path.Combine(directory.FullName, "inventory.sqlite");
    using var db = new ItemInventoryDatabase(path, Path.Combine(directory.FullName, "legacy.json"));
    using var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
    conn.Open();
    using var cmd = conn.CreateCommand();
    void Record(int qty) => db.ReplaceSnapshot("owner", ItemStorageKind.Inventory, "bag",
        [new StoredItemRecord { OwnerKey = "owner", StorageKey = "bag", ItemId = 1, Quantity = qty, ScannedAtUtc = DateTime.UtcNow }]);
    cmd.CommandText = "CREATE TRIGGER fail BEFORE INSERT ON inventory_items BEGIN SELECT RAISE(ABORT,'simulated failure'); END;";
    cmd.ExecuteNonQuery();
    var injected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Plugin.Log.Inject = () =>
    {
        cmd.CommandText = "DROP TRIGGER fail";
        cmd.ExecuteNonQuery();
        Record(9);
        injected.SetResult();
    };
    Record(3);
    await injected.Task.WaitAsync(TimeSpan.FromSeconds(10));
    cmd.CommandText = "SELECT quantity FROM inventory_items";
    for (var i = 0; i < 100 && cmd.ExecuteScalar() == null; i++) await Task.Delay(50);
    if (Convert.ToInt32(cmd.ExecuteScalar()) != 9 || db.Search("1").Single().Quantity != 9)
        throw new Exception("Retry replaced a newer inventory scan");
    Console.WriteLine("PASS SQLite retry preserves newer scan");
}
finally { directory.Delete(true); }

internal static class Plugin
{
    internal static class Log
    {
        internal static Action? Inject;
        internal static void Warning(Exception error, string message)
        {
            if (error is SqliteException { SqliteErrorCode: 19 })
                Interlocked.Exchange(ref Inject, null)?.Invoke();
            else Console.Error.WriteLine(error);
        }
    }
}
