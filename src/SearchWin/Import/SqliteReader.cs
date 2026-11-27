using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace SearchWin.Import;

/// <summary>
/// A small reader for the SQLite files other browsers keep (Chrome's History, Firefox's places.sqlite), using
/// the copy of SQLite that ships with Windows (winsqlite3.dll), so the app carries no database library of its own.
/// A file is always copied first and read from the copy: the browser it belongs to may have it open.
/// </summary>
public sealed class SqliteReader : IDisposable
{
    private const string Dll = "winsqlite3.dll";
    private const int Ok = 0, Row = 100, OpenReadWrite = 2, OpenCreate = 4, OpenReadOnly = 1;
    private const int TypeNull = 5, TypeInteger = 1;

    [DllImport(Dll, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2(byte[] filename, out IntPtr db, int flags, IntPtr vfs);

    [DllImport(Dll, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(IntPtr db);

    [DllImport(Dll, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr stmt, IntPtr tail);

    [DllImport(Dll, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(IntPtr stmt);

    [DllImport(Dll, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport(Dll, EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_count(IntPtr stmt);

    [DllImport(Dll, EntryPoint = "sqlite3_column_type", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_type(IntPtr stmt, int column);

    [DllImport(Dll, EntryPoint = "sqlite3_column_int64", CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(IntPtr stmt, int column);

    [DllImport(Dll, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr sqlite3_column_text(IntPtr stmt, int column);

    [DllImport(Dll, EntryPoint = "sqlite3_column_bytes", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(IntPtr stmt, int column);

    [DllImport(Dll, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr error);

    private IntPtr _db;
    private readonly string? _scratch;

    private SqliteReader(IntPtr db, string? scratch)
    {
        _db = db;
        _scratch = scratch;
    }

    private static byte[] Z(string text) => Encoding.UTF8.GetBytes(text + "\0");

    /// <summary>Opens a copy of <paramref name="path"/> for reading, or null when it is missing or cannot be read.</summary>
    public static SqliteReader? OpenCopy(string path)
    {
        if (!File.Exists(path)) return null;
        var scratch = Path.Combine(Path.GetTempPath(), "SearchWin-import-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var from = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var to = new FileStream(scratch, FileMode.CreateNew, FileAccess.Write))
                from.CopyTo(to);
            // A write-ahead log that has not been folded in yet holds the newest rows.
            foreach (var extra in new[] { "-wal", "-shm" })
            {
                if (!File.Exists(path + extra)) continue;
                using var f = new FileStream(path + extra, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var t = new FileStream(scratch + extra, FileMode.CreateNew, FileAccess.Write);
                f.CopyTo(t);
            }
            if (sqlite3_open_v2(Z(scratch), out var db, OpenReadWrite, IntPtr.Zero) != Ok)
            {
                Cleanup(scratch);
                return null;
            }
            return new SqliteReader(db, scratch);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            Cleanup(scratch);
            return null;
        }
    }

    /// <summary>Makes a new database file (for tests and for the importers' own checks).</summary>
    public static SqliteReader Create(string path)
    {
        if (sqlite3_open_v2(Z(path), out var db, OpenReadWrite | OpenCreate, IntPtr.Zero) != Ok)
            throw new IOException("Could not create the database.");
        return new SqliteReader(db, null);
    }

    public void Execute(string sql)
    {
        if (sqlite3_exec(_db, Z(sql), IntPtr.Zero, IntPtr.Zero, out _) != Ok)
            throw new InvalidOperationException("The statement failed.");
    }

    /// <summary>Every row of a query, columns as long, string or null.</summary>
    public IEnumerable<object?[]> Query(string sql)
    {
        var bytes = Z(sql);
        if (sqlite3_prepare_v2(_db, bytes, bytes.Length, out var stmt, IntPtr.Zero) != Ok)
            yield break;
        try
        {
            var columns = sqlite3_column_count(stmt);
            while (sqlite3_step(stmt) == Row)
            {
                var row = new object?[columns];
                for (var i = 0; i < columns; i++)
                {
                    var type = sqlite3_column_type(stmt, i);
                    if (type == TypeNull) row[i] = null;
                    else if (type == TypeInteger) row[i] = sqlite3_column_int64(stmt, i);
                    else
                    {
                        var ptr = sqlite3_column_text(stmt, i);
                        row[i] = ptr == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(ptr, sqlite3_column_bytes(stmt, i));
                    }
                }
                yield return row;
            }
        }
        finally
        {
            sqlite3_finalize(stmt);
        }
    }

    public void Dispose()
    {
        if (_db != IntPtr.Zero)
        {
            sqlite3_close_v2(_db);
            _db = IntPtr.Zero;
        }
        if (_scratch is not null) Cleanup(_scratch);
    }

    private static void Cleanup(string scratch)
    {
        foreach (var f in new[] { scratch, scratch + "-wal", scratch + "-shm" })
        {
            try { if (File.Exists(f)) File.Delete(f); } catch { }
        }
    }
}
