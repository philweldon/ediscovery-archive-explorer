using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public enum Op { Equals, NotEquals, Contains, NotContains, StartsWith, EndsWith, GreaterThan, AtLeast, LessThan, AtMost, Between, Empty, NotEmpty, InList }
public class Condition { public string Field { get; set; } public Op Op { get; set; } public string Value { get; set; } public string Value2 { get; set; } public List<string> List { get; set; } }
public class Group { public bool Any { get; set; } public List<Condition> Conditions { get; set; } = []; public List<Group> Groups { get; set; } = []; }
public record FieldInfo(int Ord, string Name, string Col, string Kind, string Type, string Duck, string Status, string Evidence, bool Priority) { public bool Numeric => Duck is "BIGINT" or "DOUBLE" || Duck.StartsWith("DECIMAL", StringComparison.OrdinalIgnoreCase); public bool Multi => Kind is "Link" or "Production"; }

/// <summary>A result of any size, held in a temporary file and read a page at a time.</summary>
public interface IPaged { long Count { get; } string[] Columns { get; } object[][] Page(long offset, int count, CancellationToken ct); }

public sealed class Workspace : IDisposable
{
    readonly DuckDb db; readonly string workFile; int seq; public string DataFile { get; } public List<FieldInfo> Fields { get; } public List<string> Notes { get; } public long DocumentCount { get; }
    readonly int mem; readonly string temp;
    public Workspace(string file, string tempDir, int memoryMb)
    {
        DataFile = file; temp = tempDir; mem = memoryMb; Directory.CreateDirectory(tempDir); workFile = Path.Combine(tempDir, $"work_{Guid.NewGuid():N}.duckdb"); db = new DuckDb(":memory:", false, memoryMb, tempDir);
        try
        {
            using var c = db.Connect(); c.Exec($"ATTACH {Q.Str(file)} AS arc (READ_ONLY)"); c.Exec($"ATTACH {Q.Str(workFile)} AS work"); c.Exec("SET GLOBAL lock_configuration=false");
            Fields = []; using (var r = Conn2(c).Query("SELECT * FROM fields ORDER BY priority DESC, ord")) while (r.Read()) Fields.Add(new((int)(long)r[0], (string)r[1], (string)r[2], (string)r[3], (string)r[4], (string)r[5], (string)r[6], (string)r[7], (bool)r[8]));
            Notes = JsonSerializer.Deserialize<List<string>>((string)c.Scalar("SELECT v FROM meta WHERE k='notes'")); DocumentCount = c.Count("SELECT count(*) FROM docs");
            var ord = Priority.All.ToList(); Fields = Fields.OrderBy(f => ord.IndexOf(f.Name) is var i && i < 0 ? 99 : i).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch { Dispose(); throw; }
    }
    static DuckConn Conn2(DuckConn c) { c.Exec("USE arc"); return c; }
    public DuckConn Connect() => Conn2(db.Connect());
    public FieldInfo Field(string n) => Fields.FirstOrDefault(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"The field \"{n}\" is not available in this archive.");
    public bool Has(string n) => Fields.Any(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
    public string NewTable(string prefix) => $"work.main.{prefix}{Interlocked.Increment(ref seq)}";
    public void DropTable(string t) { try { using var c = Connect(); c.Exec("DROP TABLE IF EXISTS " + t); } catch { } }

    // ---- query building ----
    static string Lit(string s) => Q.Str((s ?? "").Replace("\0", ""));
    static bool Negative(Op o) => o is Op.NotEquals or Op.NotContains or Op.Empty;
    string Pred(string col, FieldInfo f, Condition c, DuckConn k, List<string> temps)
    {
        string low = $"lower({col})", v = c.Value ?? "", lv = $"lower({Lit(v)})"; bool text = f.Duck == "VARCHAR";
        string Val(string s)
        {
            if (text) return $"lower({Lit(s)})"; if (f.Duck == "BOOLEAN") return s.Trim().ToLowerInvariant() is "yes" or "true" or "1" ? "true" : s.Trim().ToLowerInvariant() is "no" or "false" or "0" ? "false" : throw new ArgumentException($"{f.Name}: enter Yes or No.");
            var n = f.Numeric ? s.Replace(",", "").Trim() : s.Trim(); if (Convert.ToBoolean(k.Scalar($"SELECT TRY_CAST(? AS {f.Duck}) IS NULL", n))) throw new ArgumentException($"{f.Name}: \"{s}\" is not a valid {(f.Numeric ? "number" : "date (use yyyy-mm-dd)")}."); return $"CAST({Lit(n)} AS {f.Duck})";
        }
        string x = text ? low : col, t = text ? low : $"lower(CAST({col} AS VARCHAR))";
        switch (c.Op)
        {
            case Op.Equals or Op.NotEquals: return $"{x} = {Val(v)}";
            case Op.Contains or Op.NotContains: return $"contains({t}, {lv})"; case Op.StartsWith: return $"starts_with({t}, {lv})"; case Op.EndsWith: return $"suffix({t}, {lv})";
            case Op.GreaterThan: return $"{x} > {Val(v)}"; case Op.AtLeast: return $"{x} >= {Val(v)}"; case Op.LessThan: return $"{x} < {Val(v)}"; case Op.AtMost: return $"{x} <= {Val(v)}"; case Op.Between: return $"{x} BETWEEN {Val(v)} AND {Val(c.Value2 ?? "")}";
            case Op.InList: { var tb = NewTable("list"); temps.Add(tb); k.Exec($"CREATE TABLE {tb}(v VARCHAR)"); var ap = ListTable(k, tb, c.List ?? []); return f.Duck == "BIGINT" ? $"{col} IN (SELECT TRY_CAST(v AS BIGINT) FROM {ap})" : $"{t} IN (SELECT lower(v) FROM {ap})"; }
            default: return $"{col} IS NOT NULL" + (text ? $" AND {col} <> ''" : "");
        }
    }
    static string ListTable(DuckConn k, string t, IEnumerable<string> items)
    {
        k.Exec("CREATE OR REPLACE TEMP TABLE list_in(v VARCHAR)"); using (var a = k.Appender("list_in")) { foreach (var s in items) { var v = s?.Trim(); if (!string.IsNullOrEmpty(v)) { a.Add(v); a.EndRow(); } } a.Close(); }
        k.Exec($"INSERT INTO {t} SELECT DISTINCT v FROM list_in"); return t;
    }
    /// <summary>
    /// Multi-valued fields match when any one of their values matches; negative operators match when none does. Inside an
    /// "all" group, production conditions must be met by the same production record, so a Bates prefix and a set belong together.
    /// </summary>
    string Where(Group g, DuckConn k, List<string> temps)
    {
        var parts = new List<string>(); var same = new List<string>();
        foreach (var c in g.Conditions)
        {
            var f = Field(c.Field); bool neg = Negative(c.Op);
            if (f.Kind == "Link") parts.Add($"d.artifact_id {(neg ? "NOT " : "")}IN (SELECT doc FROM l{f.Col[1..]} WHERE doc IS NOT NULL AND {Pred("value", f, c, k, temps)})");
            else if (f.Kind == "Production") { var p = Pred(ProdCol(f), f, c, k, temps); if (neg || g.Any) parts.Add($"d.artifact_id {(neg ? "NOT " : "")}IN (SELECT doc FROM prod WHERE doc IS NOT NULL AND {p})"); else same.Add(p); }
            else { var p = Pred("d." + f.Col, f, c, k, temps); parts.Add(neg ? $"coalesce(NOT ({p}), true)" : $"({p})"); }
        }
        if (same.Count > 0) parts.Add($"d.artifact_id IN (SELECT doc FROM prod WHERE doc IS NOT NULL AND {string.Join(" AND ", same)})");
        foreach (var s in g.Groups) { var w = Where(s, k, temps); if (w != null) parts.Add("(" + w + ")"); }
        return parts.Count == 0 ? null : string.Join(g.Any ? " OR " : " AND ", parts);
    }
    static string ProdCol(FieldInfo f) => f.Name == Priority.ProdSet ? "set_name" : f.Name == Priority.EndBates ? "end_bates" : "begin_bates";

    public DocResult Search(Group filter, string sortField, bool desc, IList<string> columns, CancellationToken ct = default)
    {
        using var k = Connect(); var temps = new List<string>(); string tb = null;
        try
        {
            var w = filter == null ? null : Where(filter, k, temps); var cols = columns.Select(Field).ToList(); long n = DocumentCount;
            if (w != null || (sortField != null && !(sortField == Priority.Artifact && !desc)))
            {
                tb = NewTable("r"); var o = sortField == null ? "d.rowid" : $"d.{Field(sortField).Col} {(desc ? "DESC" : "ASC")} NULLS LAST, d.rowid";
                k.Exec($"CREATE TABLE {tb} AS SELECT d.rowid AS rid FROM docs d{(w == null ? "" : " WHERE " + w)} ORDER BY {o}", ct); n = k.Count("SELECT count(*) FROM " + tb);
            }
            return new DocResult(this, tb, cols, n);
        }
        catch { if (tb != null) DropTable(tb); throw; }
        finally { foreach (var t in temps) DropTable(t); }
    }

    public sealed class DocResult(Workspace w, string table, List<FieldInfo> fields, long count) : IPaged, IDisposable
    {
        public long Count => count; public string[] Columns => fields.Select(f => f.Name).ToArray(); public List<FieldInfo> Fields => fields;
        string Sel => string.Join(", ", fields.Select(f => $"d.{f.Col} AS {Q.Id(f.Name)}"));
        public object[][] Page(long off, int n, CancellationToken ct)
        {
            using var k = w.Connect(); var rows = new object[Math.Max(0, Math.Min(n, count - off))][]; if (rows.Length == 0) return rows;
            if (table == null) { using var r = k.Query($"SELECT {Sel} FROM docs d WHERE d.rowid >= {off} AND d.rowid < {off + n} ORDER BY d.rowid", ct); for (int i = 0; r.Read() && i < rows.Length; i++) rows[i] = r.Row(); return rows; }
            var ids = new List<long>(n); using (var r = k.Query($"SELECT rid FROM {table} WHERE rowid >= {off} AND rowid < {off + n} ORDER BY rowid", ct)) while (r.Read()) ids.Add((long)r[0]);
            var at = new Dictionary<long, int>(); for (int i = 0; i < ids.Count; i++) at[ids[i]] = i;
            using (var r = k.Query($"SELECT d.rowid, {Sel} FROM docs d WHERE d.rowid IN ({string.Join(",", ids)})", ct)) while (r.Read()) rows[at[(long)r[0]]] = r.Row()[1..];
            return rows;
        }
        public string ExportSql => table == null ? $"SELECT {Sel} FROM docs d ORDER BY d.rowid" : $"SELECT {Sel} FROM {table} r JOIN docs d ON d.rowid = r.rid ORDER BY r.rowid";
        public DocResult With(IList<string> cols) => new(w, table, cols.Select(w.Field).ToList(), count);
        public void Dispose() { if (table != null) w.DropTable(table); }
    }
    /// <summary>Runs any SELECT into a temporary on-disk table that the grid pages through.</summary>
    public TableResult Materialize(string sql, CancellationToken ct = default) { var t = NewTable("q"); using var k = Connect(); k.Exec($"CREATE TABLE {t} AS {sql}", ct); return new TableResult(() => Connect(), t); }
    public sealed class TableResult : IPaged
    {
        readonly Func<DuckConn> open; public string Table { get; } public long Count { get; } public string[] Columns { get; }
        public TableResult(Func<DuckConn> o, string t) { open = o; Table = t; using var k = o(); Count = k.Count("SELECT count(*) FROM " + t); using var r = k.Query($"SELECT * FROM {t} LIMIT 0"); Columns = r.Names; }
        public object[][] Page(long off, int n, CancellationToken ct) { using var k = open(); var l = new List<object[]>(); using var r = k.Query($"SELECT * FROM {Table} WHERE rowid >= {off} AND rowid < {off + n} ORDER BY rowid", ct); while (r.Read()) l.Add(r.Row()); return l.ToArray(); }
        public string ExportSql => $"SELECT * FROM {Table} ORDER BY rowid";
        /// Copies the finished rows into another connection as table "result", keeping column types, a chunk at a time.
        public void CopyTo(DuckConn target, CancellationToken ct)
        {
            using var k = open(); var types = new List<string>(); using (var d = k.Query($"DESCRIBE SELECT * FROM {Table}")) while (d.Read()) { var t = (string)d[1]; types.Add(t is "BIGINT" or "INTEGER" or "SMALLINT" or "TINYINT" or "UINTEGER" or "DOUBLE" or "FLOAT" or "BOOLEAN" or "DATE" or "TIMESTAMP" || t.StartsWith("DECIMAL") ? t : "VARCHAR"); }
            var sel = string.Join(", ", Columns.Select((c, i) => types[i] == "VARCHAR" ? $"CAST({Q.Id(c)} AS VARCHAR) AS {Q.Id(c)}" : Q.Id(c))); target.Exec($"CREATE TABLE result({string.Join(", ", Columns.Select((c, i) => Q.Id(c) + " " + types[i]))})");
            using var a = target.Appender("result"); using var r = k.Stream($"SELECT {sel} FROM {Table} ORDER BY rowid", ct); while (r.Read()) { for (int i = 0; i < Columns.Length; i++) a.Add(r[i]); a.EndRow(); } a.Close();
        }
    }

    public record DistinctValue(string Value, long Documents);
    public List<DistinctValue> Distinct(string field, string contains, int limit, CancellationToken ct = default)
    {
        var f = Field(field); using var k = Connect(); string src = f.Kind == "Link" ? $"SELECT value AS v, doc AS d FROM l{f.Col[1..]}" : f.Kind == "Production" ? $"SELECT {ProdCol(f)} AS v, doc AS d FROM prod" : $"SELECT CAST({f.Col} AS VARCHAR) AS v, artifact_id AS d FROM docs"; var l = new List<DistinctValue>();
        using var r = k.Query($"SELECT v, {(f.Multi ? "count(DISTINCT d)" : "count(*)")} FROM ({src}) WHERE v IS NOT NULL AND v <> ''{(string.IsNullOrEmpty(contains) ? "" : $" AND contains(lower(v), lower({Lit(contains)}))")} GROUP BY v ORDER BY 2 DESC, 1 LIMIT {limit}", ct); while (r.Read()) l.Add(new((string)r[0], (long)r[1])); return l;
    }
    /// Everything known about one document, with each relationship on its own line.
    public List<(string Section, string Name, string Value)> Detail(long artifactId)
    {
        using var k = Connect(); var o = new List<(string, string, string)>(); var sc = Fields.Where(f => !f.Multi).ToList();
        using (var r = k.Query($"SELECT {string.Join(", ", sc.Select(f => f.Col))} FROM docs WHERE artifact_id = {artifactId}")) if (r.Read()) for (int i = 0; i < sc.Count; i++) o.Add(("Fields", sc[i].Name, Fmt.Text(r[i])));
        foreach (var f in Fields.Where(f => f.Kind == "Link")) { using var r = k.Query($"SELECT value, target FROM l{f.Col[1..]} WHERE doc = {artifactId} ORDER BY value"); while (r.Read()) o.Add((f.Name, "ArtifactID " + Fmt.Text(r[1]), Fmt.Text(r[0]))); }
        using (var r = k.Query($"SELECT set_name, begin_bates, end_bates, rec FROM prod WHERE doc = {artifactId} ORDER BY 1,4")) while (r.Read()) o.Add(("Production records", Fmt.Text(r[0]) ?? "(no production set)", (Fmt.Text(r[1]) ?? "(no Begin Bates)") + (r[2] == null ? "" : " to " + Fmt.Text(r[2])))); return o;
    }

    public string ProductionsSql => "SELECT coalesce(set_name, '(no production set)') AS \"Production Set\", count(DISTINCT doc) AS \"Documents\", count(*) AS \"Production Records\", min(begin_bates) AS \"First Begin Bates\", max(coalesce(end_bates, begin_bates)) AS \"Last Bates\", count(*) FILTER (begin_bates IS NULL OR begin_bates = '') AS \"Missing Begin Bates\", (count(begin_bates) - count(DISTINCT begin_bates)) AS \"Repeated Begin Bates\" FROM prod GROUP BY set_id, set_name ORDER BY 1";
    public string CountsSql(string field) { var f = Field(field); var h = Q.Id(f.Name); return f.Kind == "Link" ? $"SELECT value AS {h}, count(DISTINCT doc) AS \"Documents\", target AS \"ArtifactID\" FROM l{f.Col[1..]} GROUP BY value, target ORDER BY 2 DESC, 1" : $"SELECT coalesce(CAST({f.Col} AS VARCHAR), '(empty)') AS {h}, count(*) AS \"Documents\" FROM docs GROUP BY 1 ORDER BY 2 DESC, 1"; }

    public record Check(string Name, string Result, string Level, string Explain, string DetailSql);
    public IEnumerable<Check> Validate(CancellationToken ct = default)
    {
        using var k = Connect(); long N(string s) => k.Count(s, []); string F(long n) => n.ToString("N0"); long docs = DocumentCount; string e(string c) => $"({c} IS NULL OR CAST({c} AS VARCHAR) = '')";
        string IdCols(string where) => $"SELECT artifact_id AS \"ArtifactID\"{(Has(Priority.Control) && Field(Priority.Control).Kind == "Column" ? $", {Field(Priority.Control).Col} AS \"Control Number\"" : "")} FROM docs WHERE {where} ORDER BY 1";
        yield return new("Total documents", F(docs), "Info", "Rows in the archived Document table.", null); ct.ThrowIfCancellationRequested();
        yield return new("Documents with a repeated ArtifactID", F(N("SELECT count(*) - count(DISTINCT artifact_id) FROM docs")), N("SELECT count(*) - count(DISTINCT artifact_id) FROM docs") == 0 ? "OK" : "Problem", "ArtifactID should be unique.", "SELECT artifact_id AS \"ArtifactID\", count(*) AS \"Times\" FROM docs GROUP BY 1 HAVING count(*) > 1 ORDER BY 1");
        if (Has(Priority.Control) && Field(Priority.Control).Kind == "Column")
        {
            var c = Field(Priority.Control).Col; yield return new("Unique Control Numbers", F(N($"SELECT count(DISTINCT lower({c})) FROM docs WHERE NOT {e(c)}")), "Info", "Compared without regard to letter case.", null); ct.ThrowIfCancellationRequested();
            var d = N($"SELECT count(*) FROM (SELECT 1 FROM docs WHERE NOT {e(c)} GROUP BY lower({c}) HAVING count(*) > 1)"); yield return new("Duplicate Control Numbers", F(d), d == 0 ? "OK" : "Problem", "Control Numbers used by more than one document.", $"SELECT {c} AS \"Control Number\", artifact_id AS \"ArtifactID\" FROM docs WHERE lower({c}) IN (SELECT lower({c}) FROM docs WHERE NOT {e(c)} GROUP BY 1 HAVING count(*) > 1) ORDER BY lower({c}), 2");
        }
        foreach (var n in new[] { Priority.Custodian, Priority.AllCustodian }) if (Has(n)) { ct.ThrowIfCancellationRequested(); var f = Field(n); yield return new("Distinct values: " + n, F(f.Kind == "Link" ? N($"SELECT count(DISTINCT target) FROM l{f.Col[1..]}") : N($"SELECT count(DISTINCT {f.Col}) FROM docs WHERE NOT {e(f.Col)}")), "Info", f.Kind == "Link" ? "A document with several custodians counts once under each." : "", CountsSql(n)); }
        if (Has(Priority.Custodian) && Has(Priority.AllCustodian) && Field(Priority.AllCustodian).Kind == "Link" && Field(Priority.Custodian).Kind == "Column")
        { var p = Field(Priority.Custodian).Col; var l = "l" + Field(Priority.AllCustodian).Col[1..]; var w = $"NOT {e(p)} AND NOT EXISTS (SELECT 1 FROM {l} x WHERE x.doc = docs.artifact_id AND lower(x.value) = lower(docs.{p}))"; var n = N($"SELECT count(*) FROM docs WHERE {w}"); yield return new("Custodian not listed in All Custodian", F(n), n == 0 ? "OK" : "Review", "Often legitimate when All Custodian was populated only for deduplicated documents.", IdCols(w)); }
        if (Has(Priority.Bates) && Field(Priority.Bates).Kind == "Production")
        {
            var pr = N("SELECT count(*) FROM docs WHERE artifact_id IN (SELECT doc FROM prod)"); yield return new("Produced documents", F(pr), "Info", "Documents with at least one production record.", IdCols("artifact_id IN (SELECT doc FROM prod)")); yield return new("Unproduced documents", F(docs - pr), "Info", "Documents with no production record in this archive.", IdCols("artifact_id NOT IN (SELECT doc FROM prod WHERE doc IS NOT NULL)")); ct.ThrowIfCancellationRequested();
            yield return new("Production sets", F(N("SELECT count(DISTINCT set_id) FROM prod")), "Info", "Document counts by production set.", ProductionsSql); yield return new("Documents in more than one production", F(N("SELECT count(*) FROM (SELECT 1 FROM prod GROUP BY doc HAVING count(DISTINCT set_id) > 1)")), "Info", "", "SELECT doc AS \"ArtifactID\", set_name AS \"Production Set\", begin_bates AS \"Begin Bates\" FROM prod WHERE doc IN (SELECT doc FROM prod GROUP BY doc HAVING count(DISTINCT set_id) > 1) ORDER BY 1, 2");
            var dup = N("SELECT count(*) FROM (SELECT 1 FROM prod WHERE begin_bates <> '' GROUP BY set_id, lower(begin_bates) HAVING count(*) > 1)"); yield return new("Duplicate Begin Bates within a production set", F(dup), dup == 0 ? "OK" : "Problem", "Begin Bates numbers used more than once in the same set.", "SELECT set_name AS \"Production Set\", begin_bates AS \"Begin Bates\", doc AS \"ArtifactID\" FROM prod WHERE (coalesce(set_id,''), lower(begin_bates)) IN (SELECT (coalesce(set_id,''), lower(begin_bates)) FROM prod WHERE begin_bates <> '' GROUP BY set_id, lower(begin_bates) HAVING count(*) > 1) ORDER BY 1, 2, 3");
            var mb = N($"SELECT count(*) FROM prod WHERE {e("begin_bates")}"); yield return new("Production records without a Begin Bates", F(mb), mb == 0 ? "OK" : "Review", "", $"SELECT doc AS \"ArtifactID\", set_name AS \"Production Set\" FROM prod WHERE {e("begin_bates")} ORDER BY 1");
            var or = N("SELECT count(*) FROM prod WHERE doc IS NULL OR doc NOT IN (SELECT artifact_id FROM docs)"); yield return new("Production records without a document", F(or), or == 0 ? "OK" : "Review", "Usually left behind when documents are deleted from the workspace.", "SELECT rec AS \"Record ArtifactID\", doc AS \"Missing Document\", set_name AS \"Production Set\", begin_bates AS \"Begin Bates\" FROM prod WHERE doc IS NULL OR doc NOT IN (SELECT artifact_id FROM docs) ORDER BY 1");
        }
        else yield return new("Produced and unproduced documents", "Not determinable", "Review", "Production records could not be resolved in this archive. See Settings > Field mapping.", null);
        foreach (var f in Fields.Where(f => f.Priority && f.Name != Priority.Artifact && f.Kind != "Production")) { ct.ThrowIfCancellationRequested(); var m = N($"SELECT count(*) FROM docs WHERE {e(f.Col)}"); yield return new("Empty: " + f.Name, F(m), f.Name == Priority.Control && m > 0 ? "Problem" : m == 0 ? "OK" : "Review", docs == 0 ? "" : $"{100.0 * m / docs:0.0}% of documents.", IdCols(e(f.Col))); }
        foreach (var p in Priority.All.Where(p => !Has(p))) yield return new("Field not resolved: " + p, "Not available", "Problem", "Use Settings > Field mapping to point to its location, then import again.", null);
    }
    public string EmptyValuesSql => string.Join(" UNION ALL ", Fields.Select(f => $"SELECT {Q.Str(f.Name)} AS \"Field\", count(*) FILTER ({f.Col} IS NULL) AS \"Null\", count(*) FILTER (CAST({f.Col} AS VARCHAR) = '') AS \"Empty Text\", count(*) FILTER ({f.Col} IS NOT NULL AND CAST({f.Col} AS VARCHAR) <> '') AS \"Populated\" FROM docs"));

