using AltMate;
using System.Globalization;
using System.Text.Json.Nodes;

internal static class BmrPresetDistanceCopyRegression
{
    internal static void Run()
    {
        var cfg = new Configuration();
        var tank = BmrCombatDistance.ProfileForJob(cfg, 19)!.Value;
        var heal = BmrCombatDistance.ProfileForJob(cfg, 40)!.Value;
        var melee = BmrCombatDistance.ProfileForJob(cfg, 41)!.Value;
        var ranged = BmrCombatDistance.ProfileForJob(cfg, 38)!.Value;
        Check(tank == new BmrDistanceProfile("Tank", 1.5f) && heal == new BmrDistanceProfile("Healer", 6) &&
            melee == new BmrDistanceProfile("Melee", 2) && ranged == new BmrDistanceProfile("Ranged", 10),
            "the preset uses the same role values as the sliders");
        Check(BmrCombatDistance.ProfileForJob(cfg, 999) is null, "unknown job cannot apply");

        const string movement = "BossMod.Autorotation.MiscAI.NormalMovement";
        const string actions = "BossMod.Autorotation.ExampleRotation";
        var original = new JsonObject
        {
            ["Name"] = "Original",
            ["Modules"] = new JsonObject
            {
                [movement] = new JsonArray(new JsonObject { ["Track"] = "Destination", ["Option"] = "Pathfind" }),
                [actions] = new JsonArray(new JsonObject { ["Track"] = "burst", ["Option"] = "Automatic", ["Comment"] = "untouched" }),
            },
        };
        var before = original.ToJsonString();
        var rangedCopy = Make(before, ranged);
        var copied = JsonNode.Parse(rangedCopy.Json)!;
        Check(rangedCopy.Range == "10" && copied["Name"]!.GetValue<string>() == rangedCopy.Name,
            "BMR numeric options have no trailing zero");
        Check(copied["Modules"]![BmrPresetDistanceCopy.RangeModule]![0]!["Option"]!.GetValue<string>() == "10",
            "weak range option added to the clone");
        Check(JsonNode.DeepEquals(copied["Modules"]![movement], original["Modules"]![movement]) &&
            JsonNode.DeepEquals(copied["Modules"]![actions], original["Modules"]![actions]) &&
            original.ToJsonString() == before, "movement and rotation settings unchanged; original is not edited");
        Check(rangedCopy == Make(before, ranged) && rangedCopy.Name != Make(before, heal).Name,
            "stable copy names; separate roles");
        Check(!rangedCopy.Matches(before) && rangedCopy.Matches(rangedCopy.Json) &&
            !rangedCopy.Matches("{"), "verify only the new preset's actual contents");

        original["Modules"]![BmrPresetDistanceCopy.RangeModule] = new JsonArray(
            new JsonObject { ["Track"] = "range", ["Option"] = "OnHitbox" },
            new JsonObject { ["Track"] = "range", ["Option"] = "3", ["Mod"] = "Shift" });
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var smaller = Make(original.ToJsonString(), tank with { Distance = 0.5f });
            var tracks = JsonNode.Parse(smaller.Json)!["Modules"]![BmrPresetDistanceCopy.RangeModule]!.AsArray();
            Check(tracks.Count == 1 && tracks[0]!["Option"]!.GetValue<string>() == "1.1" && tracks[0]!["Mod"] is null,
                "minimum numeric preference only, no exclusion donut or stale modifiers");
        }
        finally { CultureInfo.CurrentCulture = culture; }

        Check(BmrPresetDistanceCopy.Build("Original", "not-json", tank) is null &&
            BmrPresetDistanceCopy.Build("Original", "{\"Name\":\"Original\",\"Modules\":{\"bad\":[{}]}}", tank) is null &&
            BmrPresetDistanceCopy.Build("Unknown", before, tank) is null &&
            BmrPresetDistanceCopy.Build(rangedCopy.Name, rangedCopy.Json, ranged) is null,
            "unknown, malformed, or already-generated inputs are not copied");
        Console.WriteLine("PASS: BMR role-range preset copy preserves original rotation and navigation; numeric maximum only.");
    }

    private static BmrPresetDistanceCopy Make(string original, BmrDistanceProfile role) =>
        BmrPresetDistanceCopy.Build("Original", original, role) ?? throw new InvalidOperationException("copy expected");

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
