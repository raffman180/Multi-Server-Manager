using System.Text;

namespace Esm.Core;

/// <summary>Reads the world summary that Dragonwilds keeps at the start of every .sav file (never the password).</summary>
public static class DragonwildsSaves
{
    public enum Difficulty { Normal = 0, Hard = 1, Creative = 2, Custom = 3 }

    public sealed record WorldInfo(string Slot, string Path, DateTime Modified, long Bytes, string? WorldName, Difficulty? Mode,
        bool? FriendlyFire, bool? HasPassword, bool? Crossplay, DateTime? SavedAt, string? GameVersion);

    public static List<WorldInfo> List(string saveFolder)
    {
        if (!Directory.Exists(saveFolder)) return [];
        return new DirectoryInfo(saveFolder).EnumerateFiles("*.sav")
            .Select(f => Read(f.FullName))
            .OrderByDescending(w => w.Modified)
            .ToList();
    }

    public static WorldInfo Read(string path)
    {
        var file = new FileInfo(path);
        var slot = System.IO.Path.GetFileNameWithoutExtension(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[(int)Math.Min(stream.Length, 64 * 1024)];
            stream.ReadExactly(head);
            var fields = Fields(head);
            if (fields is null) return new(slot, path, file.LastWriteTime, file.Length, null, null, null, null, null, null, null);
            string? Text(string key) => fields.TryGetValue(key, out var at) ? FString(head, at) : null;
            int? Int(string key) => fields.TryGetValue(key, out var at) && at + 4 <= head.Length ? BitConverter.ToInt32(head, at) : null;
            bool? Flag(string key) => fields.TryGetValue(key, out var at) && at < head.Length ? head[at] != 0 : null;
            DateTime? Saved = null;
            if (fields.TryGetValue("TimeOfSave", out var t) && t + 8 <= head.Length)
            {
                var ticks = BitConverter.ToInt64(head, t);
                if (ticks > DateTime.MinValue.Ticks && ticks < DateTime.MaxValue.Ticks)
                    Saved = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime();
            }
            var mode = Int("SurvivalDifficulty") is { } m && Enum.IsDefined(typeof(Difficulty), m) ? (Difficulty?)m : null;
            var password = Text("SessionPasswd");
            return new(slot, path, file.LastWriteTime, file.Length, Text("WorldName"), mode, Flag("FriendlyFire"),
                password is null ? null : password.Length > 0, Int("CrossplayEnabled") is { } c ? c != 0 : null, Saved, Text("LastSavedBy"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or EndOfStreamException)
        {
            return new(slot, path, file.LastWriteTime, file.Exists ? file.Length : 0, null, null, null, null, null, null, null);
        }
    }

    /// <summary>Field name → absolute offset of its value, from the CINF chunk.</summary>
    static Dictionary<string, int>? Fields(byte[] data)
    {
        var chunk = IndexOf(data, "CINF"u8);
        if (chunk < 0) return null;
        var p = chunk + 8;                       // tag + chunk length
        int U32() { var v = BitConverter.ToInt32(data, p); p += 4; return v; }
        var count = U32();
        if (count is < 1 or > 64) return null;
        var names = new string[count];
        for (var i = 0; i < count; i++)
        {
            var at = p;
            names[i] = FString(data, at) ?? "";
            p = at + 4 + Math.Abs(BitConverter.ToInt32(data, at)) * (BitConverter.ToInt32(data, at) < 0 ? 2 : 1);
        }
        if (U32() != count) return null;
        var offsets = new int[count];
        for (var i = 0; i < count; i++) offsets[i] = U32();
        var length = U32();
        var start = p;
        if (start + length > data.Length) return null;
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
            if (offsets[i] >= 0 && offsets[i] < length) result[names[i]] = start + offsets[i];
        return result;
    }

    static string? FString(byte[] data, int at)
    {
        if (at + 4 > data.Length) return null;
        var n = BitConverter.ToInt32(data, at);
        if (n == 0) return "";
        if (n > 0)
        {
            if (at + 4 + n > data.Length || n > 4096) return null;
            return Encoding.Latin1.GetString(data, at + 4, n).TrimEnd('\0');
        }
        var chars = -n;
        if (at + 4 + chars * 2 > data.Length || chars > 4096) return null;
        return Encoding.Unicode.GetString(data, at + 4, chars * 2).TrimEnd('\0');
    }

    static int IndexOf(byte[] data, ReadOnlySpan<byte> tag) => data.AsSpan().IndexOf(tag);

    /// <summary>Slot names Dragonwilds accepts as a file name (the server loads "Name.sav").</summary>
    public static bool ValidSlot(string name) =>
        name.Length is > 0 and <= 64 && name.Trim() == name && name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && !name.Contains('.');

    /// <summary>Copies a world from a game client into the server's save folder. Returns the slot name.</summary>
    public static string Import(string source, string saveFolder, bool overwrite)
    {
        var slot = System.IO.Path.GetFileNameWithoutExtension(source);
        if (!source.EndsWith(".sav", StringComparison.OrdinalIgnoreCase) || !ValidSlot(slot))
            throw new ArgumentException("Select a Dragonwilds world file (.sav).");
        if (Read(source).WorldName is null) throw new InvalidDataException("This file is not a Dragonwilds world save.");
        Directory.CreateDirectory(saveFolder);
        var target = System.IO.Path.Combine(saveFolder, slot + ".sav");
        if (string.Equals(System.IO.Path.GetFullPath(source), System.IO.Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            return slot;
        if (File.Exists(target) && !overwrite) throw new IOException($"A world named {slot} already exists.");
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temp);
            File.Move(temp, target, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return slot;
    }
}
