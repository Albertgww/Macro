using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using MacroPop.Core.Models;

namespace MacroPop.Storage;

public static class Json
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
            PropertyNameCaseInsensitive = true,
            // Keep emoji and accented text readable in the file instead of \uXXXX escapes.
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException("Empty JSON document.");

    public static string SerializeConfig(AppConfig cfg) => Serialize(cfg);

    public static AppConfig DeserializeConfig(string json)
    {
        var cfg = Deserialize<AppConfig>(json);
        cfg.Normalize();
        return cfg;
    }
}

/// <summary>Contents of a .macropop.json file: a set of macros, optionally with the profile they belong to.</summary>
public sealed class ExportBundle
{
    public const string FormatName = "macropop";

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    public Profile? Profile { get; set; }
    public List<Macro> Macros { get; set; } = new();
}
