using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public record ImportProgress(string Stage, double Fraction, string Detail);
public record ImportReport(long Documents, long Links, long ProductionRecords, List<string> Notes, TimeSpan Elapsed);

/// <summary>
/// Copies the mapped fields and relationships into a DuckDB analysis file. Rows are streamed one at a time from the source;
/// relationship tables are copied whole (never flattened first), so multi-valued fields keep every original pairing.
/// </summary>
public static class Importer
{
    static string DuckType(FieldMap f)
    {
        var t = (f.SqlType ?? "").ToLowerInvariant();
        if (Regex.IsMatch(t, @"^(decimal|numeric)\((\d+),(\d+)\)")) return t.StartsWith("numeric") ? "decimal" + t[7..] : t;
        if (t.StartsWith("money")) return "DECIMAL(19,4)"; if (t.StartsWith("smallmoney")) return "DECIMAL(10,4)";
        return t switch { "bit" or "boolean" => "BOOLEAN", "tinyint" or "smallint" or "int" or "integer" or "bigint" => "BIGINT", "float" or "real" or "double" => "DOUBLE", _ when t.StartsWith("date") || t.StartsWith("smalldatetime") || t.StartsWith("timestamp") => t.StartsWith("datetimeoffset") ? "VARCHAR" : "TIMESTAMP", _ => "VARCHAR" };
    }
    static string Full(string t) { var i = t.IndexOf('.'); return Q.Id(t[..i]) + "." + Q.Id(t[(i + 1)..]); }

