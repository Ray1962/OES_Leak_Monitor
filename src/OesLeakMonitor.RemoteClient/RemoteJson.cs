using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OesLeakMonitor.RemoteClient;

/// <summary>
/// The one set of serializer options both ends use: camelCase names, enums as their names
/// (never their numbers), unknown fields ignored. The server and the client share this, so a
/// field cannot be spelt one way on the wire and read another way.
/// </summary>
public static class RemoteJson
{
    /// <summary>Format of every timestamp on the wire: ISO 8601 with milliseconds and offset.</summary>
    public const string TimeFormat = "yyyy-MM-dd'T'HH:mm:ss.fffzzz";

    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            // The default encoder escapes '+' and every non-ASCII character for safe embedding
            // in HTML. This JSON is never embedded in a page; a timestamp's offset and a
            // Chinese ratio name should read as themselves.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
