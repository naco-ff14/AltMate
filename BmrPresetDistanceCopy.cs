#pragma warning disable NoireLib_002 // BMR's own JSON IPC format, not Dalamud configuration serialization.
using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AltMate;

internal readonly record struct BmrPresetDistanceCopy(string Name, string Json, string Range)
{
    internal const string RangeModule = "BossMod.Autorotation.MiscAI.StayCloseToTarget";
    internal const string NamePrefix = "AltMate Cap ";

    internal static BmrPresetDistanceCopy? Build(string sourceName, string json, BmrDistanceProfile profile)
    {
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.StartsWith(NamePrefix, StringComparison.Ordinal) ||
            !float.IsFinite(profile.Distance))
            return null;

        // BMR's numeric options are weak maximum-range goals. Its separate OnHitbox
        // option is a donut, so do not substitute it for requests below the numeric minimum.
        var cap = MathF.Round(Math.Clamp(profile.Distance, 1.1f, 30f), 1)
            .ToString("0.#", CultureInfo.InvariantCulture);
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root ||
                !string.Equals(root["Name"]?.GetValue<string>(), sourceName, StringComparison.Ordinal) ||
                root["Modules"] is not JsonObject modules ||
                modules.Any(entry => entry.Value is not JsonArray entries || entries.Any(setting =>
                    setting is not JsonObject track || track["Track"]?.GetValue<string>() is not { Length: > 0 })))
                return null;

            // Deterministic copy name, across clients. It does not even embed a player-chosen name.
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToJsonString())))[..12];
            var name = $"{NamePrefix}{profile.Role} {cap}y [{hash}]";
            root["Name"] = name;

            if (modules[RangeModule] is not JsonArray settings)
            {
                settings = new JsonArray();
                modules[RangeModule] = settings;
            }
            for (var i = settings.Count - 1; i >= 0; i--)
                if (settings[i]?["Track"]?.GetValue<string>() == "range")
                    settings.RemoveAt(i);
            settings.Add(new JsonObject { ["Track"] = "range", ["Option"] = cap });
            return new(name, root.ToJsonString(), cap);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    internal bool Matches(string? saved)
    {
        if (saved is null)
            return false;
        try { return JsonNode.DeepEquals(JsonNode.Parse(Json), JsonNode.Parse(saved)); }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }
}
