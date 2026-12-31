using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
namespace ArmExplorer.Core;

/// <summary>Minimal P/Invoke surface over DuckDB's stable C API (duckdb.h).</summary>
internal static unsafe partial class Native
{
    const string L = "duckdb";
    [StructLayout(LayoutKind.Sequential)] public struct Result { ulong a, b, c; nint d, e, f; }
    [LibraryImport(L)] public static partial int duckdb_create_config(out nint cfg);
    [LibraryImport(L, StringMarshalling = StringMarshalling.Utf8)] public static partial int duckdb_set_config(nint cfg, string name, string value);
    [LibraryImport(L)] public static partial void duckdb_destroy_config(ref nint cfg);
    [LibraryImport(L, StringMarshalling = StringMarshalling.Utf8)] public static partial int duckdb_open_ext(string path, out nint db, nint cfg, out nint err);
    [LibraryImport(L)] public static partial void duckdb_close(ref nint db);
    [LibraryImport(L)] public static partial int duckdb_connect(nint db, out nint con);
    [LibraryImport(L)] public static partial void duckdb_disconnect(ref nint con);
    [LibraryImport(L)] public static partial void duckdb_interrupt(nint con);
    [LibraryImport(L)] public static partial void duckdb_free(nint p);
    [LibraryImport(L)] public static partial nint duckdb_library_version();
    [LibraryImport(L, StringMarshalling = StringMarshalling.Utf8)] public static partial int duckdb_prepare(nint con, string sql, out nint stmt);
    [LibraryImport(L)] public static partial nint duckdb_prepare_error(nint stmt);
    [LibraryImport(L)] public static partial void duckdb_destroy_prepare(ref nint stmt);
    [LibraryImport(L)] public static partial int duckdb_bind_null(nint s, ulong i);
    [LibraryImport(L)] public static partial int duckdb_bind_int64(nint s, ulong i, long v);
    [LibraryImport(L)] public static partial int duckdb_bind_double(nint s, ulong i, double v);
    [LibraryImport(L)] public static partial int duckdb_bind_boolean(nint s, ulong i, byte v);
    [LibraryImport(L)] public static partial int duckdb_bind_varchar_length(nint s, ulong i, byte* v, ulong n);
    [LibraryImport(L)] public static partial int duckdb_execute_prepared(nint s, out Result r);
    [LibraryImport(L)] public static partial int duckdb_execute_prepared_streaming(nint s, out Result r);
    [LibraryImport(L)] public static partial void duckdb_destroy_result(ref Result r);
    [LibraryImport(L)] public static partial nint duckdb_result_error(ref Result r);
    [LibraryImport(L)] public static partial ulong duckdb_column_count(ref Result r);
    [LibraryImport(L)] public static partial nint duckdb_column_name(ref Result r, ulong c);
    [LibraryImport(L)] public static partial ulong duckdb_rows_changed(ref Result r);
    [LibraryImport(L)] public static partial nint duckdb_fetch_chunk(Result r);
    [LibraryImport(L)] public static partial void duckdb_destroy_data_chunk(ref nint c);
    [LibraryImport(L)] public static partial ulong duckdb_data_chunk_get_size(nint c);
    [LibraryImport(L)] public static partial nint duckdb_data_chunk_get_vector(nint c, ulong i);
    [LibraryImport(L)] public static partial nint duckdb_vector_get_data(nint v);
    [LibraryImport(L)] public static partial nint duckdb_vector_get_validity(nint v);
    [LibraryImport(L)] public static partial nint duckdb_vector_get_column_type(nint v);
    [LibraryImport(L)] public static partial nint duckdb_list_vector_get_child(nint v);
    [LibraryImport(L)] public static partial int duckdb_get_type_id(nint t);
    [LibraryImport(L)] public static partial void duckdb_destroy_logical_type(ref nint t);
    [LibraryImport(L)] public static partial byte duckdb_decimal_scale(nint t);
    [LibraryImport(L)] public static partial int duckdb_decimal_internal_type(nint t);
    [LibraryImport(L)] public static partial int duckdb_enum_internal_type(nint t);
    [LibraryImport(L)] public static partial nint duckdb_enum_dictionary_value(nint t, ulong i);
    [LibraryImport(L)] public static partial nint duckdb_column_logical_type(ref Result r, ulong c);
    [LibraryImport(L, StringMarshalling = StringMarshalling.Utf8)] public static partial int duckdb_appender_create(nint con, string schema, string table, out nint app);
    [LibraryImport(L)] public static partial nint duckdb_appender_error(nint a);
    [LibraryImport(L)] public static partial int duckdb_appender_close(nint a);
    [LibraryImport(L)] public static partial int duckdb_appender_destroy(ref nint a);
    [LibraryImport(L)] public static partial int duckdb_appender_end_row(nint a);
    [LibraryImport(L)] public static partial int duckdb_append_null(nint a);
    [LibraryImport(L)] public static partial int duckdb_append_bool(nint a, byte v);
    [LibraryImport(L)] public static partial int duckdb_append_int64(nint a, long v);
    [LibraryImport(L)] public static partial int duckdb_append_double(nint a, double v);
    [LibraryImport(L)] public static partial int duckdb_append_timestamp(nint a, long v);
    [LibraryImport(L)] public static partial int duckdb_append_varchar_length(nint a, byte* v, ulong n);
    public static string Str(nint p) => p == 0 ? null : Marshal.PtrToStringUTF8(p);
}

