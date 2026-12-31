namespace ArmExplorer.Core;

/// <summary>
/// Groups files into families: a message or loose file together with everything attached to or embedded in it. ZIP files, mailboxes and
/// other containers do not make their contents one family, but a ZIP attached to a message belongs to that message's family.
/// </summary>
public static class Families
{
    const string Boxes = "'', 'zip', 'pst', 'ost', 'mbox', 'nsf', 'rar', '7z', 'tar', 'gz', 'tgz', 'bz2', 'z', 'cab', 'iso', 'olm', 'dbx', 'edb', 'l01', 'lx01', 'e01', 'ex01', 'ad1'";
    public static void Build(ISourceDb s, string index, string target, string temp, int memoryMb, IProgress<ImportProgress> p, CancellationToken ct)
    {
        string T(string n) => s.Tables(ct).Where(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(t => t.Sql).FirstOrDefault(); var tmp = target + ".new"; File.Delete(tmp); File.Delete(tmp + ".wal"); bool ok = false;
        try
        {
            using (var d = new DuckDb(tmp, false, memoryMb, temp)) using (var c = d.Connect())
            {
                void Copy(string table, string a, string b, string sql) { c.Exec($"CREATE TEMP TABLE {table}({a} BIGINT, {b} BIGINT)"); if (sql == null) return; using var ap = c.Appender(table); long n = 0; foreach (var r in s.Query(sql, ct)) { ap.Add(r[0]); ap.Add(r[1]); ap.EndRow(); if (++n % 100000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new("Reading families", -1, $"{n:N0} records")); } } ap.Close(); }
                Copy("dl", "p", "d", T("DedupeFilterResults") is { } dt ? $"SELECT \"PrimaryFileId\", \"DuplicateFileId\" FROM {dt}" : null);
                // The database's own family record, where there is one, is only used to check the result.
                bool own = s.Columns(ct).Any(x => x.Table.Equals("ExportDocNumbers", StringComparison.OrdinalIgnoreCase) && x.Name.Equals("RootFileId", StringComparison.OrdinalIgnoreCase)); Copy("rt", "f", "r", own ? $"SELECT \"FileId\", \"RootFileId\" FROM {T("ExportDocNumbers")}" : null);
                p?.Report(new("Building families", -1, "")); c.Exec($"ATTACH {Q.Str(index)} AS arc (READ_ONLY)"); c.Exec($"CREATE TEMP TABLE n AS SELECT file_id, CASE WHEN parent_id <> file_id THEN parent_id END AS parent_id, container AND ext IN ({Boxes}) AS box FROM arc.main.files", ct);
                c.Exec("CREATE TEMP TABLE done(file_id BIGINT, top BIGINT)"); c.Exec("CREATE TEMP TABLE w AS SELECT file_id, CASE WHEN NOT box THEN file_id END AS top, parent_id AS nxt FROM n", ct);
                for (int i = 0; i < 100; i++) { c.Exec("INSERT INTO done SELECT file_id, top FROM w WHERE nxt IS NULL", ct); c.Exec("CREATE OR REPLACE TEMP TABLE w AS SELECT w.file_id, CASE WHEN n.file_id IS NOT NULL AND NOT n.box THEN n.file_id ELSE w.top END AS top, n.parent_id AS nxt FROM (SELECT * FROM w WHERE nxt IS NOT NULL) w LEFT JOIN n ON n.file_id = w.nxt", ct); if (c.Count("SELECT count(*) FROM w") == 0) break; } c.Exec("INSERT INTO done SELECT file_id, top FROM w", ct);
                InvariantIndex.Groups(c, ct); c.Exec("CREATE TABLE fam AS SELECT o.file_id, coalesce(o.top, o.file_id) AS fam, coalesce(a.g, b.g) AS g FROM done o LEFT JOIN lab a ON a.file_id = o.file_id LEFT JOIN lab b ON b.file_id = o.top ORDER BY fam, o.file_id", ct);
                if (c.Count("SELECT count(*) FROM fam") != c.Count("SELECT count(*) FROM arc.main.files") || c.Count("SELECT count(*) - count(DISTINCT file_id) FROM fam") != 0) throw new InvalidDataException("Integrity check failed: every file must belong to exactly one family. The families were not saved.");
                c.Exec("CREATE TABLE info AS SELECT count(*) AS checked, count(*) FILTER (a.fam = b.fam AND (rt.r = rt.f) = (a.fam = rt.f)) AS agree FROM rt JOIN fam a ON a.file_id = rt.f JOIN fam b ON b.file_id = rt.r", ct); c.Exec("DETACH arc"); c.Exec("CHECKPOINT"); ok = true;
            }
            File.Move(tmp, target, true);
        }
        finally { if (!ok) try { File.Delete(tmp); File.Delete(tmp + ".wal"); } catch { } }
    }
}
