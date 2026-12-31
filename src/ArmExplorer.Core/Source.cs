using System.Data;
using System.Data.SqlClient;
namespace ArmExplorer.Core;

public record TableInfo(string Schema, string Name, bool IsView, long Rows) { public string Full => Schema + "." + Name; public string Sql => Q.Id(Schema) + "." + Q.Id(Name); }
public record ColumnInfo(string Schema, string Table, string Name, string Type, bool Nullable, int Ordinal, bool IsKey);
public record ForeignKey(string Name, string Table, string Column, string RefTable, string RefColumn);
public static class Q
{
    /// <summary>ANSI identifier quoting: valid in T-SQL (QUOTED_IDENTIFIER ON) and DuckDB, so discovery and import SQL is shared by both.</summary>
    public static string Id(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
    public static string Str(string s) => "'" + s.Replace("'", "''") + "'";
}

/// <summary>A read-only database being examined. Discovery and import only ever use this interface.</summary>
public interface ISourceDb : IDisposable
{
    string Description { get; }
    List<TableInfo> Tables(CancellationToken ct = default);
    List<ColumnInfo> Columns(CancellationToken ct = default);
    List<ForeignKey> ForeignKeys(CancellationToken ct = default);
    IEnumerable<object[]> Query(string sql, CancellationToken ct = default);
}

/// <summary>
/// SQL Server lets any database user read parts of its system databases as "guest"; msdb, for example, holds the restore history. Database
/// permissions alone cannot stop that, so queries that name another database are refused before they are sent.
/// </summary>
public static partial class QueryGuard
{
    [System.Text.RegularExpressions.GeneratedRegex("""(?<![\w$#@.\]"])(?:\[(?:master|msdb|model|tempdb)\]|"(?:master|msdb|model|tempdb)"|(?:master|msdb|model|tempdb)(?![\w$#@]))\s*\.\s*(?:\[[^\]]*\]|"[^"]*"|[\w$#@]+)?\s*\.""", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex Other();
    [System.Text.RegularExpressions.GeneratedRegex("""(?<![\w$#@.\]"\[])USE(?:\s+(?!HINT\b|PLAN\b)|(?=[\["]))(?:[A-Za-z_]|\[|")""", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex Use();
    [System.Text.RegularExpressions.GeneratedRegex("""(?<![\w$#@.\]"\[])USE\s*[\["]?(?:master|msdb|model|tempdb)(?![\w$#@])""", System.Text.RegularExpressions.RegexOptions.IgnoreCase)] private static partial System.Text.RegularExpressions.Regex UseSystem();
    [System.Text.RegularExpressions.GeneratedRegex("""/\*.*?\*/|--[^\r\n]*""", System.Text.RegularExpressions.RegexOptions.Singleline)] private static partial System.Text.RegularExpressions.Regex Comments();
    [System.Text.RegularExpressions.GeneratedRegex("""'(?:[^']|'')*'""", System.Text.RegularExpressions.RegexOptions.Singleline)] private static partial System.Text.RegularExpressions.Regex Strings();
    /// Checked with and without comments, because a comment can hide a name or only look like one. Text in quotes is checked too, since EXEC can run it.
    public static void Check(string sql)
    {
        var plain = Comments().Replace(sql, " "); if (Other().IsMatch(sql) || Other().IsMatch(plain) || UseSystem().IsMatch(plain) || Use().IsMatch(Strings().Replace(plain, "''")) || Use().IsMatch(Comments().Replace(Strings().Replace(sql, "''"), " ")))
            throw new InvalidOperationException("Only the open archive database can be queried here. Remove the reference to another database (master, msdb, model, tempdb, or a USE statement).");
    }
}
public sealed class SqlServerSource(string connectionString, string description) : ISourceDb
{
    public string Description => description;
    public const string ReaderUser = "arm_explorer_reader";
    /// <summary>
    /// Opens the restored copy as a login-less database user holding only db_datareader and VIEW DEFINITION. WITH NO REVERT
    /// means text typed in the SQL editor cannot switch back; the database itself is also set READ_ONLY.
    /// </summary>
    public SqlConnection Open()
    {
        var c = new SqlConnection(connectionString); c.Open();
        try { using var k = c.CreateCommand(); k.CommandText = $"SET QUOTED_IDENTIFIER ON; EXECUTE AS USER = '{ReaderUser}' WITH NO REVERT;"; k.ExecuteNonQuery(); return c; }
        catch { c.Dispose(); throw; }
    }
    public IEnumerable<object[]> Query(string sql, CancellationToken ct = default)
    {
        QueryGuard.Check(sql); using var c = Open(); using var k = c.CreateCommand(); k.CommandText = sql; k.CommandTimeout = 0;
        using var reg = ct.Register(() => { try { k.Cancel(); } catch { } });
        using var r = Exec(k, ct); bool all = false;
        try { while (Next(r, ct)) { var o = new object[r.FieldCount]; r.GetValues(o); for (int i = 0; i < o.Length; i++) if (o[i] is DBNull) o[i] = null; yield return o; } all = true; }
        finally { if (!all) try { k.Cancel(); } catch { } } // otherwise closing the reader would first read the rest of the table
    }
    static SqlDataReader Exec(SqlCommand k, CancellationToken ct) { try { return k.ExecuteReader(); } catch (SqlException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); } }
    static bool Next(SqlDataReader r, CancellationToken ct) { try { ct.ThrowIfCancellationRequested(); return r.Read(); } catch (SqlException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); } }
    public List<TableInfo> Tables(CancellationToken ct = default) => Query("""
        SELECT s.name, o.name, CASE WHEN o.type='V' THEN 1 ELSE 0 END,
               ISNULL((SELECT SUM(p.rows) FROM sys.partitions p WHERE p.object_id=o.object_id AND p.index_id IN (0,1)),-1)
        FROM sys.objects o JOIN sys.schemas s ON s.schema_id=o.schema_id
        WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY 1,2
        """, ct).Select(r => new TableInfo((string)r[0], (string)r[1], (int)r[2] == 1, Convert.ToInt64(r[3]))).ToList();
    public List<ColumnInfo> Columns(CancellationToken ct = default) => Query("""
        SELECT s.name, o.name, c.name, t.name + CASE WHEN t.name IN ('nvarchar','nchar') THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(c.max_length/2 AS varchar(10)) END+')'
                 WHEN t.name IN ('varchar','char','varbinary','binary') THEN '('+CASE WHEN c.max_length=-1 THEN 'max' ELSE CAST(c.max_length AS varchar(10)) END+')'
                 WHEN t.name IN ('decimal','numeric') THEN '('+CAST(c.precision AS varchar(10))+','+CAST(c.scale AS varchar(10))+')' ELSE '' END,
               c.is_nullable, c.column_id,
               CASE WHEN EXISTS(SELECT 1 FROM sys.indexes i JOIN sys.index_columns ic ON ic.object_id=i.object_id AND ic.index_id=i.index_id
                    WHERE i.object_id=o.object_id AND i.is_primary_key=1 AND ic.column_id=c.column_id) THEN 1 ELSE 0 END
        FROM sys.columns c JOIN sys.objects o ON o.object_id=c.object_id JOIN sys.schemas s ON s.schema_id=o.schema_id
             JOIN sys.types t ON t.user_type_id=c.user_type_id
        WHERE o.type IN ('U','V') AND o.is_ms_shipped=0 ORDER BY 1,2,6
        """, ct).Select(r => new ColumnInfo((string)r[0], (string)r[1], (string)r[2], (string)r[3], (bool)r[4], (int)r[5], (int)r[6] == 1)).ToList();
    public List<ForeignKey> ForeignKeys(CancellationToken ct = default) => Query("""
        SELECT f.name, SCHEMA_NAME(p.schema_id)+'.'+p.name, pc.name, SCHEMA_NAME(q.schema_id)+'.'+q.name, qc.name
        FROM sys.foreign_keys f JOIN sys.foreign_key_columns k ON k.constraint_object_id=f.object_id
             JOIN sys.objects p ON p.object_id=k.parent_object_id JOIN sys.objects q ON q.object_id=k.referenced_object_id
             JOIN sys.columns pc ON pc.object_id=k.parent_object_id AND pc.column_id=k.parent_column_id
             JOIN sys.columns qc ON qc.object_id=k.referenced_object_id AND qc.column_id=k.referenced_column_id ORDER BY 2,1
        """, ct).Select(r => new ForeignKey((string)r[0], (string)r[1], (string)r[2], (string)r[3], (string)r[4])).ToList();
    public void Dispose() { }
}

/// <summary>DuckDB file laid out like a source database: used by the automated tests and benchmarks.</summary>
public sealed class DuckSource : ISourceDb
{
    readonly DuckDb db; public string Description { get; }
    public DuckSource(string path) { db = new DuckDb(path, true); Description = Path.GetFileName(path); }
    public IEnumerable<object[]> Query(string sql, CancellationToken ct = default) { using var c = db.Connect(); using var r = c.Stream(sql, ct); while (r.Read()) yield return r.Row(); }
    public List<TableInfo> Tables(CancellationToken ct = default) => Query("SELECT schema_name, table_name, false, estimated_size FROM duckdb_tables() UNION ALL SELECT schema_name, view_name, true, -1 FROM duckdb_views() WHERE NOT internal ORDER BY 1,2").Select(r => new TableInfo((string)r[0], (string)r[1], (bool)r[2], Convert.ToInt64(r[3]))).ToList();
    public List<ColumnInfo> Columns(CancellationToken ct = default) => Query("SELECT schema_name, table_name, column_name, lower(data_type), is_nullable, column_index FROM duckdb_columns() WHERE NOT internal ORDER BY 1,2,6").Select(r => new ColumnInfo((string)r[0], (string)r[1], (string)r[2], (string)r[3] == "varchar" ? "nvarchar(255)" : (string)r[3], (bool)r[4], Convert.ToInt32(r[5]), false)).ToList();
    public List<ForeignKey> ForeignKeys(CancellationToken ct = default) => [];
    public void Dispose() => db.Dispose();
}