public class DuckException(string m) : Exception(m) { public bool Interrupted => Message.Contains("INTERRUPT", StringComparison.OrdinalIgnoreCase); }

public sealed class DuckDb : IDisposable
{
    nint db;
    public static string LibraryVersion => Native.Str(Native.duckdb_library_version());

    /// <summary>Opens an instance with extension download and autoload switched off: DuckDB never touches the network.</summary>
    public DuckDb(string path = ":memory:", bool readOnly = false, int memoryMb = 0, string tempDir = null, int threads = 0)
    {
        Native.duckdb_create_config(out var cfg);
        void Set(string k, string v) { if (Native.duckdb_set_config(cfg, k, v) != 0) throw new DuckException($"DuckDB rejected setting {k}"); }
        Set("autoinstall_known_extensions", "false"); Set("autoload_known_extensions", "false"); Set("allow_community_extensions", "false");
        if (readOnly) Set("access_mode", "READ_ONLY");
        if (memoryMb > 0) Set("memory_limit", memoryMb + "MB");
        if (threads > 0) Set("threads", threads.ToString());
        if (tempDir != null) { Directory.CreateDirectory(tempDir); Set("temp_directory", tempDir); }
        int rc = Native.duckdb_open_ext(path, out db, cfg, out var err);
        Native.duckdb_destroy_config(ref cfg);
        if (rc != 0) { var m = Native.Str(err); Native.duckdb_free(err); throw new DuckException(m ?? "Cannot open " + path); }
    }
    public DuckConn Connect() { if (Native.duckdb_connect(db, out var c) != 0) throw new DuckException("DuckDB connect failed"); return new DuckConn(c); }
    public void Dispose() { if (db != 0) Native.duckdb_close(ref db); }
}

public sealed class DuckConn : IDisposable
{
    nint con; readonly object gate = new();
    internal DuckConn(nint c) => con = c;
    public void Interrupt() { var c = con; if (c != 0) Native.duckdb_interrupt(c); }
    public void Dispose() { lock (gate) if (con != 0) Native.duckdb_disconnect(ref con); }

    public long Exec(string sql, params object[] args) => Exec(sql, default, args);
    public long Exec(string sql, CancellationToken ct, params object[] args) { using var r = Run(sql, ct, false, args); return r.RowsChanged; }
    public DuckReader Query(string sql, params object[] args) => Run(sql, default, false, args);
    public DuckReader Query(string sql, CancellationToken ct, params object[] args) => Run(sql, ct, false, args);
    /// <summary>Lazily produced result: rows are computed as they are read, so results of any size use constant memory.</summary>
    public DuckReader Stream(string sql, CancellationToken ct, params object[] args) => Run(sql, ct, true, args);
    public object Scalar(string sql, params object[] args) { using var r = Query(sql, args); return r.Read() ? r[0] : null; }
    public long Count(string sql, params object[] args) => Convert.ToInt64(Scalar(sql, args) ?? 0L);

