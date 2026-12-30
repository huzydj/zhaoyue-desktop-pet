using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Zhaoyue;

// Windows 10+ ships SQLite. Keep the wrapper limited to prepared, parameterized statements.
internal sealed class LiteMemoryDb : IDisposable
{
    const string Lib = "winsqlite3.dll";
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int sqlite3_open16(string path, out IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int sqlite3_prepare16_v2(IntPtr db, string sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int sqlite3_bind_text16(IntPtr stmt, int index, string value, int bytes, IntPtr destructor);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_column_count(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_column_text16(IntPtr stmt, int index);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close_v2(IntPtr db);

    IntPtr db;

    internal LiteMemoryDb(string path)
    {
        try { Check(sqlite3_open16(path, out db)); }
        catch { Dispose(); throw; }
    }

    void Check(int result)
    {
        if (result != 0)
            throw new IOException("本地记忆数据库操作失败 " + Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
    }

    internal List<string[]> Query(string sql, params object[] values)
    {
        ObjectDisposedException.ThrowIf(db == IntPtr.Zero, this);
        Check(sqlite3_prepare16_v2(db, sql, -1, out var stmt, IntPtr.Zero));
        try
        {
            for (int i = 0; i < values.Length; i++)
                Check(values[i] is string text
                    ? sqlite3_bind_text16(stmt, i + 1, text, text.Length * 2, new IntPtr(-1))
                    : sqlite3_bind_int64(stmt, i + 1, Convert.ToInt64(values[i])));

            List<string[]> rows = [];
            int status;
            while ((status = sqlite3_step(stmt)) == 100) // SQLITE_ROW
            {
                string[] row = new string[sqlite3_column_count(stmt)];
                for (int i = 0; i < row.Length; i++)
                    row[i] = Marshal.PtrToStringUni(sqlite3_column_text16(stmt, i)) ?? "";
                rows.Add(row);
            }
            if (status != 101) Check(status); // SQLITE_DONE
            return rows;
        }
        finally { sqlite3_finalize(stmt); }
    }

    public void Dispose()
    {
        if (db != IntPtr.Zero) sqlite3_close_v2(db);
        db = IntPtr.Zero;
    }
}
