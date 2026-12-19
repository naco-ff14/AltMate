#pragma warning disable NoireLib_002 // Explicit wire/DPAPI JSON contract, not Dalamud configuration serialization.
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace AltMate.SyncContracts;

public sealed record SyncEnvelope(
    int SchemaVersion,
    Guid DeviceId,
    long Revision,
    Guid EventId,
    DateTimeOffset CapturedAt,
    IReadOnlyList<EntityChange> Changes);

public sealed record EntityChange(
    string EntityType,
    string EntityKey,
    DateTimeOffset ObservedAt,
    JsonElement Data);

public static class SyncContract
{
    // Both the plugin and the exporter must agree on the exact envelope keys and JSON syntax.
    public static JsonDocument? TryParseSharedDocument(string text)
    {
        JsonDocument document;
        try { document = JsonDocument.Parse(text); }
        catch (JsonException) { return null; }
        var root = document.RootElement;
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("Revision", out var revision) && revision.ValueKind == JsonValueKind.Number &&
            revision.TryGetInt64(out _) && root.TryGetProperty("Configuration", out var settings) &&
            settings.ValueKind == JsonValueKind.Object)
            return document;

        document.Dispose();
        return null;
    }

    public const int CurrentSchemaVersion = 1;
    public static readonly TimeSpan MinimumSyncInterval = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan HistoryRetention = TimeSpan.FromDays(90);
}