    unsafe DuckReader Run(string sql, CancellationToken ct, bool stream, object[] args)
    {
        lock (gate)
        {
            ct.ThrowIfCancellationRequested();
            if (con == 0) throw new ObjectDisposedException("connection");
            if (Native.duckdb_prepare(con, sql, out var st) != 0) { var e = Native.Str(Native.duckdb_prepare_error(st)); Native.duckdb_destroy_prepare(ref st); throw new DuckException(e); }
            var reg = ct.Register(Interrupt);
            try
            {
                for (int i = 0; i < args.Length; i++)
                {
                    ulong n = (ulong)i + 1;
                    switch (args[i])
                    {
                        case null or DBNull: Native.duckdb_bind_null(st, n); break;
                        case int v: Native.duckdb_bind_int64(st, n, v); break;
                        case long v: Native.duckdb_bind_int64(st, n, v); break;
                        case bool v: Native.duckdb_bind_boolean(st, n, v ? (byte)1 : (byte)0); break;
                        case double v: Native.duckdb_bind_double(st, n, v); break;
                        default: var b = Encoding.UTF8.GetBytes(Convert.ToString(args[i], CultureInfo.InvariantCulture)); fixed (byte* p = b.Length == 0 ? new byte[1] : b) Native.duckdb_bind_varchar_length(st, n, p, (ulong)b.Length); break;
                    }
                }
                Native.Result r;
#pragma warning disable CS0618
                int rc = stream ? Native.duckdb_execute_prepared_streaming(st, out r) : Native.duckdb_execute_prepared(st, out r);
#pragma warning restore
                if (rc != 0) { var e = Native.Str(Native.duckdb_result_error(ref r)); Native.duckdb_destroy_result(ref r); ct.ThrowIfCancellationRequested(); throw new DuckException(e); }
                return new DuckReader(r, st, reg, ct);
            }
            catch { reg.Dispose(); Native.duckdb_destroy_prepare(ref st); throw; }
        }
    }
    public DuckAppender Appender(string table) => new(con, table);
}

public sealed unsafe class DuckReader : IDisposable
{
    Native.Result res; nint stmt, chunk; ulong size, row; readonly CancellationToken ct; CancellationTokenRegistration reg; bool done;
    readonly Vec[] vecs; public string[] Names { get; } public int[] TypeIds { get; }
    public int FieldCount => Names.Length; public long RowsChanged { get; }
    struct Vec { public nint data, valid, child, type; public int id, inner; public byte scale; public string[] dict; }

