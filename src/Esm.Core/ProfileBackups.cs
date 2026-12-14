using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Esm.Core;

public static class ProfileBackups
{
    public static string Storage(string managerFolder, GameProfile profile, string worldPath)
    {
        var worldId = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(worldPath.ToUpperInvariant())))[..16];
        return Path.Combine(managerFolder, "server_backups", profile.Id.ToString("N"), worldId);
    }

    public static string? Create(string world, string storage, string reason = "manual")
    {
        CheckWorld(world);
        if (Inside(world, storage) || Inside(storage, world))
            throw new InvalidOperationException("The backup folder and the world folder overlap.");
        return Backups.Create(world, storage, reason);
    }

    /// <summary>
    /// Backup while the server keeps running: files are copied with shared access, SQLite databases as consistent
    /// snapshots, lock and journal files are skipped. Returns the ZIP path, or null when the world folder is empty.
    /// </summary>
    public static string? CreateLive(string world, string storage, string reason)
    {
        CheckWorld(world);
        if (Inside(world, storage) || Inside(storage, world))
            throw new InvalidOperationException("The backup folder and the world folder overlap.");
        if (!Directory.Exists(world) || !Directory.EnumerateFileSystemEntries(world).Any()) return null;
        var stage = Path.Combine(storage, ".live-" + Guid.NewGuid().ToString("N"));
        try
        {
            foreach (var file in Directory.EnumerateFiles(world, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(file);
                if (SkipLive(name)) continue;
                var target = Path.Combine(stage, Path.GetRelativePath(world, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) && SqliteSnapshot.IsDatabase(file))
                    SqliteSnapshot.Copy(file, target, TimeSpan.FromSeconds(60));
                else
                    CopyShared(file, target);
            }
            return Backups.Create(stage, storage, reason);
        }
        finally
        {
            try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static bool SkipLive(string name) =>
        name.Equals("session.lock", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("-wal", StringComparison.OrdinalIgnoreCase) || name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith("-journal", StringComparison.OrdinalIgnoreCase);

    static void CopyShared(string source, string target)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                from.CopyTo(to);
                File.SetLastWriteTime(target, File.GetLastWriteTime(source));
                return;
            }
            catch (FileNotFoundException) { return; }   // the server removed a temporary file meanwhile
            catch (IOException) when (attempt < 3) { Thread.Sleep(500); }
        }
    }

    /// <summary>Deletes automatic backups beyond the limits; manual, pre-update and safety backups are kept.</summary>
    public static int PruneAutomatic(string storage, int keep, int keepDays)
    {
        var automatic = Backups.List(storage).Where(b => b.Name.Contains("_auto", StringComparison.OrdinalIgnoreCase)).ToList();
        var deleted = 0;
        foreach (var (entry, index) in automatic.Select((e, i) => (e, i)))
        {
            if (index < keep && (keepDays <= 0 || (DateTime.Now - entry.Time).TotalDays <= keepDays)) continue;
            try { File.Delete(entry.Path); deleted++; }
            catch (IOException) { }
        }
        return deleted;
    }

    public static void Restore(string world, string storage, string archive)
    {
        if (!Backups.Contains(storage, archive)) throw new ArgumentException("Select a backup of this world.");
        CheckWorld(world);

        var suffix = Guid.NewGuid().ToString("N");
        var stage = world + ".restore-" + suffix;
        var previous = world + ".previous-" + suffix;
        try
        {
            ZipFile.ExtractToDirectory(archive, stage);
            if (!Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories).Any())
                throw new IOException("The backup contains no files.");
            if (Directory.Exists(world))
            {
                Create(world, storage, "prerestore");
                Directory.Move(world, previous);
            }
            try { Directory.Move(stage, world); }
            catch
            {
                if (Directory.Exists(previous)) Directory.Move(previous, world);
                throw;
            }
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
        // The verified safety archive remains available even after the old folder is removed.
        try { if (Directory.Exists(previous)) Directory.Delete(previous, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void CheckWorld(string world)
    {
        for (var dir = new DirectoryInfo(world); dir is not null; dir = dir.Parent)
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Linked folder: {dir.FullName}");
        if (!Directory.Exists(world)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        // Enumerate each normal directory without descending into links, including links at the root.
        var directories = Directory.EnumerateDirectories(world, "*", options).Prepend(world);
        if (directories.Any(dir => Directory.EnumerateFileSystemEntries(dir, "*", new EnumerationOptions { AttributesToSkip = 0 })
            .Any(p => File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))))
            throw new IOException("The world folder contains a symbolic link.");
    }

    static bool Inside(string parent, string path)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar);
    }
}

