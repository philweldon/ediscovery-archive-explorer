using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
namespace ArmExplorer.Core;

public class BackupSet
{
    public string Name { get; set; } = ""; public List<string> Files { get; set; } = [];
    public string Role { get; set; } = "Database";
    public int ExpectedParts { get; set; } public List<int> MissingParts { get; set; } = [];
    public string OriginalDatabase { get; set; } public string WorkspaceName { get; set; } public string SqlVersion { get; set; } public string RelativityVersion { get; set; }
    public DateTime? BackupDate { get; set; } public long BackupBytes { get; set; } public long RestoredBytes { get; set; } public long DataBytes { get; set; }
    public bool? Encrypted { get; set; } public string EncryptionNote { get; set; } public string InfoSource { get; set; } = "File names only"; public bool HeaderVerified { get; set; } public int Position { get; set; } = 1;
    public List<BackupFile> LogicalFiles { get; set; } = [];
    public List<string> Problems { get; set; } = [];
    public bool Complete => MissingParts.Count == 0 && Files.Count > 0;
    public string PartsText => ExpectedParts > 1 ? $"{Files.Count} of {ExpectedParts} parts" : Files.Count == 1 ? "1 file" : $"{Files.Count} files";
}
public record BackupFile(string LogicalName, string Type, long Bytes);

/// <summary>
/// Finds and groups backup files. Uses names and the JSON/XML manifests that ARM writes; it never interprets the .bak format.
/// Authoritative header data comes from SQL Server itself (SqlEngine.Inspect).
/// </summary>
public static class ArchiveScanner
{
    static readonly Regex Part = new(@"^(?<b>.+?)[ _\-\.]*(?:part)?[ _\-]*(?<n>\d{1,3})[ _\-]*of[ _\-]*(?<t>\d{1,3})\.bak$", RegexOptions.IgnoreCase);
    static readonly Regex Simple = new(@"^(?<b>.+?)[ _\-\.](?:part|stripe|p)?[ _\-]*(?<n>\d{1,2})\.bak$", RegexOptions.IgnoreCase);

    public static List<BackupSet> Scan(IEnumerable<string> paths, CancellationToken ct = default)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
       