    public record ReconcileSummary(long Lines, long Matched, long Missing, long Ambiguous, long RepeatedInput, TableResult Result);
    /// <summary>Compares an outside list with the archive. Input text is kept exactly as supplied, including leading zeros.</summary>
    public ReconcileSummary Reconcile(IEnumerable<string> values, string field, bool withinBatesRange, CancellationToken ct = default)
    {
        var f = Field(field); using var k = Connect(); k.Exec("CREATE OR REPLACE TEMP TABLE inp(n BIGINT, v VARCHAR)"); long n = 0;
        using (var a = k.Appender("inp")) { foreach (var s in values) { ct.ThrowIfCancellationRequested(); if (string.IsNullOrWhiteSpace(s)) continue; a.Add(++n); a.Add(s.Trim()); a.EndRow(); } a.Close(); }
        string cand = f.Kind == "Production" ? $"SELECT lower({ProdCol(f)}) AS key, doc FROM prod WHERE {ProdCol(f)} IS NOT NULL" : f.Kind == "Link" ? $"SELECT lower(value) AS key, doc FROM l{f.Col[1..]}" : $"SELECT lower(CAST({f.Col} AS VARCHAR)) AS key, artifact_id AS doc FROM docs WHERE {f.Col} IS NOT NULL";
        k.Exec($"CREATE OR REPLACE TEMP TABLE hit AS SELECT i.k, count(DISTINCT c.doc) AS m, min(c.doc) AS doc, array_to_string(list_slice(list_sort(list(DISTINCT c.doc)), 1, 20), '; ') AS ids, 'Exact' AS how FROM (SELECT DISTINCT lower(v) AS k FROM inp) i JOIN ({cand}) c ON c.key = i.k GROUP BY i.k", ct);
        if (withinBatesRange && f.Name == Priority.Bates)
            k.Exec("""
              INSERT INTO hit SELECT i.k, count(DISTINCT p.doc), min(p.doc), array_to_string(list_slice(list_sort(list(DISTINCT p.doc)), 1, 20), '; '), 'Inside Bates range'
              FROM (SELECT DISTINCT lower(v) AS k, regexp_replace(lower(v), '[0-9]+$', '') AS pre, length(v) AS len FROM inp WHERE lower(v) NOT IN (SELECT k FROM hit)) i
              JOIN (SELECT doc, lower(begin_bates) AS b, lower(end_bates) AS e, regexp_replace(lower(begin_bates), '[0-9]+$', '') AS pre, length(begin_bates) AS len FROM prod WHERE length(begin_bates) = length(end_bates)) p
                ON p.pre = i.pre AND p.len = i.len AND i.k >= p.b AND i.k <= p.e GROUP BY i.k
              """, ct);
        var cn = Has(Priority.Control) && Field(Priority.Control).Kind == "Column" ? $"d.{Field(Priority.Control).Col}" : "NULL::VARCHAR"; var t = NewTable("rec");
        k.Exec($"CREATE TABLE {t} AS SELECT i.n AS \"Line\", i.v AS \"Supplied Value\", CASE WHEN h.m IS NULL THEN 'Missing' WHEN h.m > 1 THEN 'Ambiguous' ELSE 'Matched' END AS \"Status\", coalesce(h.m, 0) AS \"Documents Found\", h.how AS \"Match Type\", CASE WHEN h.m = 1 THEN h.doc END AS \"ArtifactID\", CASE WHEN h.m = 1 THEN {cn} END AS \"Control Number\", CASE WHEN h.m > 1 THEN h.ids END AS \"Candidate ArtifactIDs (first 20)\", count(*) OVER (PARTITION BY lower(i.v)) AS \"Times in List\" FROM inp i LEFT JOIN hit h ON h.k = lower(i.v) LEFT JOIN docs d ON d.artifact_id = h.doc AND h.m = 1 ORDER BY i.n", ct);
        long S(string s) => k.Count($"SELECT count(*) FROM {t} WHERE \"Status\" = '{s}'"); return new(n, S("Matched"), S("Missing"), S("Ambiguous"), k.Count($"SELECT count(*) FROM {t} WHERE \"Times in List\" > 1"), new TableResult(Connect, t));
    }
    /// Archive documents whose value does not appear in the supplied list.
    public string NotInListSql(string field, string recTable) { var f = Field(field); if (f.Multi) throw new ArgumentException("Choose Control Number or ArtifactID for this comparison."); return $"SELECT artifact_id AS \"ArtifactID\", {f.Col} AS {Q.Id("Archive " + f.Name)} FROM docs WHERE {f.Col} IS NOT NULL AND lower(CAST({f.Col} AS VARCHAR)) NOT IN (SELECT lower(\"Supplied Value\") FROM {recTable}) ORDER BY 1"; }

