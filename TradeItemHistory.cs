using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

namespace AltMate;

internal static class TradeItemHistory
{
    private static SqliteConnection Open()
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AltMate");
        Directory.CreateDirectory(folder);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "trade-item-history.db"),
            DefaultTimeout = 1
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE IF NOT EXISTS recent (sequence INTEGER PRIMARY KEY, item INTEGER NOT NULL UNIQUE)";
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    internal static void Remember(uint id)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR REPLACE INTO recent(item) VALUES ($id);
            DELETE FROM recent WHERE sequence IN
                (SELECT sequence FROM recent ORDER BY sequence DESC LIMIT -1 OFFSET 30);
            """;
        command.Parameters.AddWithValue("$id", (long)id);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    internal static List<uint> Read()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT item FROM recent ORDER BY sequence DESC LIMIT 30";
        using var reader = command.ExecuteReader();
        var ids = new List<uint>();
        while (reader.Read()) ids.Add((uint)reader.GetInt64(0));
        return ids;
    }
}