        foreach (var p in paths)
        {
            ct.ThrowIfCancellationRequested();
            if (Directory.Exists(p)) foreach (var f in Directory.EnumerateFiles(p, "*.bak", opts)) files.Add(Path.GetFullPath(f));
            else if (File.Exists(p))
            {
                files.Add(Path.GetFullPath(p));
                // One part selected: pull in its siblings so a set is never silently opened incomplete.
                var m = Part.Match(Path.GetFileName(p));
                if (m.Success) foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(p)), "*.bak")) { var k = Part.Match(Path.GetFileName(f)); if (k.Success && Same(k, m, "b") && Same(k, m, "t")) files.Add(Path.GetFullPath(f)); }
            }
            else throw new FileNotFoundException("Not found: " + p);
        }
        var sets = new List<BackupSet>(); var rest = new List<string>();
        foreach (var g in files.GroupBy(f => { var m = Part.Match(Path.GetFileName(f)); return m.Success ? (Path.GetDirectoryName(f) + "|" + m.Groups["b"].Value + "|" + m.Groups["t"].Value).ToLowerInvariant() : null; }))
        {
            if (g.Key == null) { rest.AddRange(g); continue; }
            var o = g.Select(f => (f, m: Part.Match(Path.GetFileName(f)))).Select(x => (x.f, n: int.Parse(x.m.Groups["n"].Value), t: int.Parse(x.m.Groups["t"].Value), b: x.m.Groups["b"].Value)).OrderBy(x => x.n).ToList();
            var s = new BackupSet { Name = o[0].b, Files = o.Select(x => x.f).ToList(), ExpectedParts = o[0].t, MissingParts = Enumerable.Range(1, o[0].t).Except(o.Select(x => x.n)).ToList() };
            if (!s.Complete) s.Problems.Add("Missing part(s) " + string.Join(", ", s.MissingParts) + $" of {s.ExpectedParts}. SQL Server cannot restore a striped backup unless every part is present.");
            sets.Add(s);
        }
        // name_1.bak, name_2.bak ... only treated as one set when numbering is contiguous from 1.
        foreach (var g in rest.GroupBy(f => { var m = Simple.Match(Path.GetFileName(f)); return m.Success ? (Path.GetDirectoryName(f) + "|" + m.Groups["b"].Value).ToLowerInvariant() : f; }))
        {
            var l = g.OrderBy(f => { var m = Simple.Match(Path.GetFileName(f)); return m.Success ? int.Parse(m.Groups["n"].Value) : 0; }).ToList();
            var nums = l.Select(f => Simple.Match(Path.GetFileName(f))).Where(m => m.Success).Select(m => int.Parse(m.Groups["n"].Value)).ToList();
            if (l.Count > 1 && nums.Count == l.Count && nums.SequenceEqual(Enumerable.Range(1, l.Count))) sets.Add(new BackupSet { Name = Simple.Match(Path.GetFileName(l[0])).Groups["b"].Value, Files = l, ExpectedParts = l.Count });
            else foreach (var f in l) sets.Add(new BackupSet { Name = Path.GetFileNameWithoutExtension(f), Files = [f], ExpectedParts = 1 });
        }
        foreach (var s in sets) { s.BackupBytes = s.Files.Sum(f => new FileInfo(f).Length); s.BackupDate = s.Files.Max(f => File.GetLastWriteTime(f)); Classify(s); Manifest(s); }
        return sets.OrderBy(s => s.Role == "Workspace" ? 0 : s.Role == "Database" ? 1 : 2).ThenBy(s => s.Name).ToList();
    }
    static bool Same(Match a, Match b, string g) => a.Groups[g].Value.Equals(b.Groups[g].Value, StringComparison.OrdinalIgnoreCase);
    static void Classify(BackupSet s) => s.Role = Regex.IsMatch(s.Name, @"^EDDS\d+", RegexOptions.IgnoreCase) ? "Workspace" : Regex.IsMatch(s.Name, @"^INV\d+", RegexOptions.IgnoreCase) ? "Processing (Invariant)" : "Database";

    static void Manifest(BackupSet s)
    {
        var dir = Path.GetDirectoryName(s.Files[0]);
        try
        {
            var mf = Path.Combine(dir, "database-manifest.json");
            if (File.Exists(mf))
            {
                using var d = JsonDocument.Parse(File.ReadAllText(mf)); var r = d.RootElement;
                string S(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var listed = r.TryGetProperty("backupFiles", out var bf) ? bf.EnumerateArray().Select(x => x.GetProperty("fileName").GetString()).ToList() : [];
                if (listed.Intersect(s.Files.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase).Any())
                {
                    s.OriginalDatabase = S("databaseName"); s.SqlVersion = S("sqlVersion"); s.RelativityVersion = S("relativityVersion"); s.InfoSource = "ARM database-manifest.json";
                    if (r.TryGetProperty("databaseFiles", out var df)) foreach (var x in df.EnumerateArray()) s.LogicalFiles.Add(new(x.GetProperty("logicalName").GetString(), x.GetProperty("typeDesc").GetString() == "LOG" ? "L" : "D", x.GetProperty("sizePages").GetInt64() * 8192));
                    s.RestoredBytes = s.LogicalFiles.Sum(x => x.Bytes); s.DataBytes = s.LogicalFiles.Where(x => x.Type == "D").Sum(x => x.Bytes);
                    var miss = listed.Except(s.Files.Select(Path.GetFileName), StringComparer.OrdinalIgnoreCase).ToList();
                    if (miss.Count > 0) s.Problems.Add("Listed in the ARM manifest but not found: " + string.Join(", ", miss));
                }
            }
        }
        catch (Exception e) when (e is JsonException or IOException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { s.Problems.Add("database-manifest.json could not be read: " + e.Message); }
        try
        {
            string xml = null; for (var p = new DirectoryInfo(dir); p != null && xml == null; p = p.Parent) { var c = Path.Combine(p.FullName, "ArchiveInformation.xml"); if (File.Exists(c)) xml = c; if (p.Parent == null || (new DirectoryInfo(dir).FullName.Length - p.FullName.Length) > 60) break; }
            if (xml != null)
            {
                var x = XDocument.Load(xml).Root; XElement E(params string[] n) { var e = x; foreach (var k in n) e = e?.Elements().FirstOrDefault(z => z.Name.LocalName == k); return e; }
                s.WorkspaceName = E("CaseInformation", "Name")?.Value;
                if (s.Role == "Workspace") { s.SqlVersion ??= E("Version", "SQLVersion")?.Value; s.RelativityVersion ??= E("Version", "RelativityVersion")?.Value; s.OriginalDatabase ??= E("DatabaseInfo", "Name")?.Value; }
                if (s.Role == "Workspace" && bool.TryParse(E("DatabaseEncryptionInfo", "DatabaseIsEncrypted")?.Value, out var enc)) s.Encrypted = enc;
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or IOException or UnauthorizedAccessException) { s.Problems.Add("ArchiveInformation.xml could not be read: " + e.Message); }
    }

    public static async Task<string> Sha256(string file, IProgress<long> progress, CancellationToken ct)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); var buf = new byte[1 << 20];
        await using var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.SequentialScan | FileOptions.Asynchronous);
        int n; while ((n = await f.ReadAsync(buf, ct)) > 0) { h.AppendData(buf, 0, n); progress?.Report(n); }
        return Convert.ToHexStringLower(h.GetHashAndReset());
    }
}
