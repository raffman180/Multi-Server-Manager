using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Esm.Core;

/// <summary>Updates individual INI or Java properties without rewriting unrelated content.</summary>
public static class GameConfig
{
    static readonly Regex Property = new(@"^\s*((?:\\.|[^\s:=\\])+)(?:\s*[:=]\s*|\s+|$)(.*)$");

    /// <summary>Reads one settings field from its file text (INI, Java properties or a JSON number file).</summary>
    public static string? ReadField(GameField field, string text) =>
        field.IsJson ? ReadJson(text, field.Key) : Read(text, field.Section, field.Key);

    /// <summary>Writes one settings field into its file text, keeping everything else as it is.</summary>
    public static string SetField(GameField field, string text, string value) =>
        field.IsJson ? SetJson(text, field.Key, value) : Set(text, field.Section, field.Key, value);

    static Regex JsonValue(string key) => new("(\"" + Regex.Escape(key) + "\"\\s*:\\s*)(-?\\d+(?:\\.\\d+)?(?:[eE][-+]?\\d+)?)");

    /// <summary>First numeric value of a key in a JSON file (Soulmask keeps the same key in several presets).</summary>
    public static string? ReadJson(string text, string key)
    {
        var match = JsonValue(key).Match(text);
        if (!match.Success) return null;
        var raw = match.Groups[2].Value;
        // Unreal writes floats with full precision (0.699999988…); show them the way people type them.
        return raw.Contains('.') || raw.Contains('e') || raw.Contains('E')
            ? double.Parse(raw, CultureInfo.InvariantCulture).ToString("0.######", CultureInfo.InvariantCulture) : raw;
    }

    /// <summary>Sets every occurrence of a numeric key (all presets of the file) and keeps the formatting.</summary>
    public static string SetJson(string text, string key, string value)
    {
        if (!double.TryParse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            throw new ArgumentException($"{key}: expected a number.");
        var regex = JsonValue(key);
        if (!regex.IsMatch(text)) throw new InvalidOperationException($"{key} is missing from the file. Start the server once so it writes its settings file.");
        var result = regex.Replace(text, m => m.Groups[1].Value + value);
        using (System.Text.Json.JsonDocument.Parse(result)) { }
        return result;
    }

    public static string? Read(string text, string? section, string key) =>
        Entries(text, section).Where(e => KeyEquals(e.Key, key, section)).Select(e => e.Value).LastOrDefault();

    public static string Set(string text, string? section, string key, string value)
    {
        if (value.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new ArgumentException("Expected a single-line value.");
        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None).ToList();
        var eol = text.Contains("\r\n") || !text.Contains('\n') ? "\r\n" : "\n";
        var line = section is null ? key + "=" + Escape(value) : key + "=" + value;
        var entries = Entries(text, section).Where(e => KeyEquals(e.Key, key, section)).ToArray();
        if (entries.Length > 0)
        {
            // The final occurrence is authoritative for scalar values.
            var last = entries[^1];
            lines.RemoveRange(last.Start, last.Length);
            lines.Insert(last.Start, line);
        }
        else
        {
            if (lines.Count > 0 && lines[^1] == "") lines.RemoveAt(lines.Count - 1);
            var index = lines.Count;
            if (section is not null)
            {
                var header = lines.FindLastIndex(l => string.Equals(l.Trim(), "[" + section + "]", StringComparison.OrdinalIgnoreCase));
                if (header >= 0)
                {
                    index = lines.FindIndex(header + 1, l => l.TrimStart().StartsWith('['));
                    if (index < 0) index = lines.Count;
                }
                else
                {
                    if (lines.Count > 0 && lines[^1].Length > 0) lines.Add("");
                    lines.Add("[" + section + "]");
                    index = lines.Count;
                }
            }
            lines.Insert(index, line);
            lines.Add("");
        }
        return string.Join(eol, lines);
    }

    public static void WriteAtomic(string path, string text, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, text, new UTF8Encoding(path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)));
            File.Move(temp, path, overwrite: overwrite);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    public static string ReadDocument(string path)
    {
        if (!File.Exists(path)) return "";
        if (!path.EndsWith(".properties", StringComparison.OrdinalIgnoreCase) && !path.EndsWith("eula.txt", StringComparison.OrdinalIgnoreCase))
            return File.ReadAllText(path);
        var bytes = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            return string.Concat(Encoding.Latin1.GetString(bytes).Select(c => c > 127 ? $"\\u{(int)c:x4}" : c.ToString()));
        }
    }

    static bool KeyEquals(string a, string b, string? section) =>
        a.Equals(b, section is null ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    static IEnumerable<(int Start, int Length, string Key, string Value)> Entries(string text, string? section)
    {
        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        string? group = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimStart();
            if (line.Length == 0 || line[0] is '#' or ';' or '!') continue;
            if (section is not null)
            {
                var clean = line.TrimEnd();
                if (clean.StartsWith('[') && clean.EndsWith(']')) group = clean[1..^1];
                else if (section.Equals(group, StringComparison.OrdinalIgnoreCase) && line.IndexOf('=') is var j && j > 0)
                    yield return (i, 1, line[..j].TrimEnd(), line[(j + 1)..].Trim());
                continue;
            }

            var start = i;
            while (i + 1 < lines.Length && line.Length > 0 && (line.Length - line.TrimEnd('\\').Length) % 2 == 1)
                line = line[..^1] + lines[++i].TrimStart(' ', '\t', '\f');
            var match = Property.Match(line);
            if (match.Success) yield return (start, i - start + 1, Unescape(match.Groups[1].Value), Unescape(match.Groups[2].Value));
        }
    }

    static string Escape(string value)
    {
        var result = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\' || c == ' ' && i == 0) result.Append('\\').Append(c);
            else if (c is < ' ' or > '~') result.Append($"\\u{(int)c:x4}");
            else result.Append(c);
        }
        return result.ToString();
    }

    static string Unescape(string value) => Regex.Replace(value, @"\\(?:u[0-9a-fA-F]{4}|.)", match =>
    {
        var s = match.Value;
        if (s.Length == 6) return ((char)int.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
        return s[1] switch { 'n' => "\n", 'r' => "\r", 't' => "\t", 'f' => "\f", var c => c.ToString() };
    });
}

