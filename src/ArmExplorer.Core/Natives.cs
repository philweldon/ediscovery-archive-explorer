using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public record NativeItem(string Control, long? ArtifactId, string Location, string OriginalName);
public record NativeSummary(long Documents, long Ready, long NotInArchive, long Ambiguous, long NoRecord, long Renamed, long Bytes);
public record NativeResult(long Copied, long AlreadyThere, long Failed, string Report);

/// <summary>
/// Copies native files out of an archive, named by control number. The database records the path each file had on the original server;
/// the archive holds the same file under a different root. A file is accepted only when the end of the two paths agrees well enough to
/// be unique. Anything uncertain is reported and not copied.
/// </summary>
public sealed class NativeExport : IDisposable
{
    readonly DuckDb db; readonly DuckConn c; readonly string work; public NativeSummary Summary { get; private set; }
    public NativeExport(string temp) { Directory.CreateDirectory(temp); work = Path.Combine(temp, $"work_{Guid.NewGuid():N}.duckdb"); db = new DuckDb(work, false, 0, temp); c = db.Connect(); c.Exec("CREATE TABLE items(n BIGINT, control VARCHAR, art BIGINT, loc VARCHAR, orig VARCHAR, key VARCHAR)"); c.Exec("CREATE TABLE files(rel VARCHAR, key VARCHAR, bytes BIGINT)"); }
    static string[] Seg(string p) => p.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries); static string Last(string p) { var s = Seg(p); return s.Length == 0 ? "" : s[^1].ToLowerInvariant(); }

    /// <param name="wanted">Documents asked for. Those without a file record are listed in the report. Null when every record is wanted.</param>
    public NativeSummary Prepare(string root, IEnumerable<NativeItem> items, IEnumerable<(long Id, string Control)> wanted, int perFolder, IProgress<ImportProgress> p, CancellationToken ct)
    {
        long n = 0; using (var a = c.Appender("files")) { foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })) { a.Add(Path.GetRelativePath(root, f.FullName)); a.Add(f.Name.ToLowerInvariant()); a.Add(f.Length); a.EndRow(); if (++n % 5000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new("Listing archive files", -1, $"{n:N0} files")); } } a.Close(); }
        c.Exec("CREATE TABLE want(id BIGINT, control VARCHAR)"); if (wanted != null) { using var a = c.Appender("want"); foreach (var (id, ctl) in wanted) { a.Add(id); a.Add(ctl); a.EndRow(); } a.Close(); }
        n = 0; using (var a = c.Appender("items")) { foreach (var i in items) { a.Add(++n); a.Add(i.Control); a.Add(i.ArtifactId); a.Add(i.Location); a.Add(i.OriginalName); a.Add(Last(i.Location ?? "")); a.EndRow(); if (n % 20000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new("Reading file records", -1, $"{n:N0} records")); } } a.Close(); }
        if (wanted != null) { c.Exec("CREATE TABLE i2 AS SELECT i.n, coalesce(nullif(w.control, ''), i.control) AS control, i.art, i.loc, i.orig, i.key FROM items i JOIN want w ON w.id = i.art", ct); c.Exec("DROP TABLE items"); c.Exec("ALTER TABLE i2 RENAME TO items"); }
        c.Exec("CREATE TABLE plan(n BIGINT, control VARCHAR, art BIGINT, loc VARCHAR, orig VARCHAR, rel VARCHAR, bytes BIGINT, status VARCHAR, detail VARCHAR)");
        using (var c2 = db.Connect()) using (var a = c.Appender("plan"))
        {
            using var r = c2.Stream("SELECT i.n, i.control, i.art, i.loc, i.orig, f.rel, f.bytes FROM items i LEFT JOIN files f ON f.key = i.key AND i.key <> '' ORDER BY i.n", ct); object[] cur = null; string best = null; long size = 0; int top = 0, ties = 0, seen = 0; long k = 0;
            void Flush()
            {
                if (cur == null) return; string st, de = null; var loc = (string)cur[3]; int need = Seg(loc ?? "").Length is var len && Unique(Last(loc ?? "")) ? 1 : Math.Min(3, Math.Max(2, len));
                if (string.IsNullOrEmpty(loc)) { st = "No file recorded"; } else if (seen == 0) { st = "Not in archive"; de = "No file with this name is in the archive folder."; } else if (top < need) { st = "Not in archive"; de = "Files with this name exist, but in folders that do not match the recorded path."; best = null; } else if (ties > 1) { st = "Ambiguous"; de = $"{ties} files match the recorded path equally well."; best = null; } else st = "Ready";
                foreach (var v in new object[] { cur[0], cur[1], cur[2], loc, cur[4], st == "Ready" ? best : null, st == "Ready" ? size : null, st, de }) a.Add(v); a.EndRow(); if (++k % 20000 == 0) p?.Report(new("Matching files", Math.Min(1, (double)k / Math.Max(1, n)), $"{k:N0}"));
            }
            while (r.Read()) { var row = r.Row(); if (cur == null || (long)row[0] != (long)cur[0]) { Flush(); cur = row; best = null; top = ties = seen = 0; } if (row[5] is string rel) { seen++; int s = Common((string)row[3], rel); if (s > top) { top = s; ties = 1; best = rel; size = (long)row[6]; } else if (s == top) ties++; } } Flush(); a.Close();
        }
        c.Exec("INSERT INTO plan SELECT 9000000000000 + row_number() OVER (), w.control, w.id, NULL, NULL, NULL, NULL, 'No file recorded', 'The database has no native file record for this document.' FROM want w WHERE w.id NOT IN (SELECT art FROM plan WHERE art IS NOT NULL)", ct);
        // Names: control number plus original extension. Repeats get _2, _3 so that nothing is overwritten.
        c.Exec("CREATE TABLE named(n BIGINT, name VARCHAR, note VARCHAR)"); using (var c2 = db.Connect()) using (var a = c.Appender("named"))
        { using var r = c2.Stream("SELECT n, control, art, loc, orig, rel FROM plan WHERE status = 'Ready' ORDER BY control, art, n", ct); while (r.Read()) { var ctl = Fmt.Text(r[1]); string note = null; if (string.IsNullOrWhiteSpace(ctl)) { ctl = "ArtifactID_" + (Fmt.Text(r[2]) ?? Fmt.Text(r[0])); note = "No control number; named by ArtifactID."; } var safe = Safe(ctl); if (safe != ctl) note = "Characters not allowed in Windows file names were replaced."; a.Add(r[0]); a.Add(safe + Ext((string)r[4], (string)r[3], (string)r[5])); a.Add(note); a.EndRow(); } a.Close(); }
        c.Exec($"CREATE TABLE final AS SELECT p.*, CASE WHEN x.k > 1 THEN regexp_replace(x.name, '(\\.[^.]*)?$', '_' || x.k || '\\1') ELSE x.name END AS out_name, CASE WHEN x.k > 1 THEN concat_ws(' ', x.note, 'Another file has this control number; a number was added.') ELSE x.note END AS note, {(perFolder > 0 ? $"lpad(CAST((row_number() OVER (ORDER BY x.name NULLS LAST, p.n) - 1) // {perFolder} + 1 AS VARCHAR), 5, '0')" : "''")} AS folder FROM plan p LEFT JOIN (SELECT n, name, note, row_number() OVER (PARTITION BY lower(name) ORDER BY n) AS k FROM named) x ON x.n = p.n", ct);
        // A generated _2 name could equal a real control number; such rows fall back to the ArtifactID or record number.
        c.Exec("UPDATE final SET out_name = regexp_replace(out_name, '(\\.[^.]*)?$', '_id' || coalesce(art, n) || '_' || n || '\\1') WHERE n IN (SELECT n FROM (SELECT n, row_number() OVER (PARTITION BY folder, lower(out_name) ORDER BY n) AS k FROM final WHERE out_name IS NOT NULL) WHERE k > 1)", ct);
        long N(string w) => c.Count("SELECT count(*) FROM final WHERE " + w); return Summary = new(N("true"), N("status='Ready'"), N("status='Not in archive'"), N("status='Ambiguous'"), N("status='No file recorded'"), N("note IS NOT NULL"), c.Count("SELECT coalesce(sum(bytes),0)::BIGINT FROM final WHERE status='Ready'"));
    }
    /// GUID-style names are unique on their own; short names such as 12.eml need their parent folders to agree as well.
    static bool Unique(string name) => Regex.IsMatch(name, @"[0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12}", RegexOptions.IgnoreCase);
    public static int Common(string a, string b) { var x = Seg(a ?? ""); var y = Seg(b ?? ""); int n = 0; while (n < x.Length && n < y.Length && x[^(n + 1)].Equals(y[^(n + 1)], StringComparison.OrdinalIgnoreCase)) n++; return n; }
    static string Ext(params string[] from) { foreach (var f in from) if (!string.IsNullOrEmpty(f) && Regex.Match(f, @"\.([A-Za-z0-9_~\-]{1,12})\s*$") is { Success: true } m) return "." + m.Groups[1].Value; return ""; }
    public static string Safe(string s) { var b = new StringBuilder(); foreach (var ch in s.Trim()) b.Append(ch < 32 || "<>:\"/\\|?*".Contains(ch) ? '_' : ch); var r = b.ToString().TrimEnd('.', ' '); if (Regex.IsMatch(r, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) r = "_" + r; return r.Length > 150 ? r[..150] : r.Length == 0 ? "_" : r; }

    /// <summary>Copies the matched files. Stopping and running again continues: files already there with the right size are kept.</summary>
    public NativeResult Copy(string root, string dest, bool hash, IProgress<ImportProgress> p, CancellationToken ct)
    {
        if (Inside(dest, root)) throw new InvalidOperationException("Choose a destination outside the archive folder, so that the archive is not changed."); Directory.CreateDirectory(dest); if (Disk.Free(dest) is { } fr && fr < Summary.Bytes) throw new IOException($"The export needs {Fmt.Bytes(Summary.Bytes)}, but only {Fmt.Bytes(fr)} is free in {dest}.");
        var report = Path.Combine(dest, $"native-export-report_{DateTime.Now:yyyyMMdd_HHmmss}.csv"); long done = 0, bytes = 0, had = 0, fail = 0; long total = Math.Max(1, Summary.Bytes); var buf = new byte[1 << 20]; var last = DateTime.MinValue;
        using var w = new StreamWriter(report, false, new UTF8Encoding(true)); w.WriteLine("Control Number,ArtifactID,Status,Exported File,Original File Name,Archive File,Recorded Location,Bytes,SHA-256,Note"); static string V(object o) { var s = Fmt.Text(o) ?? ""; return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; }
        using var c2 = db.Connect(); using var r = c2.Stream("SELECT control, art, status, folder, out_name, orig, rel, loc, bytes, note, detail FROM final ORDER BY status <> 'Ready', out_name, n", ct);
        while (r.Read())
        {
            ct.ThrowIfCancellationRequested(); string st = (string)r[2], outRel = null, sha = null, note = (string)r[9] ?? (string)r[10]; if (st == "Ready")
            {
                outRel = Path.Combine((string)r[3], (string)r[4]); var to = Path.Combine(dest, outRel); var from = Path.Combine(root, (string)r[6]); long size = (long)r[8];
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(to)); if (File.Exists(to) && new FileInfo(to).Length == size) { had++; st = "Already exported"; if (hash) sha = Hash(to, buf, ct); } else if (File.Exists(to)) { fail++; st = "Not copied"; note = "A different file with this name is already in the destination."; }
                    else { sha = CopyOne(from, to, size, hash, buf, ct); done++; st = "Exported"; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { if (e is IOException && (e.HResult & 0xFFFF) is 112 or 39) throw new IOException("The destination drive is full. Free some space or choose another drive, then run the export again to continue.", e); fail++; st = "Failed"; note = e.Message; } bytes += size;
                if ((DateTime.Now - last).TotalMilliseconds > 150) { last = DateTime.Now; p?.Report(new("Exporting natives", Math.Min(1, (double)bytes / total), $"{done + had:N0} of {Summary.Ready:N0}, {Fmt.Bytes(bytes)} of {Fmt.Bytes(Summary.Bytes)}")); }
            }
            w.WriteLine(string.Join(',', new object[] { r[0], r[1], st, outRel, r[5], r[6], r[7], r[8], sha, note }.Select(V)));
        }
        return new(done, had, fail, report);
    }
    internal static bool Inside(string child, string parent) { static string F(string s) => Path.GetFullPath(s).TrimEnd('\\', '/') + Path.DirectorySeparatorChar; return F(child).StartsWith(F(parent), StringComparison.OrdinalIgnoreCase); }
    internal static string Hash(string f, byte[] buf, CancellationToken ct) { using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); using var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1); int n; while ((n = s.Read(buf)) > 0) { ct.ThrowIfCancellationRequested(); h.AppendData(buf, 0, n); } return Convert.ToHexStringLower(h.GetHashAndReset()); }
    internal static string CopyOne(string from, string to, long size, bool hash, byte[] buf, CancellationToken ct)
    {
        var tmp = to + ".partial"; try
        {
            using var h = hash ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null; using (var i = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan)) using (var o = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1)) { int n; while ((n = i.Read(buf)) > 0) { ct.ThrowIfCancellationRequested(); o.Write(buf, 0, n); h?.AppendData(buf, 0, n); } }
            if (new FileInfo(tmp).Length != size) throw new IOException("The copy does not have the expected size."); var sha = h == null ? null : Convert.ToHexStringLower(h.GetHashAndReset()); if (hash && Hash(tmp, buf, ct) != sha) throw new IOException("The copy does not match the original (SHA-256)."); File.SetLastWriteTimeUtc(tmp, File.GetLastWriteTimeUtc(from)); File.Move(tmp, to); return sha;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
    public void Dispose() { c.Dispose(); db.Dispose(); try { File.Delete(work); File.Delete(work + ".wal"); } catch { } }

    // ---- where names and locations come from ----
    public record FileTable(string Sql, string Doc, string Loc, string Name, string Type, List<(long Type, long Count)> Types);
    /// Relativity's File table, if this database has one with the expected columns.
    public static FileTable FindFileTable(ISourceDb s, CancellationToken ct = default)
    {
        foreach (var t in s.Tables(ct).Where(t => !t.IsView && t.Name.Equals("File", StringComparison.OrdinalIgnoreCase))) { var l = s.Columns(ct).Where(c => c.Schema == t.Schema && c.Table == t.Name).ToList(); string C(string n) => l.FirstOrDefault(c => c.Name.Equals(n, StringComparison.OrdinalIgnoreCase))?.Name; var (d, o, n, y) = (C("DocumentArtifactID"), C("Location"), C("Filename"), C("Type")); if (d == null || o == null) continue; return new(t.Sql, d, o, n, y, y == null ? [] : s.Query($"SELECT {Q.Id(y)}, SUM(CAST(1 AS bigint)) FROM {t.Sql} GROUP BY {Q.Id(y)}", ct).Where(r => r[0] != null).Select(r => (Convert.ToInt64(r[0]), Convert.ToInt64(r[1]))).OrderBy(x => x.Item1).ToList()); } return null;
    }
    public static IEnumerable<NativeItem> FromFileTable(ISourceDb s, FileTable f, long type, CancellationToken ct) => s.Query($"SELECT {Q.Id(f.Doc)}, {Q.Id(f.Loc)}, {(f.Name == null ? "NULL" : Q.Id(f.Name))} FROM {f.Sql}{(f.Type == null ? "" : $" WHERE {Q.Id(f.Type)} = {type}")}", ct).Select(r => new NativeItem(null, r[0] == null ? null : Convert.ToInt64(r[0]), r[1] as string, r[2] as string));
    public static IEnumerable<NativeItem> FromTable(ISourceDb s, string table, string control, string location, string name, CancellationToken ct) { var i = table.IndexOf('.'); return s.Query($"SELECT {Q.Id(control)}, {Q.Id(location)}, {(name == null ? "NULL" : Q.Id(name))} FROM {Q.Id(table[..i])}.{Q.Id(table[(i + 1)..])}", ct).Select(r => new NativeItem(Fmt.Text(r[0]), null, Fmt.Text(r[1]), Fmt.Text(r[2]))); }
}
