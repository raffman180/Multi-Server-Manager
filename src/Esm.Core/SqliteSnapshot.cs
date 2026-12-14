using System.Runtime.InteropServices;

namespace Esm.Core;

/// <summary>
/// Consistent copy of a SQLite database while a server keeps using it (Conan's game.db, Soulmask's world.db).
/// Uses the SQLite online backup API from Windows' own winsqlite3.dll, so no extra library ships with the app.
/// </summary>
internal static partial class SqliteSnapshot
{
    const int SQLITE_OK = 0, SQLITE_BUSY = 5, SQLITE_LOCKED = 6, SQLITE_DONE = 101;
    const int SQLITE_OPEN_READONLY = 0x1, SQLITE_OPEN_READWRITE = 0x2, SQLITE_OPEN_CREATE = 0x4;

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_open_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Open(string filename, out IntPtr db, int flags, IntPtr vfs);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_close_v2")]
    private static partial int Close(IntPtr db);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_busy_timeout")]
    private static partial int BusyTimeout(IntPtr db, int milliseconds);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_backup_init", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr BackupInit(IntPtr destination, string destinationName, IntPtr source, string sourceName);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_backup_step")]
    private static partial int BackupStep(IntPtr backup, int pages);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_backup_finish")]
    private static partial int BackupFinish(IntPtr backup);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_errcode")]
    private static partial int ErrorCode(IntPtr db);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_exec", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Exec(IntPtr db, string sql, IntPtr callback, IntPtr argument, IntPtr errorMessage);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_prepare_v2", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Prepare(IntPtr db, string sql, int bytes, out IntPtr statement, IntPtr tail);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_step")]
    private static partial int Step(IntPtr statement);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_column_int64")]
    private static partial long ColumnInt64(IntPtr statement, int column);

    [LibraryImport("winsqlite3", EntryPoint = "sqlite3_finalize")]
    private static partial int Finalize(IntPtr statement);

    public static bool IsDatabase(string path)
    {
        Span<byte> header = stackalloc byte[16];
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return stream.Read(header) == 16 && header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch (IOException) { return false; }
    }

    /// <summary>Copies <paramref name="source"/> to <paramref name="target"/> as one consistent snapshot.</summary>
    public static void Copy(string source, string target, TimeSpan timeout)
    {
        if (File.Exists(target)) File.Delete(target);
        var src = OpenDatabase(source, SQLITE_OPEN_READONLY);
        try
        {
            if (Open(target, out var dst, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero) != SQLITE_OK)
            {
                Close(dst);
                throw new IOException($"SQLite could not create {target}.");
            }
            try
            {
                var backup = BackupInit(dst, "main", src, "main");
                if (backup == IntPtr.Zero) throw new IOException($"SQLite backup of {Path.GetFileName(source)} failed ({ErrorCode(dst)}).");
                var end = DateTime.UtcNow + timeout;
                int rc;
                // Copy everything in one step; a busy server only delays us, it is never blocked by the snapshot.
                while ((rc = BackupStep(backup, -1)) is SQLITE_OK or SQLITE_BUSY or SQLITE_LOCKED && DateTime.UtcNow < end)
                    Thread.Sleep(250);
                var finish = BackupFinish(backup);
                if (rc != SQLITE_DONE)
                    throw new IOException(rc is SQLITE_BUSY or SQLITE_LOCKED
                        ? $"{Path.GetFileName(source)} stayed locked by the server."
                        : $"SQLite backup of {Path.GetFileName(source)} failed ({rc}).");
                if (finish != SQLITE_OK) throw new IOException($"SQLite backup of {Path.GetFileName(source)} failed ({finish}).");
            }
            finally { Close(dst); }
        }
        catch
        {
            try { File.Delete(target); } catch (IOException) { }
            throw;
        }
        finally { Close(src); }
    }

    /// <summary>Runs SQL on a database, creating it if needed (tests).</summary>
    internal static void Execute(string path, string sql)
    {
        if (Open(path, out var db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero) != SQLITE_OK)
        {
            Close(db);
            throw new IOException($"SQLite could not open {path}.");
        }
        try
        {
            var rc = Exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            if (rc != SQLITE_OK) throw new IOException($"SQLite error {rc}.");
        }
        finally { Close(db); }
    }

    /// <summary>First column of the first row as a number (tests).</summary>
    internal static long Scalar(string path, string sql)
    {
        var db = OpenDatabase(path, SQLITE_OPEN_READONLY);
        try
        {
            if (Prepare(db, sql, -1, out var statement, IntPtr.Zero) != SQLITE_OK) throw new IOException("SQLite prepare failed.");
            try { return Step(statement) == 100 /* SQLITE_ROW */ ? ColumnInt64(statement, 0) : throw new IOException("No row."); }
            finally { Finalize(statement); }
        }
        finally { Close(db); }
    }

    static IntPtr OpenDatabase(string path, int flags)
    {
        var rc = Open(path, out var db, flags, IntPtr.Zero);
        if (rc != SQLITE_OK)
        {
            Close(db);
            // A WAL database can need write access to its shared-memory file even for reading.
            if (flags == SQLITE_OPEN_READONLY) return OpenDatabase(path, SQLITE_OPEN_READWRITE);
            throw new IOException($"SQLite could not open {Path.GetFileName(path)} ({rc}).");
        }
        BusyTimeout(db, 2000);
        return db;
    }
}