    public static ImportReport Run(ISourceDb src, WorkspaceMap map, string target, string tempDir, int memoryMb, IProgress<ImportProgress> progress, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew(); var notes = new List<string>(); File.Delete(target); File.Delete(target + ".wal"); bool ok = false;
        try
        {
            using (var db = new DuckDb(target, false, memoryMb, tempDir)) using (var c = db.Connect())
            {
                var use = map.Fields.Where(f => f.Include && f.Kind != MapKind.Unresolved && !(f.Kind == MapKind.Column && f.Column.Equals(map.DocumentKey, StringComparison.OrdinalIgnoreCase))).ToList();
                var scal = use.Where(f => f.Kind is MapKind.Column or MapKind.Lookup).ToList(); var links = use.Where(f => f.Kind == MapKind.Link).ToList(); var prods = use.Where(f => f.Kind == MapKind.Production).ToList();
                int steps = 2 + links.Count + (prods.Count > 0 ? 1 : 0) + scal.Count(f => f.Kind == MapKind.Lookup), step = 0; void P(string s, double part, string d) => progress?.Report(new(s, Math.Min(1, (step + part) / steps), d));
                string Ty(FieldMap f) => f.Kind == MapKind.Lookup ? "VARCHAR" : DuckType(f); var idx = use.Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i);

                // 1. Scalar document columns, in clustered-key order.
                c.Exec($"CREATE TEMP TABLE raw(artifact_id BIGINT{string.Concat(scal.Select(f => $", c{idx[f]} {Ty(f)}"))})"); long docs = 0, total = Math.Max(map.DocumentCount, 1);
                using (var a = c.Appender("raw"))
                {
                    foreach (var r in src.Query($"SELECT {string.Join(", ", new[] { map.DocumentKey }.Concat(scal.Select(f => f.Column)).Select(Q.Id))} FROM {Full(map.DocumentTable)}", ct))
                    { foreach (var v in r) a.Add(v); a.EndRow(); if (++docs % 20000 == 0) { ct.ThrowIfCancellationRequested(); P("Reading documents", Math.Min(1, (double)docs / total), $"{docs:N0} of {total:N0}"); } }
                    a.Close();
                }
                map.DocumentCount = docs; step++;

                string Names(string table, string key, string name, string filterTable, string filterCol, string filter)
                {
                    c.Exec("CREATE OR REPLACE TEMP TABLE nm(id BIGINT, name VARCHAR)"); if (table == null) return null; using var a = c.Appender("nm");
                    foreach (var r in src.Query($"SELECT {Q.Id(key)}, {Q.Id(name)} FROM {Full(table)} WHERE {Q.Id(key)} IN (SELECT {Q.Id(filterCol)} FROM {Full(filterTable)}{(filter == null ? "" : " WHERE " + filter)})", ct)) { a.Add(r[0]); a.Add(r[1]); a.EndRow(); }
                    a.Close(); return null;
                }
                var joins = new List<string>(); var sel = new Dictionary<FieldMap, string>(); foreach (var f in scal.Where(f => f.Kind == MapKind.Column)) sel[f] = $"r.c{idx[f]}";
                // 2. Single-object and user columns: IDs become names; an ID whose name is gone stays visible as [id].
                foreach (var f in scal.Where(f => f.Kind == MapKind.Lookup)) { P("Resolving names", 0, f.Name); int i = idx[f]; Names(f.NameTable, f.NameKey, f.NameColumn, map.DocumentTable, f.Column, null); c.Exec($"CREATE TEMP TABLE n{i} AS SELECT id, any_value(name) AS name FROM nm GROUP BY id", ct); joins.Add($"LEFT JOIN n{i} ON n{i}.id = TRY_CAST(r.c{i} AS BIGINT)"); sel[f] = $"CASE WHEN r.c{i} IS NULL THEN NULL ELSE coalesce(n{i}.name, '[' || r.c{i} || ']') END"; step++; }
                // 3. Multi-valued fields.
                long nl = 0;
                foreach (var f in links)
                {
                    int i = idx[f]; P("Reading relationships", 0, f.Name); c.Exec("CREATE OR REPLACE TEMP TABLE lk(doc BIGINT, target BIGINT)"); long n = 0;
                    using (var a = c.Appender("lk")) { foreach (var r in src.Query($"SELECT {Q.Id(f.LinkDocColumn)}, {Q.Id(f.LinkTargetColumn)} FROM {Full(f.LinkTable)}{(f.LinkFilter == null ? "" : " WHERE " + f.LinkFilter)}", ct)) { a.Add(r[0]); a.Add(r[1]); a.EndRow(); if (++n % 50000 == 0) P("Reading relationships", .5, $"{f.Name}: {n:N0}"); } a.Close(); }
                    Names(f.NameTable, f.NameKey, f.NameColumn, f.LinkTable, f.LinkTargetColumn, f.LinkFilter);
                    c.Exec($"CREATE TABLE l{i} AS SELECT lk.doc, lk.target, coalesce(x.name, '[' || lk.target || ']') AS value FROM lk LEFT JOIN (SELECT id, any_value(name) AS name FROM nm GROUP BY id) x ON x.id = lk.target ORDER BY lk.doc", ct); nl += n;
                    var orphan = c.Count($"SELECT count(*) FROM l{i} WHERE doc NOT IN (SELECT artifact_id FROM raw)"); if (orphan > 0) notes.Add($"{f.Name}: {orphan:N0} of {n:N0} relationship rows point to documents that are not in the Document table. They are kept in table l{i} but have no document to show on.");
                    c.Exec($"CREATE TEMP TABLE g{i} AS SELECT doc, array_to_string(list_sort(list(DISTINCT value)), '; ') AS v FROM l{i} GROUP BY doc", ct); joins.Add($"LEFT JOIN g{i} ON g{i}.doc = r.artifact_id"); sel[f] = $"g{i}.v"; step++;
                }
                // 4. Production records: one row per document per production, set and Bates number kept together.
                long np = 0; c.Exec("CREATE TABLE prod(rec BIGINT, doc BIGINT, set_id VARCHAR, set_name VARCHAR, begin_bates VARCHAR, end_bates VARCHAR)");
                if (prods.Count > 0 && map.Production is { } p)
                {
                    P("Reading productions", 0, ""); c.Exec("CREATE TEMP TABLE pr(rec BIGINT, doc BIGINT, set_id VARCHAR, b VARCHAR, e VARCHAR)"); string O(string x) => x == null ? "NULL" : Q.Id(x);
                    using (var a = c.Appender("pr")) { foreach (var r in src.Query($"SELECT {O(p.KeyColumn)}, {O(p.DocColumn)}, {O(p.SetColumn)}, {O(p.BeginColumn)}, {O(p.EndColumn)} FROM {Full(p.Table)}", ct)) { foreach (var v in r) a.Add(v); a.EndRow(); if (++np % 50000 == 0) P("Reading productions", .5, $"{np:N0} records"); } a.Close(); }
                    if (p.SetNameTable != null) Names(p.SetNameTable, p.SetNameKey, p.SetNameColumn, p.Table, p.SetColumn, null); else c.Exec("CREATE OR REPLACE TEMP TABLE nm(id BIGINT, name VARCHAR)");
                    c.Exec($"INSERT INTO prod SELECT rec, doc, set_id, {(p.SetNameTable == null ? "set_id" : "CASE WHEN set_id IS NULL THEN NULL ELSE coalesce(x.name, '[' || set_id || ']') END")}, b, e FROM pr LEFT JOIN (SELECT id, any_value(name) AS name FROM nm GROUP BY id) x ON x.id = TRY_CAST(set_id AS BIGINT) ORDER BY doc", ct);
                    var orphan = c.Count("SELECT count(*) FROM prod WHERE doc IS NULL OR doc NOT IN (SELECT artifact_id FROM raw)"); if (orphan > 0) notes.Add($"Production records with no matching document: {orphan:N0}. They are kept, and counted under Validation.");
                    // Same ordering for every column, so the nth Bates number belongs to the nth production set.
                    c.Exec("CREATE TEMP TABLE gp AS SELECT doc, list(struct_pack(s := set_name, r := rec, b := begin_bates, e := end_bates)) AS x FROM prod GROUP BY doc", ct);
                    c.Exec("CREATE TEMP TABLE gq AS SELECT doc, array_to_string(list_transform(y, lambda z: coalesce(z.s, '(none)')), '; ') AS s, array_to_string(list_transform(y, lambda z: coalesce(z.b, '(none)')), '; ') AS b, array_to_string(list_transform(y, lambda z: coalesce(z.e, '(none)')), '; ') AS e FROM (SELECT doc, list_sort(x) AS y FROM gp)", ct); c.Exec("DROP TABLE gp"); joins.Add("LEFT JOIN gq ON gq.doc = r.artifact_id");
                    foreach (var f in prods) sel[f] = f.Name == Priority.ProdSet ? "gq.s" : f.Name == Priority.Bates ? "gq.b" : "gq.e"; step++;
                }
                // 5. Document table for browsing, physically ordered by ArtifactID so key lookups skip most of the file.
                P("Building search tables", 0, ""); c.Exec($"CREATE TABLE docs AS SELECT r.artifact_id{string.Concat(use.Select(f => $", {sel[f]} AS c{idx[f]}"))} FROM raw r {string.Join(" ", joins)} ORDER BY r.artifact_id", ct);
                var outp = c.Count("SELECT count(*) FROM docs"); if (outp != docs) throw new InvalidDataException($"Integrity check failed: {docs:N0} documents were read but {outp:N0} were written. The import was discarded.");
                c.Exec("CREATE TABLE fields(ord INTEGER, name VARCHAR, col VARCHAR, kind VARCHAR, type VARCHAR, duck VARCHAR, status VARCHAR, evidence VARCHAR, priority BOOLEAN)");
                using (var a = c.Appender("fields"))
                {
                    void Row(params object[] v) { foreach (var x in v) a.Add(x); a.EndRow(); } var af = map.Get(Priority.Artifact); Row(0, Priority.Artifact, "artifact_id", "Column", "Whole number", "BIGINT", af?.Status.ToString() ?? "Verified", af?.Evidence ?? map.DocumentTable, true);
                    foreach (var f in use) Row(idx[f] + 1, f.Name, "c" + idx[f], f.Kind == MapKind.Lookup ? "Column" : f.Kind.ToString(), f.TypeName, f.Kind == MapKind.Column ? Ty(f) : "VARCHAR", f.Status.ToString(), f.Evidence, f.Priority); a.Close();
                }
                c.Exec("CREATE TABLE meta(k VARCHAR, v VARCHAR)"); c.Exec("INSERT INTO meta VALUES ('format','1'), ('map', ?), ('notes', ?)", JsonSerializer.Serialize(map), JsonSerializer.Serialize(notes)); c.Exec("CHECKPOINT", ct); ok = true; progress?.Report(new("Done", 1, "")); return new(docs, nl, np, notes, sw.Elapsed);
            }
        }
        finally { if (!ok) try { File.Delete(target); File.Delete(target + ".wal"); } catch { } }
    }
}
