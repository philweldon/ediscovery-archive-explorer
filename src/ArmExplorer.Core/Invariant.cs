using System.Text;
using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public class InvFilter { /* Address: people to look for in From, To, CC and BCC, separated by semicolons or lines. With no custodian chosen, everyone is searched. */ public string Address { get; set; } public bool InFrom { get; set; } = true; public bool InTo { get; set; } = true; public bool InCc { get; set; } = true; public bool InBcc { get; set; } = true; public bool Families { get; set; } public bool Everyone => Custodians.Count == 0 && Values().Length > 0; public string[] Values() => (Address ?? "").Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); internal bool Special => Values().Length > 0 || Families; /* All: match anyone who held a copy (All Custodians). Otherwise only the custodian of the file itself. */ public bool All { get; set; } public List<string> Custodians { get; set; } = []; public string Text { get; set; } public string Type { get; set; } public bool NumberedOnly { get; set; } public bool Containers { get; set; } public bool OneCopy { get; set; } }

/// <summary>
/// Files by custodian for a processing (Invariant) database. The custodian is a setting of the
/// root job, and Matter.RootJobId names that job for every file. What is needed is copied once into a local index, so browsing is fast and
/// the restored database is not needed again.
/// </summary>
public sealed class InvariantIndex : IDisposable
{
    readonly DuckDb db; readonly string work; int seq;
    public static bool Supports(ISourceDb s, CancellationToken ct = default) { var t = s.Tables(ct).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase); return new[] { "Matter", "Storage", "MigratedSettings", "MigratedSettingsTypes" }.All(t.Contains); }

    public static void Build(ISourceDb s, string target, string temp, int memoryMb, IProgress<ImportProgress> p, CancellationToken ct)
    {
        string T(string n) => s.Tables(ct).Where(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(t => t.Sql).FirstOrDefault(); long Rows(string n) => Math.Max(1, s.Tables(ct).FirstOrDefault(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Rows ?? 1); var tmp = target + ".new"; File.Delete(tmp); File.Delete(tmp + ".wal"); bool ok = false;
        try
        {
            using (var d = new DuckDb(tmp, false, memoryMb, temp)) using (var c = d.Connect())
            {
                int step = 0; void Copy(string stage, string table, string cols, string sql, long total) { c.Exec($"CREATE TEMP TABLE {table}({cols})"); long n = 0; using var a = c.Appender(table); foreach (var r in s.Query(sql, ct)) { foreach (var v in r) a.Add(v); a.EndRow(); if (++n % 20000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new(stage, Math.Min(.95, (step + Math.Min(1, (double)n / total)) / 5.0), $"{n:N0} of {total:N0}")); } } a.Close(); step++; }
                Copy("Reading custodians", "st", "job BIGINT, name VARCHAR, v VARCHAR", $"SELECT s.\"JobId\", t.\"Name\", COALESCE(NULLIF(CAST(s.\"Value\" AS nvarchar(400)), ''), LEFT(s.\"LongTextValue\", 400)) FROM {T("MigratedSettings")} s JOIN {T("MigratedSettingsTypes")} t ON t.\"TypeId\" = s.\"TypeId\" WHERE t.\"Name\" IN ('Custodian', 'CustodianArtifactID', 'Relativity/DataSourceId')", 1000);
                var top = s.Columns(ct).Any(x => x.Table.Equals("Matter", StringComparison.OrdinalIgnoreCase) && x.Name.Equals("RootParentFileId", StringComparison.OrdinalIgnoreCase)) ? "\"RootParentFileId\"" : "\"ParentFileId\"";
                Copy("Reading files", "mt", "file_id BIGINT, parent_id BIGINT, root BIGINT, top_id BIGINT, storage_id BIGINT, name VARCHAR, path VARCHAR, container BOOLEAN, deleted BOOLEAN", $"SELECT \"FileId\", \"ParentFileId\", \"RootJobId\", {top}, \"StorageId\", \"FileName\", \"VirtualPath\", \"Container\", \"IsDeleted\" FROM {T("Matter")}", Rows("Matter"));
                Copy("Reading stored files", "sg", "storage_id BIGINT, stored_as VARCHAR, ext VARCHAR, bytes BIGINT, sha VARCHAR", $"SELECT \"StorageId\", \"StoredAs\", \"FileExtension\", \"FileSize\", \"SHA256Hash\" FROM {T("Storage")}", Rows("Storage"));
                if (T("ExportDocNumbers") is { } en) Copy("Reading document numbers", "nm", "file_id BIGINT, control VARCHAR", $"SELECT \"FileId\", \"BatesNumber\" FROM {en}", Rows("ExportDocNumbers")); else c.Exec("CREATE TEMP TABLE nm(file_id BIGINT, control VARCHAR)");
                if (T("DedupeFilterResults") is { } dn) Copy("Reading duplicates", "dl", "p BIGINT, d BIGINT", $"SELECT \"PrimaryFileId\", \"DuplicateFileId\" FROM {dn}", Rows("DedupeFilterResults")); else c.Exec("CREATE TEMP TABLE dl(p BIGINT, d BIGINT)");
                p?.Report(new("Building custodian index", .96, "")); c.Exec("CREATE TEMP TABLE jobs AS SELECT job, max(v) FILTER (name = 'Custodian') AS custodian, max(v) FILTER (name = 'CustodianArtifactID') AS cust_id, max(v) FILTER (name = 'Relativity/DataSourceId') AS ds FROM st GROUP BY job");
                c.Exec("CREATE TEMP TABLE nu AS SELECT file_id, max(trim(control)) AS control FROM nm WHERE trim(control) <> '' GROUP BY file_id", ct);
                // A file shared by several people is stored once, under the source that brought it in first.
                c.Exec("CREATE TEMP TABLE home AS SELECT m.storage_id, arg_min(j.ds, m.file_id) AS ds FROM mt m JOIN jobs j ON j.job = m.root WHERE m.storage_id IS NOT NULL AND j.ds IS NOT NULL GROUP BY 1", ct);
                // All Custodians is rebuilt from the deduplication results: a file and its duplicates form one group, and everyone holding a member is listed.
                Groups(c, ct);
                c.Exec("CREATE TEMP TABLE gm AS SELECT l.g, l.file_id, nullif(trim(j.custodian), '') AS custodian, nu.control FROM lab l JOIN mt m ON m.file_id = l.file_id AND NOT coalesce(m.deleted, false) LEFT JOIN jobs j ON j.job = m.root LEFT JOIN nu ON nu.file_id = l.file_id", ct);
                c.Exec("CREATE TEMP TABLE gn AS SELECT g, list_sort(list(DISTINCT custodian) FILTER (custodian IS NOT NULL)) AS names, arg_min(file_id, (CASE WHEN control IS NULL THEN 1 ELSE 0 END, file_id)) AS kept FROM gm GROUP BY g", ct);
                // Attachments follow the message they came with. A file with its own document number is never hidden as a duplicate.
                c.Exec("""
                  CREATE TEMP TABLE base AS SELECT m.file_id, m.parent_id, nu.control, np.control AS parent_control, coalesce(nullif(trim(j.custodian), ''), '(no custodian recorded)') AS custodian, j.cust_id, j.ds, coalesce(h.ds, j.ds) AS home_ds,
                    m.name, m.path, lower(ltrim(coalesce(nullif(s.ext, ''), nullif(regexp_extract(m.name, '\.([A-Za-z0-9_]{1,12})$', 1), ''), ''), '.')) AS ext, s.bytes, coalesce(m.container, false) AS container, coalesce(m.deleted, false) AS deleted, m.storage_id, s.stored_as, lower(trim(s.sha)) AS sha,
                    CASE WHEN len(g.names) > 0 THEN g.names ELSE [coalesce(nullif(trim(j.custodian), ''), '(no custodian recorded)')] END AS holders, nu.control IS NULL AND g.kept IS NOT NULL AND g.kept <> CASE WHEN l1.g IS NOT NULL THEN m.file_id ELSE m.top_id END AS duplicate
                  FROM mt m LEFT JOIN jobs j ON j.job = m.root LEFT JOIN nu ON nu.file_id = m.file_id LEFT JOIN nu np ON np.file_id = m.parent_id LEFT JOIN sg s ON s.storage_id = m.storage_id LEFT JOIN home h ON h.storage_id = m.storage_id
                    LEFT JOIN lab l1 ON l1.file_id = m.file_id LEFT JOIN lab l2 ON l2.file_id = m.top_id LEFT JOIN gn g ON g.g = coalesce(l1.g, l2.g)
                  """, ct);
                c.Exec("CREATE TABLE files AS SELECT * EXCLUDE (holders), array_to_string(holders, '; ') AS all_custodians, custodian AS holder FROM base ORDER BY holder, file_id", ct);
                c.Exec("CREATE TABLE held AS SELECT * EXCLUDE (holders), array_to_string(holders, '; ') AS all_custodians, unnest(holders) AS holder FROM base WHERE NOT duplicate ORDER BY holder, file_id", ct);
                c.Exec("CREATE TABLE info AS SELECT (SELECT count(*) FROM ed) AS links, (SELECT count(DISTINCT p) FROM ed) AS primaries, (SELECT count(DISTINCT p) FROM ed JOIN nu ON nu.file_id = ed.p) AS primaries_numbered, (SELECT count(DISTINCT d) FROM ed) AS dups, (SELECT count(DISTINCT d) FROM ed JOIN nu ON nu.file_id = ed.d) AS dups_numbered", ct);
                long a1 = c.Count("SELECT count(*) FROM mt"), a2 = c.Count("SELECT count(*) FROM files"); if (a1 != a2) throw new InvalidDataException($"Integrity check failed: {a1:N0} files were read but {a2:N0} were indexed. The index was discarded."); c.Exec("CHECKPOINT"); ok = true;
            }
            File.Move(tmp, target, true); p?.Report(new("Done", 1, ""));
        }
        finally { if (!ok) try { File.Delete(tmp); File.Delete(tmp + ".wal"); } catch { } }
    }
    /// From dl(p, d), pairs of a kept file and its duplicate, makes lab(file_id, g) with one g for all copies of the same document.
    internal static void Groups(DuckConn c, CancellationToken ct)
    {
        c.Exec("CREATE TEMP TABLE ed AS SELECT DISTINCT p, d FROM dl WHERE p <> d", ct); c.Exec("CREATE TEMP TABLE lab AS SELECT f AS file_id, min(g) AS g FROM (SELECT p AS f, least(p, d) AS g FROM ed UNION ALL SELECT d, least(p, d) FROM ed) GROUP BY 1", ct);
        for (int i = 0; i < 200; i++) { c.Exec("CREATE OR REPLACE TEMP TABLE lab2 AS SELECT file_id, min(g) AS g FROM (SELECT file_id, g FROM lab UNION ALL SELECT ed.d, l.g FROM ed JOIN lab l ON l.file_id = ed.p UNION ALL SELECT ed.p, l.g FROM ed JOIN lab l ON l.file_id = ed.d) GROUP BY 1", ct); long ch = c.Count("SELECT count(*) FROM lab JOIN lab2 USING (file_id) WHERE lab.g <> lab2.g"); c.Exec("CREATE OR REPLACE TEMP TABLE lab AS SELECT * FROM lab2", ct); if (ch == 0) break; }
    }
    public InvariantIndex(string file, string temp, int memoryMb) { Directory.CreateDirectory(temp); work = Path.Combine(temp, $"work_{Guid.NewGuid():N}.duckdb"); db = new DuckDb(":memory:", false, memoryMb, temp); using var c = db.Connect(); c.Exec($"ATTACH {Q.Str(file)} AS arc (READ_ONLY)"); c.Exec($"ATTACH {Q.Str(work)} AS work"); }
    public DuckConn Connect() { var c = db.Connect(); c.Exec("USE arc"); return c; }
    /// Adds the email fields to file lists. The file is made by Mail.Build.
    public void AddMail(string file) { using var c = db.Connect(); c.Exec($"ATTACH {Q.Str(file)} AS post (READ_ONLY)"); HasMail = true; }
    public bool HasMail { get; private set; } public bool HasFamilies { get; private set; }
    public void AddFamilies(string file) { using var c = db.Connect(); c.Exec($"ATTACH {Q.Str(file)} AS kin (READ_ONLY)"); HasFamilies = true; }
    /// How many numbered files were compared with the family recorded in the database, and how many agreed.
    public (long Checked, long Agree) FamilyInfo() { using var c = Connect(); using var r = c.Query("SELECT * FROM kin.main.info"); r.Read(); return ((long)r[0], (long)r[1]); }
    string selKey, selTable; readonly object selLock = new();
    static string People(InvFilter f) { var col = new[] { (f.InFrom, "a_from"), (f.InTo, "a_to"), (f.InCc, "a_cc"), (f.InBcc, "a_bcc") }.Where(x => x.Item1).Select(x => x.Item2).ToList(); return col.Count == 0 ? "false" : $"storage_id IN (SELECT storage_id FROM post.main.mail WHERE {string.Join(" OR ", f.Values().SelectMany(v => col.Select(k => $"contains({k}, {Lit(v.ToLowerInvariant())})")))})"; }
    /// Works out once which files an address or family search selects; lists, totals and exports then all use the same selection.
    string Selected(InvFilter f)
    {
        lock (selLock)
        {
            var key = System.Text.Json.JsonSerializer.Serialize(f); if (key == selKey) return selTable; if (f.Values().Length > 0 && !HasMail || f.Families && !HasFamilies || f.All && !HasFamilies) throw new InvalidOperationException("Add the email fields first."); var t = "work.main.sel" + Interlocked.Increment(ref seq); using var c = Connect(); bool adr = f.Values().Length > 0; var tab = Tab(f);
            var hits = $"SELECT file_id, holder FROM {tab} x WHERE {Where(f)}";
            // A removed duplicate can name people the kept copy does not, such as BCC. It is listed when no kept copy matches.
            if (f.All && adr) hits += $" UNION SELECT x.file_id, x.holder FROM files x JOIN kin.main.fam k ON k.file_id = x.file_id WHERE {Where(f)} AND x.duplicate AND (k.g IS NULL OR k.g NOT IN (SELECT q.g FROM files y JOIN kin.main.fam q ON q.file_id = y.file_id WHERE NOT y.duplicate AND NOT y.deleted AND q.g IS NOT NULL AND {People(f).Replace("storage_id IN", "y.storage_id IN")}))";
            c.Exec($"CREATE TEMP TABLE hit AS {hits}"); if (!f.Families) c.Exec($"CREATE TABLE {t} AS SELECT file_id, holder AS who, true AS hit FROM hit");
            else c.Exec($"CREATE TABLE {t} AS SELECT m.file_id, h.holder AS who, hit.file_id IS NOT NULL AS hit FROM (SELECT {(f.Everyone ? "min(hit.holder)" : "hit.holder")} AS holder, k.fam FROM hit JOIN kin.main.fam k USING (file_id) GROUP BY {(f.Everyone ? "k.fam" : "hit.holder, k.fam")}) h JOIN kin.main.fam k ON k.fam = h.fam JOIN files m ON m.file_id = k.file_id LEFT JOIN hit ON hit.file_id = m.file_id{(f.Everyone ? "" : " AND hit.holder = h.holder")} WHERE hit.file_id IS NOT NULL OR NOT m.deleted{(f.Containers ? "" : " AND NOT m.container")}{(f.NumberedOnly ? " AND m.control IS NOT NULL" : "")}");
            c.Exec("DROP TABLE hit"); selKey = key; return selTable = t;
        }
    }
    public long Matches(InvFilter f) { using var c = Connect(); return c.Count($"SELECT count(*) FROM {Selected(f)} WHERE hit"); }
    public (long Records, long Mails, long Unread, long Utc, long Sent) MailInfo() { using var c = Connect(); using var r = c.Query("SELECT * FROM post.main.info"); r.Read(); return ((long)r[0], (long)r[1], (long)r[2], (long)r[3], (long)r[4]); }
    static string Lit(string s) => Q.Str((s ?? "").Replace("\0", ""));
    Workspace.TableResult Make(string sql, CancellationToken ct) { var t = "work.main.i" + Interlocked.Increment(ref seq); using var c = Connect(); c.Exec($"CREATE TABLE {t} AS {sql}", ct); return new(Connect, t); }
    public void Drop(Workspace.TableResult t) { if (t != null) try { using var c = Connect(); c.Exec("DROP TABLE IF EXISTS " + t.Table); } catch { } }
    /// Sizes count each stored file once per person, which is what a one-copy export would need.
    public Workspace.TableResult Custodians(bool all = false, string text = null, CancellationToken ct = default) => Make($"""
        WITH x AS (SELECT holder, count(*) AS n, count(control) AS k, sum(bytes)::BIGINT AS b FROM held WHERE NOT container AND NOT deleted GROUP BY 1), y AS (SELECT holder, count(*) AS n, count(control) AS k, sum(bytes)::BIGINT AS b FROM files WHERE NOT container AND NOT deleted GROUP BY 1), z AS (SELECT DISTINCT holder FROM files)
        SELECT holder AS "Name", coalesce(x.n, 0) AS "In All Custodians", coalesce(y.n, 0) AS "As Custodian", coalesce({(all ? "x" : "y")}.k, 0) AS "Numbered", {(all ? "x" : "y")}.b AS "Bytes" FROM z LEFT JOIN x USING (holder) LEFT JOIN y USING (holder){(string.IsNullOrWhiteSpace(text) ? "" : $" WHERE contains(lower(holder), lower({Lit(text.Trim())}))")} ORDER BY lower(holder)
        """, ct);
    /// How the deduplication records look, so that a reader can judge the rebuilt All Custodians values.
    public (long Links, long Primaries, long PrimariesNumbered, long Duplicates, long DuplicatesNumbered) Info() { using var c = Connect(); using var r = c.Query("SELECT * FROM info"); r.Read(); return ((long)r[0], (long)r[1], (long)r[2], (long)r[3], (long)r[4]); }
    string Where(InvFilter f, bool type = true) => (f.Everyone ? "true" : $"holder IN ({string.Join(", ", f.Custodians.Select(Lit).DefaultIfEmpty("NULL"))})") + $" AND NOT deleted{(f.Values().Length > 0 ? " AND " + People(f) : "")}{(f.Containers ? "" : " AND NOT container")}{(f.NumberedOnly ? " AND control IS NOT NULL" : "")}{(type && !string.IsNullOrEmpty(f.Type) ? $" AND ext = {Lit(f.Type)}" : "")}{(string.IsNullOrWhiteSpace(f.Text) ? "" : $" AND (contains(lower(coalesce(name, '')), lower({Lit(f.Text.Trim())})) OR contains(lower(coalesce(path, '')), lower({Lit(f.Text.Trim())})) OR contains(lower(coalesce(control, '')), lower({Lit(f.Text.Trim())})) OR contains(lower(all_custodians), lower({Lit(f.Text.Trim())})){(HasMail ? $" OR storage_id IN (SELECT storage_id FROM post.main.mail WHERE contains(lower(concat_ws(chr(10), email_from, email_to, cc, bcc, subject)), lower({Lit(f.Text.Trim())})))" : "")})")}";
    static string Tab(InvFilter f) => !f.All ? "files" : f.Everyone ? "(SELECT * FROM files WHERE NOT duplicate)" : "held";
    string From(InvFilter f) => f.Special ? $"(SELECT m.* REPLACE (s.who AS holder), s.hit FROM files m JOIN {Selected(f)} s ON s.file_id = m.file_id{(f.OneCopy && !f.Families ? " QUALIFY m.storage_id IS NULL OR row_number() OVER (PARTITION BY s.who, m.storage_id ORDER BY m.control IS NULL, m.file_id) = 1" : "")})" : f.OneCopy ? $"(SELECT * FROM {Tab(f)} WHERE {Where(f)} QUALIFY storage_id IS NULL OR row_number() OVER (PARTITION BY holder, storage_id ORDER BY control IS NULL, file_id) = 1)" : $"(SELECT * FROM {Tab(f)} WHERE {Where(f)})";
    public Workspace.TableResult Files(InvFilter f, CancellationToken ct = default) => Make($"SELECT control AS \"Control Number\", name AS \"File Name\", ext AS \"Type\", bytes AS \"Bytes\", custodian AS \"Custodian\", all_custodians AS \"All Custodians\", path AS \"Original Location\", parent_control AS \"Parent Control Number\", file_id AS \"File ID\"{(HasMail ? ", email_from AS \"Email From\", email_to AS \"Email To\", cc AS \"Email CC\", bcc AS \"Email BCC\", subject AS \"Email Subject\", sent AS \"Email Sent Date/Time\", CASE WHEN utc THEN 'UTC' WHEN sent IS NOT NULL THEN 'Not recorded' END AS \"Email Sent Time Zone\"" : "")}{(f.Special ? ", CASE WHEN hit THEN 'Match' ELSE 'Family' END AS \"Search Result\"" : "")} FROM {From(f)}{(HasMail ? " LEFT JOIN post.main.mail USING (storage_id)" : "")} ORDER BY holder, control NULLS LAST, file_id", ct);
    public List<(string Type, long Count)> Types(InvFilter f) { var l = new List<(string, long)>(); using var c = Connect(); using var r = c.Query($"SELECT ext, count(*) FROM {Tab(f)} WHERE {Where(f, false)} AND ext <> '' GROUP BY 1 ORDER BY 2 DESC, 1 LIMIT 200"); while (r.Read()) l.Add(((string)r[0], (long)r[1])); return l; }
    public (long Files, long Bytes) Total(InvFilter f) { using var c = Connect(); using var r = c.Query($"SELECT count(*), coalesce(sum(bytes), 0)::BIGINT FROM {From(f)}"); r.Read(); return ((long)r[0], (long)r[1]); }

    /// <summary>Finds stored files by path, without listing the archive: the path recorded in the database first, then the standard layout.</summary>
    public sealed class Locator
    {
        readonly string proc; readonly Dictionary<string, List<string>> dirs = []; readonly List<string> order = [];
        public Locator(string root)
        {
            foreach (var p in new[] { Path.Combine(root, "Invariant", "Processing"), Path.Combine(root, "Processing"), root }) if (Directory.Exists(p) && (proc == null || Path.GetFileName(proc) != "Processing")) proc = p; if (proc == null) throw new DirectoryNotFoundException($"The archive folder {root} cannot be opened. If it is on an external drive, connect the drive and try again.");
            foreach (var d in Directory.GetDirectories(proc)) { var n = Path.GetFileName(d); var l = Directory.GetDirectories(d).Where(x => Directory.Exists(Path.Combine(x, "SOURCE"))).ToList(); if (l.Count > 0) { dirs[n] = l; order.Add(n); } } if (order.Count == 0) throw new DirectoryNotFoundException($"No processed files were found under {proc}. Choose the main ARM archive folder.");
        }
        public bool Online => Directory.Exists(proc); public int Sources => order.Count;
        public string Find(long? id, string storedAs, string ext, string home, string own)
        {
            var s = (storedAs ?? "").Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries); int at = Array.FindLastIndex(s, x => x.Equals("Processing", StringComparison.OrdinalIgnoreCase)); if (at >= 0 && at < s.Length - 1) { var f = Path.Combine([proc, .. s[(at + 1)..]]); if (Inside(f) && File.Exists(f)) return f; }
            var tails = new List<string>(); int so = Array.FindLastIndex(s, x => x.Equals("SOURCE", StringComparison.OrdinalIgnoreCase)); if (so >= 0 && so < s.Length - 1) tails.Add(Path.Combine(s[(so + 1)..])); else if (s.Length > 0 && !(storedAs.StartsWith(@"\\") || storedAs.Contains(':'))) tails.Add(Path.Combine(s));
            if (id is long i) { var e = string.IsNullOrEmpty(ext) ? "" : "." + ext; var last = s.Length > 0 ? Path.GetExtension(s[^1]) : e; foreach (var g in new[] { (i / 2000).ToString(), (i / 2000).ToString("x") }.Distinct()) foreach (var x in new[] { last, e }.Distinct(StringComparer.OrdinalIgnoreCase)) tails.Add(Path.Combine(g, i + x)); }
            foreach (var d in new[] { home, own }.Concat(order).Where(x => x != null).Distinct()) if (dirs.TryGetValue(d, out var l)) foreach (var b in l) foreach (var t in tails) { var f = Path.Combine(b, "SOURCE", t); if (Inside(f) && File.Exists(f)) return f; } return null;
        }
        bool Inside(string f) => Path.GetFullPath(f).StartsWith(Path.GetFullPath(proc) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
    /// Tries a spread of files so that a wrong folder or layout shows up before an export starts.
    public (int Tried, int Found) Probe(string root, InvFilter f, CancellationToken ct) { var l = new Locator(root); int n = 0, ok = 0; using var c = Connect(); using var r = c.Query($"SELECT storage_id, stored_as, ext, home_ds, ds FROM {From(f)} USING SAMPLE reservoir(100 ROWS) REPEATABLE (7)", ct); while (r.Read()) { n++; if (l.Find(r[0] as long?, (string)r[1], (string)r[2], (string)r[3], (string)r[4]) != null) ok++; } return (n, ok); }

    /// <summary>Copies the chosen files to dest\custodian\. Running it again with the same choices continues where it stopped.</summary>
    public NativeResult Export(string root, string dest, InvFilter f, bool byControl, int perFolder, bool hash, IProgress<ImportProgress> p, CancellationToken ct)
    {
        if (NativeExport.Inside(dest, root)) throw new InvalidOperationException("Choose a destination outside the archive folder, so that the archive is not changed."); var loc = new Locator(root); var (total, bytes) = Total(f); Directory.CreateDirectory(dest);
        var report = Path.Combine(dest, $"custodian-export-report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"); long done = 0, had = 0, fail = 0, seen = 0, moved = 0; var buf = new byte[1 << 20]; var last = DateTime.MinValue; string cur = null, folder = null; var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase); long inFolder = 0; var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var w = new StreamWriter(report, false, new UTF8Encoding(true)); w.WriteLine("Control Number,Folder For,Custodian,All Custodians,Status,Exported File,Original File Name,Original Location,Parent Control Number,File ID,Parent File ID,Bytes,SHA-256,Matches Processing Hash,Archive File,Note"); static string V(object o) { var s = Fmt.Text(o) ?? ""; return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
        using var c = Connect(); using var r = c.Stream($"SELECT control, holder, name, path, parent_control, file_id, parent_id, bytes, sha, storage_id, stored_as, ext, home_ds, ds, custodian, all_custodians FROM {From(f)} ORDER BY holder, file_id", ct);
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested(); string ctl = (string)r[0], cust = (string)r[1], name = (string)r[2], dbSha = (string)r[8], ext = (string)r[11], note = null, sha = null, match = null, outRel = null, st; long id = (long)r[5]; seen++;
            if (cust != cur) { cur = cust; folder = NativeExport.Safe(cust); for (int k = 2; !folders.Add(folder); k++) folder = NativeExport.Safe(cust) + "_" + k; used.Clear(); inFolder = 0; }
            var from = loc.Find(r[9] as long?, (string)r[10], ext, (string)r[12], (string)r[13]); if (from == null && !loc.Online) throw new IOException("The archive drive was disconnected. Reconnect it, then run the export again with the same choices to continue.");
            // The name is settled even when the file is missing, so a repeated run gives every file the same name.
            var nameExt = Regex.Match(name ?? "", @"\.[A-Za-z0-9_~\-]{1,12}$").Value; var useExt = nameExt != "" ? nameExt : string.IsNullOrEmpty(ext) ? "" : "." + ext; var stem = byControl ? ctl ?? "FILE-" + id : string.IsNullOrWhiteSpace(name) ? "FILE-" + id : name[..^nameExt.Length]; if (byControl && ctl == null) note = "No control number; named by File ID."; var safe = NativeExport.Safe(stem); var outName = safe + useExt; if (!used.Add(outName)) { outName = $"{safe}_{id}{useExt}"; used.Add(outName); note = "Another file has this name; the File ID was added."; } var sub = perFolder > 0 ? (inFolder++ / perFolder + 1).ToString("00000") : "";
            if (from == null) { st = "Not found in archive"; fail++; }
            else
            {
                outRel = Path.Combine(folder, sub, outName); var to = Path.Combine(dest, outRel); try
                {
                    long size = new FileInfo(from).Length; Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to) && new FileInfo(to).Length == size) { had++; st = "Already exported"; if (hash) sha = NativeExport.Hash(to, buf, ct); } else if (File.Exists(to)) { fail++; st = "Not copied"; note = "A different file with this name is already in the destination."; } else { sha = NativeExport.CopyOne(from, to, size, hash, buf, ct); done++; st = "Exported"; }
                    if (sha != null) match = dbSha is { Length: 64 } ? dbSha == sha ? "Yes" : "No" : "Not recorded"; moved += size;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (!loc.Online) throw new IOException("The archive drive was disconnected. Reconnect it, then run the export again with the same choices to continue.", e); if (!Directory.Exists(dest)) throw new IOException("The destination drive was disconnected. Reconnect it, then run the export again to continue.", e); if ((e.HResult & 0xFFFF) is 112 or 39) throw new IOException("The destination drive is full. Free some space, then run the export again to continue.", e); fail++; st = "Failed"; note = e.Message; }
            }
            w.WriteLine(string.Join(',', new object[] { ctl, cust, r[14], r[15], st, outRel, name, r[3], r[4], id, r[6], r[7], sha, match, from == null ? null : Path.GetRelativePath(root, from), note }.Select(V))); if ((DateTime.Now - last).TotalMilliseconds > 150) { last = DateTime.Now; p?.Report(new("Exporting files", Math.Min(1, (double)seen / Math.Max(1, total)), $"{seen:N0} of {total:N0}, {Fmt.Bytes(moved)}")); }
        }
        return new(done, had, fail, report);
    }
    public void Dispose() { db.Dispose(); try { File.Delete(work); File.Delete(work + ".wal"); } catch { } }
}
