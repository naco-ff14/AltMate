using AltMate;
using System.Text.Json;

internal static class JsonCompatibilityRegression
{
    internal static void Run()
    {
        foreach (var invalid in new[]
        {
            """{"Revision":1,"Configuration":{},}""",
            """{"Revision":"1","Configuration":{}}""",
            """{"Revision":1,"configuration":{}}""",
        })
        {
            using var parsed = AltMate.SyncContracts.SyncContract.TryParseSharedDocument(invalid);
            if (parsed != null) throw new Exception("Accepted incompatible shared data");
        }
        var packet = new LinkedCharacterState
        {
            Protocol = 2, ContentId = ulong.MaxValue, CharacterName = "試験用🌙",
            X = -1.25f, Y = 0.001f, Z = 900, AutoFollow = true,
            BmrAiOperation = Guid.NewGuid(), ReceivedAtUtc = DateTime.UtcNow,
            BossModRole = BossModCombatRole.MovementOnly, BmrAiEnabled = null,
        };
        var legacy = JsonSerializer.SerializeToUtf8Bytes(packet);
        var received = PluginJson.Deserialize<LinkedCharacterState>(legacy)!;
        var returned = JsonSerializer.Deserialize<LinkedCharacterState>(PluginJson.SerializeToUtf8Bytes(received));
        if (!legacy.SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(returned)))
            throw new Exception("Linked character state changed in transit");

        const string oldSettings = """{"ExchangeItemId":12,"OrangeExchangeItemId":42}""";
        var migrated = PluginJson.Deserialize<CustomDeliverySettings>(oldSettings)!;
        if (migrated.ResolveExchangeItemId(true) != 12 || migrated.ResolveExchangeItemId(false) != 42)
            throw new Exception("Legacy exchange fallback replaced the preferred currency item");
        var settings = new Configuration { CustomDeliverySettings = migrated };
        var instant = new DateTimeOffset(2026, 2, 4, 1, 2, 3, TimeSpan.FromHours(9));
        settings.SubmarineCycleSupplySnapshots[ulong.MaxValue] = new(150, 170, instant);
        var copy = PluginJson.Deserialize<Configuration>(JsonSerializer.Serialize(settings))!;
        var restored = JsonSerializer.Deserialize<Configuration>(PluginJson.Serialize(copy))!;
        if (!restored.SubmarineCycleSupplySnapshots[ulong.MaxValue].ObservedAtUtc.EqualsExact(instant) ||
            restored.CustomDeliverySettings.ResolveExchangeItemId(true) != 12)
            throw new Exception("Configuration changed during JSON round trip");
        Console.WriteLine("PASS: bidirectional link JSON, legacy exchange fallback and timestamp offsets.");
    }
}
