using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace ArmExplorer.Core;

/// <summary>
/// Reads an ARM archive that has no usable database backup. The audit export is line-delimited JSON; it names custodians (Entity
/// objects), processing data sources with their custodian and source path, and documents that were acted on. Record layout was taken
/// from the audit log in an archive. Anything not recorded in the audit log is, by nature, absent here.
/// </summary>
public static class ArchiveFiles
{
    public static string FindRoot(string path)
    {
        var d = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path).Directory; for (int i = 0; d != null && i < 4; i++, d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "ArchiveInformation.xml")) || Directory.Exists(Path.Combine(d.FullName, "Audit"))) return d.FullName;
        if (Directory.Exists(path)) try { var l = Directory.GetDirectories(path).Where(x => File.Exists(Path.Combine(x, "ArchiveInformation.xml"))).ToList(); if (l.Count == 1) return l[0]; } catch (UnauthorizedAccessException) { } return null;
    }
    public static bool HasAudit(string root) { var a = Path.Combine(root, "Audit"); return Directory.Exists(a) && Directory.EnumerateFiles(a, "*.*", SearchOption.AllDirectories).Any(); }
    static string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : v.ToString() : null;
    static JsonElement G(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) ? v : default;
    /// XML converted to JSON holds a single child as an object and several as an array.
    static IEnumerable<JsonElement> Items(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray() : e.ValueKind == JsonValueKind.Object ? [e] : [];
    static long? L(string s) => long.TryParse(s, out var v) ? v : null; static string Clean(string p) => p == null ? null : Regex.Replace(p, @"(?<!^)\\{2,}", @"\").Replace(@"\\\\", @"\\");
    static object Time(string s) => DateTimeOffset.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t.UtcDateTime : null;

    public static ImportReport Build(string root, string target, string temp, int memoryMb, IProgress<ImportProgress> p, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); var notes = new List<string>(); long events = 0, bad = 0, skipped = 0, files = 0; bool ok = false; File.Delete(target);
        try
        {
            using (var db = new DuckDb(target, false, memoryMb, temp)) using (var c = db.Connect())
            {
                c.Exec("CREATE TABLE \"AuditEvents\"(\"TimeUtc\" TIMESTAMP, \"Action\" VARCHAR, \"ObjectType\" VARCHAR, \"ObjectArtifactID\" BIGINT, \"ObjectName\" VARCHAR, \"UserName\" VARCHAR, \"UserID\" BIGINT)");
                c.Exec("CREATE TABLE \"ArchiveFiles\"(\"Folder\" VARCHAR, \"FileName\" VARCHAR, \"Extension\" VARCHAR, \"Bytes\" BIGINT, \"Section\" VARCHAR)"); c.Exec("CREATE TABLE \"ArchiveInformation\"(\"Item\" VARCHAR, \"Value\" VARCHAR)");
                using (var c2 = db.Connect()) using (var a = c.Appender("AuditEvents")) 
                {
                    c2.Exec("CREATE TEMP TABLE ev(name VARCHAR, id BIGINT, source VARCHAR, ds BIGINT, dsname VARCHAR, path VARCHAR, t TIMESTAMP)"); using (var e = c2.Appender("ev"))
                    {
                        void Ev(string name, long? id, string src, long? ds, string dn, string path, object t) { if (string.IsNullOrWhiteSpace(name) && path == null) return; e.Add(string.IsNullOrWhiteSpace(name) ? null : name.Trim()); e.Add(id); e.Add(src); e.Add(ds); e.Add(dn); e.Add(Clean(path)); e.Add(t); e.EndRow(); }
                        var dir = Path.Combine(root, "Audit"); var list = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.*", SearchOption.AllDirectories).Where(f => Regex.IsMatch(f, @"\.(txt|json|jsonl|zip|gz)$", RegexOptions.IgnoreCase)).OrderBy(f => f).ToList() : []; long total = Math.Max(1, list.Sum(f => new FileInfo(f).Length)), done = 0;
                        if (list.Count == 0) notes.Add("This archive has no audit files, so custodians cannot be read from the audit log.");
                        foreach (var f in list)
                        {
                            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan); var streams = new List<Func<Stream>>(); ZipArchive z = null;
                            if (f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) { z = new ZipArchive(fs); foreach (var x in z.Entries) if (x.Length > 0) streams.Add(x.Open); } else if (f.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)) streams.Add(() => new GZipStream(fs, CompressionMode.Decompress)); else streams.Add(() => fs);
                            foreach (var open in streams)
                            {
                                using var r = new StreamReader(open(), Encoding.UTF8, true, 1 << 16); string line; bool first = true; while ((line = r.ReadLine()) != null)
                                {
                                    if (string.IsNullOrWhiteSpace(line)) continue; JsonDocument d; try { d = JsonDocument.Parse(line); } catch (JsonException) { if (first) { skipped++; break; } bad++; continue; }
                                    using (d) { var o = d.RootElement; if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("ObjectType", out _)) { if (first) { skipped++; break; } bad++; continue; } first = false; Row(o); } if (++events % 20000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new("Reading audit log", Math.Min(1, (double)(done + (z == null && fs.CanSeek ? fs.Position : 0)) / total), $"{events:N0} events")); }
                                }
                            }
                            z?.Dispose(); done += new FileInfo(f).Length;
                        }
                        void Row(JsonElement o)
                        {
                            string type = S(o, "ObjectType"), act = S(o, "ActionName"), name = S(o, "Name"); var id = L(S(o, "ArtifactID")); var t = Time(S(o, "TimeStamp")); a.Add(t); a.Add(act); a.Add(type); a.Add(id); a.Add(name); a.Add(S(o, "UserName")); a.Add(L(S(o, "UserID"))); a.EndRow();
                            if (type is "Entity" or "Custodian") Ev(name, id, "Custodian record", null, null, null, t); var det = G(o, "Details"); JsonDocument own = null; if (det.ValueKind == JsonValueKind.String && det.GetString() is { Length: > 1 } ds && ds[0] == '{') try { own = JsonDocument.Parse(ds); det = own.RootElement; } catch (JsonException) { }
                            using (own)
                            {
                                var el = G(det, "auditElement"); bool src = type == "ProcessingDataSource";
                                if (src) { string cu = null, path = null; foreach (var i in Items(G(G(el, "run"), "item"))) { var n = S(i, "@name"); var v = S(i, "object") ?? S(i, "#text"); if (n == null) continue; if (n.EndsWith("- Custodian", StringComparison.OrdinalIgnoreCase)) cu = v; else if (n.EndsWith("- Source path", StringComparison.OrdinalIgnoreCase)) path = v; } Ev(cu, null, "Processing data source", id, name, path, t); }
                                foreach (var i in Items(G(el, "field"))) if (S(i, "@name") is { } n && Regex.IsMatch(n, @"^(All |DeDuped )?Custodians?$", RegexOptions.IgnoreCase)) foreach (var (nk, vk) in new[] { ("newValueName", "newValue"), ("oldValueName", "oldValue") }) if (S(i, nk) is { Length: > 0 } nm) Ev(nm, L(S(i, vk)), src ? "Processing data source" : type + " field change", src ? id : null, src ? name : null, null, t);
                            }
                        }
                        e.Close();
                    }
                    a.Close();
                    // One row per person. An ID recorded anywhere for a name is used for that name.
                    c2.Exec("CREATE TABLE \"Custodians\" AS SELECT name AS \"Name\", max(id) AS \"ArtifactID\", string_agg(DISTINCT source, '; ' ORDER BY source) AS \"Seen In\", count(DISTINCT ds) AS \"Data Sources\", min(t) AS \"First Seen Utc\", max(t) AS \"Last Seen Utc\" FROM ev WHERE name IS NOT NULL GROUP BY name ORDER BY name");
                    c2.Exec("CREATE TABLE \"DataSources\" AS SELECT ds AS \"ArtifactID\", max(dsname) AS \"Data Source\", string_agg(DISTINCT name, '; ' ORDER BY name) AS \"Custodian\", string_agg(DISTINCT path, '; ' ORDER BY path) AS \"Source Path\", min(t) AS \"First Seen Utc\", max(t) AS \"Last Seen Utc\" FROM ev WHERE ds IS NOT NULL GROUP BY ds ORDER BY ds");
                }
                c.Exec("CREATE TABLE \"DocumentsSeen\" AS SELECT \"ObjectArtifactID\" AS \"ArtifactID\", arg_max(\"ObjectName\", \"TimeUtc\") AS \"Name\", count(*) AS \"Events\", min(\"TimeUtc\") AS \"First Seen Utc\", max(\"TimeUtc\") AS \"Last Seen Utc\" FROM \"AuditEvents\" WHERE \"ObjectType\" = 'Document' AND \"ObjectArtifactID\" > 0 GROUP BY 1 ORDER BY 1", ct);
                using (var a = c.Appender("ArchiveFiles")) { foreach (var f in new DirectoryInfo(root).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })) { var rel = Path.GetRelativePath(root, f.DirectoryName); var top = rel.Split('\\', '/')[0]; a.Add(rel); a.Add(f.Name); a.Add(f.Extension.TrimStart('.').ToLowerInvariant()); a.Add(f.Length); a.Add(top == "." ? "(archive root)" : top); a.EndRow(); if (++files % 5000 == 0) { ct.ThrowIfCancellationRequested(); p?.Report(new("Listing archive files", -1, $"{files:N0} files")); } } a.Close(); }
                c.Exec("CREATE VIEW \"FilesBySection\" AS SELECT \"Section\", \"Extension\", count(*) AS \"Files\", sum(\"Bytes\")::BIGINT AS \"Bytes\" FROM \"ArchiveFiles\" GROUP BY ALL ORDER BY 3 DESC");
                using (var a = c.Appender("ArchiveInformation")) { try { var x = Path.Combine(root, "ArchiveInformation.xml"); if (File.Exists(x)) foreach (var e in XDocument.Load(x).Root.Descendants().Where(e => !e.HasElements && e.Value != "" && !e.Ancestors().Any(y => y.Name.LocalName is "Users" or "Groups"))) { a.Add(string.Join(" > ", e.AncestorsAndSelf().Reverse().Skip(1).Select(y => y.Name.LocalName))); a.Add(e.Value); a.EndRow(); } } catch (System.Xml.XmlException e) { notes.Add("ArchiveInformation.xml could not be read: " + e.Message); } a.Close(); }
                long cu = c.Count("SELECT count(*) FROM \"Custodians\""), docs = c.Count("SELECT count(*) FROM \"DocumentsSeen\""); var span = c.Scalar("SELECT strftime(min(\"TimeUtc\"), '%d %b %Y') || ' to ' || strftime(max(\"TimeUtc\"), '%d %b %Y') FROM \"AuditEvents\"");
                notes.Insert(0, "Read from the archive's own files, without a database. " + (events == 0 ? "No audit events were found." : $"{events:N0} audit events from {span} name {cu:N0} custodians and {docs:N0} documents.") + " Custodians or documents with no activity in that period will not appear, so do not treat this as a complete list."); if (bad > 0) notes.Add($"{bad:N0} audit lines could not be read."); c.Exec("CHECKPOINT"); ok = true; return new(docs, cu, events, notes, sw.Elapsed);
            }
        }
        finally { if (!ok) try { File.Delete(target); File.Delete(target + ".wal"); } catch { } }
    }
}