    /// <summary>User-written SQL runs in its own DuckDB instance: archive attached read-only, file and network functions off, configuration locked.</summary>
    public SqlSession OpenSqlSession() => new(DataFile, temp, mem);
    public void Dispose() { db.Dispose(); try { File.Delete(workFile); File.Delete(workFile + ".wal"); } catch { } }
}

public sealed class SqlSession : IDisposable
{
    readonly DuckDb db; readonly string work; int n;
    public SqlSession(string file, string temp, int mem) { Directory.CreateDirectory(temp); work = Path.Combine(temp, $"sql_{Guid.NewGuid():N}.duckdb"); db = new DuckDb(":memory:", false, mem, temp); using var c = db.Connect(); if (file != null) c.Exec($"ATTACH {Q.Str(file)} AS arc (READ_ONLY)"); c.Exec($"ATTACH {Q.Str(work)} AS work"); c.Exec("SET GLOBAL enable_external_access=false"); c.Exec("SET GLOBAL lock_configuration=true"); hasArc = file != null; }
    readonly bool hasArc; public DuckConn Connect() { var c = db.Connect(); if (hasArc) c.Exec("USE arc"); return c; }
    public Workspace.TableResult Run(string sql, CancellationToken ct) { var t = "work.main.q" + Interlocked.Increment(ref n); using (var c = Connect()) c.Exec($"CREATE TABLE {t} AS FROM (\n{sql.Trim().TrimEnd(';')}\n)", ct); return new(Connect, t); }
    /// Streams rows from the restored SQL Server copy to disk for paging; values never accumulate in memory.
    public Workspace.TableResult Load(System.Data.IDataReader r, CancellationToken ct, Action<long> rows)
    {
        var t = "q" + Interlocked.Increment(ref n); using var c = db.Connect(); c.Exec("USE work"); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var nm = new List<string>();
        for (int i = 0; i < r.FieldCount; i++) { var b = string.IsNullOrEmpty(r.GetName(i)) ? "Column" + (i + 1) : r.GetName(i); var x = b; for (int j = 2; !used.Add(x); j++) x = b + "_" + j; var y = r.GetFieldType(i); nm.Add(Q.Id(x) + (y == typeof(int) || y == typeof(long) || y == typeof(short) || y == typeof(byte) ? " BIGINT" : y == typeof(bool) ? " BOOLEAN" : y == typeof(DateTime) ? " TIMESTAMP" : y == typeof(double) || y == typeof(float) ? " DOUBLE" : " VARCHAR")); }
        c.Exec($"CREATE TABLE {t}({string.Join(", ", nm)})"); long k = 0; using (var a = c.Appender(t)) { while (r.Read()) { ct.ThrowIfCancellationRequested(); for (int i = 0; i < r.FieldCount; i++) { var v = r.IsDBNull(i) ? null : r.GetValue(i); a.Add(v is byte[] b ? "0x" + Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 4096))) : v); } a.EndRow(); if (++k % 10000 == 0) rows?.Invoke(k); } a.Close(); }
        return new(Connect2, "work.main." + t);
    }
    DuckConn Connect2() => db.Connect(); public void Dispose() { db.Dispose(); try { File.Delete(work); File.Delete(work + ".wal"); } catch { } }
}