    internal DuckReader(Native.Result r, nint st, CancellationTokenRegistration reg, CancellationToken ct)
    {
        res = r; stmt = st; this.reg = reg; this.ct = ct; int n = (int)Native.duckdb_column_count(ref res);
        Names = new string[n]; TypeIds = new int[n]; vecs = new Vec[n]; RowsChanged = (long)Native.duckdb_rows_changed(ref res);
        for (int i = 0; i < n; i++) { Names[i] = Native.Str(Native.duckdb_column_name(ref res, (ulong)i)); var t = Native.duckdb_column_logical_type(ref res, (ulong)i); TypeIds[i] = Native.duckdb_get_type_id(t); Native.duckdb_destroy_logical_type(ref t); }
    }
    public bool Read()
    {
        if (chunk != 0 && ++row < size) return true;
        while (!done)
        {
            Free(); ct.ThrowIfCancellationRequested();
            chunk = Native.duckdb_fetch_chunk(res);
            if (chunk == 0) { done = true; var e = Native.Str(Native.duckdb_result_error(ref res)); ct.ThrowIfCancellationRequested(); if (!string.IsNullOrEmpty(e)) throw new DuckException(e); return false; }
            size = Native.duckdb_data_chunk_get_size(chunk); row = 0; if (size == 0) continue;
            for (int i = 0; i < vecs.Length; i++) vecs[i] = Load(Native.duckdb_data_chunk_get_vector(chunk, (ulong)i));
            return true;
        }
        return false;
    }
    static Vec Load(nint v)
    {
        var x = new Vec { data = Native.duckdb_vector_get_data(v), valid = Native.duckdb_vector_get_validity(v), type = Native.duckdb_vector_get_column_type(v) };
        x.id = Native.duckdb_get_type_id(x.type);
        if (x.id == 19) { x.scale = Native.duckdb_decimal_scale(x.type); x.inner = Native.duckdb_decimal_internal_type(x.type); }
        if (x.id == 23) x.inner = Native.duckdb_enum_internal_type(x.type);
        if (x.id == 24) x.child = Native.duckdb_list_vector_get_child(v);
        return x;
    }
    void Free() { for (int i = 0; i < vecs.Length; i++) if (vecs[i].type != 0) Native.duckdb_destroy_logical_type(ref vecs[i].type); if (chunk != 0) Native.duckdb_destroy_data_chunk(ref chunk); }
    public object this[int c] => Get(ref vecs[c], row);
    public object[] Row() { var o = new object[vecs.Length]; for (int i = 0; i < o.Length; i++) o[i] = this[i]; return o; }
    static readonly DateTime Epoch = new(1970, 1, 1);
    static object Get(ref Vec v, ulong r)
    {
        if (v.valid != 0 && (((ulong*)v.valid)[r >> 6] >> (int)(r & 63) & 1) == 0) return null;
        void* d = (void*)v.data;
        switch (v.id)
        {
            case 1: return ((byte*)d)[r] != 0; case 2: return (long)((sbyte*)d)[r]; case 3: return (long)((short*)d)[r]; case 4: return (long)((int*)d)[r]; case 5: return ((long*)d)[r];
            case 6: return (long)((byte*)d)[r]; case 7: return (long)((ushort*)d)[r]; case 8: return (long)((uint*)d)[r]; case 9: return ((ulong*)d)[r];
            case 10: return (double)((float*)d)[r]; case 11: return ((double*)d)[r];
            case 12 or 31: return Ts(((long*)d)[r], 10); case 20: return Ts(((long*)d)[r], 10_000_000); case 21: return Ts(((long*)d)[r], 10_000); case 22: return Ts(((long*)d)[r] / 100, 1);
            case 13: return Epoch.AddDays(((int*)d)[r]); case 14: return new TimeSpan(((long*)d)[r] * 10);
            case 16: { var h = ((Int128*)d)[r]; return h >= long.MinValue && h <= long.MaxValue ? (long)h : (object)(BigInteger)h; }
            case 17 or 18: { byte* s = (byte*)d + r * 16; uint n = *(uint*)s; byte* p = n <= 12 ? s + 4 : *(byte**)(s + 8); return v.id == 17 ? Encoding.UTF8.GetString(p, (int)n) : "0x" + Convert.ToHexString(new ReadOnlySpan<byte>(p, (int)Math.Min(n, 4096))); }
            case 19: { Int128 m = v.inner switch { 3 => ((short*)d)[r], 4 => ((int*)d)[r], 5 => ((long*)d)[r], _ => ((Int128*)d)[r] }; return new Dec(m, v.scale); }
            case 23: { ulong i = v.inner switch { 6 => ((byte*)d)[r], 7 => ((ushort*)d)[r], _ => ((uint*)d)[r] }; var p = Native.duckdb_enum_dictionary_value(v.type, i); var s = Native.Str(p); Native.duckdb_free(p); return s; }
            case 24: { ulong off = ((ulong*)d)[r * 2], len = ((ulong*)d)[r * 2 + 1]; var c = Load(v.child); var sb = new StringBuilder("["); for (ulong i = 0; i < len; i++) { if (i > 0) sb.Append(", "); sb.Append(Fmt.Text(Get(ref c, off + i)) ?? "NULL"); } Native.duckdb_destroy_logical_type(ref c.type); return sb.Append(']').ToString(); }
            case 27: { var h = ((UInt128*)d)[r] ^ ((UInt128)1 << 127); return Guid.ParseExact(h.ToString("x32"), "N").ToString(); }
            case 36: return null;
            default: return $"(unsupported type {v.id}: cast this column to VARCHAR)";
        }
    }
    static object Ts(long v, long mul) { try { return Epoch.AddTicks(checked(v * mul)); } catch { return "(date out of range)"; } }
    public void Dispose() { Free(); reg.Dispose(); Native.duckdb_destroy_result(ref res); if (stmt != 0) Native.duckdb_destroy_prepare(ref stmt); }
}

