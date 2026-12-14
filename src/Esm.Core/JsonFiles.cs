using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>Reading and writing JSON the way the Python manager and the server do (4 spaces, no \u escapes).</summary>
public static class JsonFiles
{
    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        IndentSize = 4,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly JsonDocumentOptions ReadOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Reads a JSON object; null if the file is missing or not a JSON object.</summary>
    public static JsonObject? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var text = File.ReadAllText(path); // detects and strips a UTF-8 BOM
            return JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static JsonObject Parse(string text) =>
        JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject
        ?? throw new JsonException("The top level must be a JSON object { ... }.");

    public static string Serialize(JsonNode node) => node.ToJsonString(WriteOptions);

    /// <summary>Writes atomically: never leaves a half-written file behind.</summary>
    public static void WriteAtomic(string path, JsonNode node)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(node)); // UTF-8 without BOM
        File.Move(tmp, path, overwrite: true);
    }

    // ---- tolerant getters: the Python manager stored some numbers as strings ----

    public static string GetString(JsonObject o, string key, string fallback)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is null) return fallback;
        return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString().Trim('"');
    }

    public static int GetInt(JsonObject o, string key, int fallback)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v) return fallback;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        if (v.TryGetValue<string>(out var s) && int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) return i;
        return fallback;
    }

    public static bool GetBool(JsonObject o, string key, bool fallback)
    {
        if (!o.TryGetPropertyValue(key, out var n) || n is not JsonValue v) return fallback;
        if (v.TryGetValue<bool>(out var b)) return b;
        if (v.TryGetValue<string>(out var s)) return s.Trim().ToLowerInvariant() is "true" or "1" or "yes";
        if (v.TryGetValue<int>(out var i)) return i != 0;
        return fallback;
    }

    /// <summary>A number from a JSON value (int, long or double), or null.</summary>
    public static double? GetNumber(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.GetValueKind() != JsonValueKind.Number) return null;
        // values parsed from text convert freely; values created in code only as their own CLR type
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<decimal>(out var m)) return (double)m;
        return null;
    }
}
