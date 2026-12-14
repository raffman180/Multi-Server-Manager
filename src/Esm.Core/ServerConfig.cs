using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Esm.Core;

/// <summary>Turns manager settings into enshrouded_server.json and back.</summary>
public static class ServerConfig
{
    /// <summary>Merges the settings into the existing server JSON. Unknown keys (and bannedAccounts) are kept.</summary>
    public static JsonObject Build(ManagerSettings s, JsonObject? existing)
    {
        var data = existing is null ? new JsonObject() : (JsonObject)existing.DeepClone();
        data.TryAdd("saveDirectory", "./savegame");
        data.TryAdd("logDirectory", "./logs");
        data["name"] = s.FinalServerName;
        data["ip"] = string.IsNullOrWhiteSpace(s.BindIP) ? "0.0.0.0" : s.BindIP.Trim();
        data["queryPort"] = s.QueryPort is > 0 and < 65536 ? s.QueryPort : GameData.DefaultQueryPort;
        data["slotCount"] = Math.Clamp(s.MaxPlayers, 1, GameData.MaxSlots);
        data["enableVoiceChat"] = s.EnableVoiceChat;
        data["voiceChatMode"] = s.VoiceChatMode;
        data["enableTextChat"] = s.EnableTextChat;
        data["tags"] = new JsonArray(s.Tags.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
        data["gameSettingsPreset"] = s.GamePreset;
        data["gameSettings"] = s.GameSettings.DeepClone();
        data["userGroups"] = s.UserGroups.DeepClone();
        data.TryAdd("bannedAccounts", new JsonArray());
        data.Remove("password"); // old single-password field is ignored by the game
        return data;
    }

    public static JsonObject Write(ManagerSettings s)
    {
        var path = s.ServerJsonPath;
        var data = Build(s, JsonFiles.TryRead(path));
        JsonFiles.WriteAtomic(path, data);
        return data;
    }

    /// <summary>Takes over values from enshrouded_server.json (e.g. after the server rewrote it).</summary>
    public static void Import(ManagerSettings s, JsonObject data)
    {
        if (data.ContainsKey("name"))
            s.ServerName = JsonFiles.GetString(data, "name", s.ServerName).Replace(GameData.Watermark, "").Trim();
        if (data.ContainsKey("slotCount")) s.MaxPlayers = Math.Clamp(JsonFiles.GetInt(data, "slotCount", s.MaxPlayers), 1, GameData.MaxSlots);
        if (data.ContainsKey("queryPort")) s.QueryPort = JsonFiles.GetInt(data, "queryPort", s.QueryPort);
        if (data.ContainsKey("ip")) s.BindIP = JsonFiles.GetString(data, "ip", s.BindIP);
        if (data.ContainsKey("enableVoiceChat")) s.EnableVoiceChat = JsonFiles.GetBool(data, "enableVoiceChat", s.EnableVoiceChat);
        if (data.ContainsKey("enableTextChat")) s.EnableTextChat = JsonFiles.GetBool(data, "enableTextChat", s.EnableTextChat);
        if (data.ContainsKey("voiceChatMode")) s.VoiceChatMode = JsonFiles.GetString(data, "voiceChatMode", s.VoiceChatMode);
        var preset = JsonFiles.GetString(data, "gameSettingsPreset", "");
        if (GameData.Presets.Contains(preset)) s.GamePreset = preset;
        if (data["tags"] is JsonArray tags)
            s.Tags = tags.Select(t => t is JsonValue v && v.TryGetValue<string>(out var str) ? str : "").Where(t => t.Length > 0).ToList();
        if (data["gameSettings"] is JsonObject gs && gs.Count > 0) s.GameSettings = (JsonObject)gs.DeepClone();
        if (data["userGroups"] is JsonArray ug && ug.Count > 0) s.UserGroups = (JsonArray)ug.DeepClone();
    }
}

/// <summary>Display and parsing of single gameSettings values.</summary>
public static class GameRules
{
    public enum Kind { Bool, Number, Duration, Choice }

    public static Kind KindOf(string key, JsonNode? value)
    {
        if (GameData.DurationKeys.Contains(key)) return Kind.Duration;
        if (value is JsonValue v)
        {
            switch (v.GetValueKind())
            {
                case JsonValueKind.True or JsonValueKind.False: return Kind.Bool;
                case JsonValueKind.Number: return Kind.Number;
            }
        }
        return Kind.Choice;
    }

    public static string FormatNumber(double v)
    {
        var r = Math.Round(v, 4);
        return r.ToString(r == Math.Floor(r) ? "0" : "0.####", CultureInfo.InvariantCulture);
    }

    /// <summary>Text for the UI: minutes for durations, plain numbers otherwise.</summary>
    public static string ToDisplay(string key, JsonNode? value)
    {
        var num = JsonFiles.GetNumber(value);
        return KindOf(key, value) switch
        {
            Kind.Duration => num is { } d ? FormatNumber(d / GameData.NanosPerMinute) : "",
            Kind.Number => num is { } n ? FormatNumber(n) : "",
            Kind.Bool => value is JsonValue v && v.TryGetValue<bool>(out var b) && b ? "true" : "false",
            _ => value is JsonValue s && s.TryGetValue<string>(out var str) ? str : value?.ToJsonString() ?? "",
        };
    }

    public static bool TryParseNumber(string? text, out double value) =>
        double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && !double.IsNaN(value) && !double.IsInfinity(value);

    public static double Clamp(string key, double v) =>
        GameData.Ranges.TryGetValue(key, out var r) ? Math.Clamp(v, r.Min, r.Max) : v;

    /// <summary>Parses UI text into the JSON value the server expects (clamped to the official range).</summary>
    public static bool TryParse(string key, string? text, Kind kind, out JsonNode? value)
    {
        value = null;
        switch (kind)
        {
            case Kind.Duration:
                if (!TryParseNumber(text, out var minutes)) return false;
                value = JsonValue.Create((long)Math.Round(Clamp(key, minutes) * GameData.NanosPerMinute));
                return true;
            case Kind.Number:
                if (!TryParseNumber(text, out var n)) return false;
                n = Clamp(key, n);
                value = n == Math.Floor(n) && Math.Abs(n) < int.MaxValue ? JsonValue.Create((int)n) : JsonValue.Create(n);
                return true;
            case Kind.Bool:
                value = JsonValue.Create(string.Equals(text?.Trim(), "true", StringComparison.OrdinalIgnoreCase));
                return true;
            default:
                var s = (text ?? "").Trim();
                if (s.Length == 0) return false;
                value = JsonValue.Create(s);
                return true;
        }
    }

    /// <summary>"×1.5" / "−25 %" style readout against the default value; empty when equal or not numeric.</summary>
    public static string DeviationFromDefault(string key, JsonNode? value)
    {
        var def = GameData.DefaultGameSettings()[key];
        var a = JsonFiles.GetNumber(value);
        var b = JsonFiles.GetNumber(def);
        if (a is null || b is null || Math.Abs(a.Value - b.Value) < 1e-9) return "";
        if (b.Value == 0) return (a.Value > 0 ? "+" : "") + FormatNumber(a.Value);
        var ratio = a.Value / b.Value;
        return "×" + FormatNumber(ratio);
    }
}