/// <summary>Exact decimal with preserved scale (prints 1.50 as 1.50).</summary>
public readonly record struct Dec(Int128 Mantissa, byte Scale)
{
    public override string ToString() { if (Scale == 0) return Mantissa.ToString(); bool neg = Mantissa < 0; var s = (neg ? -Mantissa : Mantissa).ToString().PadLeft(Scale + 1, '0'); return (neg ? "-" : "") + s[..^Scale] + "." + s[^Scale..]; }
}
public static class Fmt
{
    public static string Text(object o) => o switch { null or DBNull => null, string s => s, DateTime d => d.TimeOfDay == default ? d.ToString("yyyy-MM-dd") : d.Ticks % 10_000_000 == 0 ? d.ToString("yyyy-MM-dd HH:mm:ss") : d.ToString("yyyy-MM-dd HH:mm:ss.FFFFFF"), bool b => b ? "Yes" : "No", IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => o.ToString() };
    public static string Bytes(double b) { string[] u = ["B", "KB", "MB", "GB", "TB"]; int i = 0; while (b >= 1024 && i < 4) { b /= 1024; i++; } return b.ToString(i == 0 ? "0" : "0.0", CultureInfo.InvariantCulture) + " " + u[i]; }
}

public sealed unsafe class DuckAppender : IDisposable
{
    nint app; byte[] buf = ArrayPool<byte>.Shared.Rent(4096); bool open = true;
    internal DuckAppender(nint con, string table) { if (Native.duckdb_appender_create(con, null, table, out app) != 0) { var e = Native.Str(Native.duckdb_appender_error(app)); Native.duckdb_appender_destroy(ref app); throw new DuckException(e); } }
    void Ck(int rc) { if (rc != 0) throw new DuckException(Native.Str(Native.duckdb_appender_error(app)) ?? "append failed"); }
    static readonly long Epoch = new DateTime(1970, 1, 1).Ticks;
    public void Add(object v)
    {
        switch (v)
        {
            case null or DBNull: Ck(Native.duckdb_append_null(app)); break;
            case string s: Text(s); break;
            case int i: Ck(Native.duckdb_append_int64(app, i)); break;
            case long i: Ck(Native.duckdb_append_int64(app, i)); break;
            case short i: Ck(Native.duckdb_append_int64(app, i)); break;
            case byte i: Ck(Native.duckdb_append_int64(app, i)); break;
            case bool b: Ck(Native.duckdb_append_bool(app, b ? (byte)1 : (byte)0)); break;
            case DateTime d: Ck(Native.duckdb_append_timestamp(app, (d.Ticks - Epoch) / 10)); break;
            case double d: Ck(Native.duckdb_append_double(app, d)); break;
            case float d: Ck(Native.duckdb_append_double(app, d)); break;
            default: Text(Convert.ToString(v, CultureInfo.InvariantCulture)); break;
        }
    }
    void Text(string s)
    {
        int max = Encoding.UTF8.GetMaxByteCount(s.Length); if (buf.Length < max) { ArrayPool<byte>.Shared.Return(buf); buf = ArrayPool<byte>.Shared.Rent(max); }
        int n = Encoding.UTF8.GetBytes(s, buf); fixed (byte* p = buf) Ck(Native.duckdb_append_varchar_length(app, p, (ulong)n));
    }
    public void EndRow() => Ck(Native.duckdb_appender_end_row(app));
    public void Close() { open = false; Ck(Native.duckdb_appender_close(app)); }
    public void Dispose() { if (app != 0) Native.duckdb_appender_destroy(ref app); if (buf != null) ArrayPool<byte>.Shared.Return(buf); buf = null; }
}
