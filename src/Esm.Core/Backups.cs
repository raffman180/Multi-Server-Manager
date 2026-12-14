using System.Globalization;
using System.IO.Compression;

namespace Esm.Core;

/// <summary>ZIP backups of the savegame folder (same file names as the Python manager).</summary>
public static class Backups
{
    public sealed record Entry(string Path, DateTime Time, long Bytes)
    {
        public string Name => System.IO.Path.GetFileName(Path);
        public bool IsSafety => Name.EndsWith("_prerestore.zip", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>True when <paramref name="path"/> is one of the backups in <paramref name="backupDir"/> (guards remote requests).</summary>
    public static bool Contains(string backupDir, string path)
    {
        if (string.IsNullOrWhiteSpace(backupDir) || string.IsNullOrWhiteSpace(path)) return false;
        try
        {
            var full = System.IO.Path.GetFullPath(path);
            return List(backupDir).Any(b => string.Equals(System.IO.Path.GetFullPath(b.Path), full, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    public static List<Entry> List(string backupDir)
    {
        if (string.IsNullOrEmpty(backupDir) || !Directory.Exists(backupDir)) return [];
        return new DirectoryInfo(backupDir)
            .EnumerateFiles("savegame_*.zip")
            .Select(f => new Entry(f.FullName, f.LastWriteTime, f.Length))
            .OrderByDescending(e => e.Time)
            .ToList();
    }

    /// <summary>Zips the savegame folder. Returns the zip path, or null when there is nothing to back up.</summary>
    public static string? Create(string savegameDir, string backupDir, string reason)
    {
        if (string.IsNullOrEmpty(savegameDir) || !Directory.Exists(savegameDir) || !Directory.EnumerateFileSystemEntries(savegameDir).Any())
            return null;
        Directory.CreateDirectory(backupDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var dst = System.IO.Path.Combine(backupDir, $"savegame_{stamp}_{reason}.zip");
        for (var n = 2; File.Exists(dst); n++)
            dst = System.IO.Path.Combine(backupDir, $"savegame_{stamp}_{reason}_{n}.zip");
        try
        {
            using var zip = ZipFile.Open(dst, ZipArchiveMode.Create);
            foreach (var file in Directory.EnumerateFiles(savegameDir, "*", SearchOption.AllDirectories))
            {
                var rel = System.IO.Path.GetRelativePath(savegameDir, file).Replace('\\', '/');
                for (var attempt = 0; ; attempt++) // the server may be writing right now
                {
                    try
                    {
                        using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var e = zip.CreateEntry(rel, CompressionLevel.Optimal);
                        e.LastWriteTime = File.GetLastWriteTime(file);
                        using var es = e.Open();
                        src.CopyTo(es);
                        break;
                    }
                    catch (IOException) when (attempt < 2)
                    {
                        Thread.Sleep(1000);
                    }
                }
            }
        }
        catch
        {
            try { File.Delete(dst); } catch { /* best effort */ }
            throw;
        }
        return dst;
    }

    /// <summary>Deletes backups beyond count and age. Safety backups made before a restore are never pruned.</summary>
    public static int Prune(string backupDir, int maxBackups, int maxDays)
    {
        var all = List(backupDir).Where(b => !b.IsSafety).ToList();
        var deleted = 0;
        var keep = new List<Entry>();
        foreach (var b in all)
        {
            if (maxDays > 0 && (DateTime.Now - b.Time).TotalDays > maxDays)
            {
                File.Delete(b.Path);
                deleted++;
            }
            else keep.Add(b);
        }
        keep.Sort((a, b) => a.Time.CompareTo(b.Time));
        while (maxBackups > 0 && keep.Count > maxBackups)
        {
            File.Delete(keep[0].Path);
            keep.RemoveAt(0);
            deleted++;
        }
        return deleted;
    }

    /// <summary>Replaces the savegame folder with the zip's content (extract to temp first, then swap).</summary>
    public static void Restore(string zipPath, string savegameDir)
    {
        var tmp = savegameDir.TrimEnd('\\', '/') + "_restore_tmp";
        if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
        ZipFile.ExtractToDirectory(zipPath, tmp);
        if (Directory.Exists(savegameDir)) Directory.Delete(savegameDir, true);
        Directory.Move(tmp, savegameDir);
    }
}
