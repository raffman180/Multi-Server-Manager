using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Esm.Core;

/// <summary>A Minecraft mod or plugin file. Disabled files end in ".jar.disabled" and are not loaded.</summary>
public sealed record ModFile(string Path, string FileName, bool Enabled, string Name, string? Version, string? ModId,
    long Bytes, DateTime Modified)
{
    /// <summary>File name as it is when enabled (without ".disabled").</summary>
    public string JarName => Enabled ? FileName : FileName[..^ModFiles.DisabledSuffix.Length];
}

/// <summary>Lists and changes the files in a Minecraft server's mods or plugins folder.</summary>
public static partial class ModFiles
{
    public const string DisabledSuffix = ".disabled";

    public static List<ModFile> List(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder)
            .Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".jar" + DisabledSuffix, StringComparison.OrdinalIgnoreCase))
            .Select(Read)
            .OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>Reads name, version and ID from the file's own metadata (Fabric, Quilt, NeoForge, Forge, Paper, Bukkit).</summary>
    public static ModFile Read(string path)
    {
        var info = new FileInfo(path);
        var fileName = info.Name;
        var enabled = !fileName.EndsWith(DisabledSuffix, StringComparison.OrdinalIgnoreCase);
        string? name = null, version = null, id = null;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            string? Entry(string entryName)
            {
                var entry = zip.GetEntry(entryName);
                if (entry is null || entry.Length > 1_000_000) return null;
                using var reader = new StreamReader(entry.Open());
                return reader.ReadToEnd();
            }

            if (Entry("fabric.mod.json") is { } fabric)
            {
                using var doc = JsonDocument.Parse(fabric, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
                name = Str(doc.RootElement, "name");
                version = Str(doc.RootElement, "version");
                id = Str(doc.RootElement, "id");
            }
            else if (Entry("quilt.mod.json") is { } quilt)
            {
                using var doc = JsonDocument.Parse(quilt);
                if (doc.RootElement.TryGetProperty("quilt_loader", out var loader))
                {
                    id = Str(loader, "id");
                    version = Str(loader, "version");
                    if (loader.TryGetProperty("metadata", out var meta)) name = Str(meta, "name");
                }
            }
            else if ((Entry("META-INF/neoforge.mods.toml") ?? Entry("META-INF/mods.toml")) is { } toml)
            {
                var block = toml.IndexOf("[[mods]]", StringComparison.Ordinal) is var at and >= 0 ? toml[at..] : toml;
                id = TomlValue(block, "modId");
                name = TomlValue(block, "displayName");
                version = TomlValue(block, "version");
                if (version is not null && version.Contains("${", StringComparison.Ordinal))
                    version = Entry("META-INF/MANIFEST.MF") is { } manifest ? ManifestValue(manifest, "Implementation-Version") : null;
            }
            else if ((Entry("paper-plugin.yml") ?? Entry("plugin.yml")) is { } yaml)
            {
                name = YamlValue(yaml, "name");
                version = YamlValue(yaml, "version");
                id = name;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException) { }

        var display = string.IsNullOrWhiteSpace(name)
            ? System.IO.Path.GetFileNameWithoutExtension(enabled ? fileName : fileName[..^DisabledSuffix.Length])
            : name.Trim();
        return new ModFile(path, fileName, enabled, display, string.IsNullOrWhiteSpace(version) ? null : version.Trim(), id,
            info.Exists ? info.Length : 0, info.Exists ? info.LastWriteTime : default);
    }

    /// <summary>Renames between ".jar" and ".jar.disabled". Returns the new path.</summary>
    public static string SetEnabled(ModFile mod, bool enabled)
    {
        if (mod.Enabled == enabled) return mod.Path;
        var folder = System.IO.Path.GetDirectoryName(mod.Path)!;
        var target = System.IO.Path.Combine(folder, enabled ? mod.JarName : mod.JarName + DisabledSuffix);
        if (File.Exists(target)) throw new IOException(Text.T($"Es gibt schon eine Datei {System.IO.Path.GetFileName(target)}.",
            $"A file named {System.IO.Path.GetFileName(target)} already exists."));
        File.Move(mod.Path, target);
        return target;
    }

    /// <summary>Copies a .jar into the folder. An existing file with the same name is never overwritten.</summary>
    public static string Add(string folder, string source)
    {
        if (!source.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(Text.T("Nur .jar-Dateien sind Minecraft-Mods oder -Plugins.", "Only .jar files are Minecraft mods or plugins."));
        Directory.CreateDirectory(folder);
        var target = System.IO.Path.Combine(folder, System.IO.Path.GetFileName(source));
        if (File.Exists(target) || File.Exists(target + DisabledSuffix))
            throw new IOException(Text.T($"{System.IO.Path.GetFileName(source)} ist schon installiert.", $"{System.IO.Path.GetFileName(source)} is already installed."));
        File.Copy(source, target);
        return target;
    }

    public static string Sha512(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA512.HashData(file));
    }

    static string? Str(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static string? TomlValue(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^\s*{Regex.Escape(key)}\s*=\s*(?:""([^""]*)""|'([^']*)')");
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
    }

    static string? YamlValue(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^{Regex.Escape(key)}\s*:\s*(.+?)\s*$");
        return m.Success ? m.Groups[1].Value.Trim('"', '\'') : null;
    }

    static string? ManifestValue(string text, string key)
    {
        var m = Regex.Match(text, $@"(?m)^{Regex.Escape(key)}:\s*(.+?)\s*$");
        return m.Success ? m.Groups[1].Value : null;
    }
}
