using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace AltMate;

internal static class PluginJson
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    // Isolate plugin data from host defaults. Never interpret $type or $ref in user data.
    private static JsonSerializer Create() => new()
    {
        MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
        TypeNameHandling = TypeNameHandling.None,
        ObjectCreationHandling = ObjectCreationHandling.Replace,
        DateParseHandling = DateParseHandling.None,
        CheckAdditionalContent = true,
        MaxDepth = 64,
    };

    internal static string Serialize(object? value, bool indented = false)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using var writer = new JsonTextWriter(text) { Formatting = indented ? Formatting.Indented : Formatting.None };
        Create().Serialize(writer, value);
        return text.ToString();
    }

    internal static byte[] SerializeToUtf8Bytes(object value) => Utf8.GetBytes(Serialize(value));

    internal static T? Deserialize<T>(byte[] bytes) => Deserialize<T>(Utf8.GetString(bytes));

    internal static T? Deserialize<T>(string text)
    {
        using var input = new StringReader(text);
        using var reader = new JsonTextReader(input);
        return Create().Deserialize<T>(reader);
    }
}
