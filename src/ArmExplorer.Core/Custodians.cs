using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public record CustodianValue(string Value, string Id, long? Records);
/// <summary>One place in the database that refers to custodians. Pending means the table is large and is only read on request.</summary>
public class CustodianFinding
{
    public string Location { get; set; } public string What { get; set; } public string Strength { get; set; } public long Rows { get; set; } public bool Pending { get; set; } public string Explain { get; set; } public List<CustodianValue> Values { get; set; } = [];
    public string Table { get; set; } public string Column { get; set; }
    public string State => Pending ? "Not read yet (large)" : Values.Count == 0 ? "No values" : Values.Count == CustodianFinder.MaxValues ? $"First {Values.Count:N0} values" : $"{Values.Count:N0} values";
}

/// <summary>
/// Looks for custodians in a database whose layout is not known in advance, such as a processing (Invariant) database.
/// It reports what the names, values and decodable content of the database show, and labels weaker clues as possible only.
/// </summary>
public sealed class CustodianFinder(ISourceDb src, long autoLimit = 2_000_000)
{
    public const int MaxValues = 50_000; const int SmallTable = 200_000;
    static readonly Regex Strong = new("custod", RegexOptions.IgnoreCase), Weak = new(@"(^|_)(data)?owner(name|id)?$|^entit(y|ies)(name|id|artifactid)?$", RegexOptions.IgnoreCase), PathCol = new("path|location|folder|directory", RegexOptions.IgnoreCase), NameCol = new("name|custod|display", RegexOptions.IgnoreCase), IdCol = new("id$|key$", RegexOptions.IgnoreCase);
    static bool Text(ColumnInfo c) => Regex.IsMatch(c.Type, @"^(n?varchar|n?char|sysname)", RegexOptions.IgnoreCase); static bool LongText(ColumnInfo c) => Regex.IsMatch(c.Type, @"^(n?text|xml)$", RegexOptions.IgnoreCase); static bool Int(ColumnInfo c) => Regex.IsMatch(c.Type, @"^(big|small|tiny)?int(eger)?$|^uniqueidentifier$", RegexOptions.IgnoreCase); static bool Bin(ColumnInfo c) => Regex.IsMatch(c.Type, @"^(varbinary|binary|image|blob)", RegexOptions.IgnoreCase);
    readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase); public List<string> Log { get; } = [];

    public List<CustodianFinding> Find(IProgress<ImportProgress> p = null, CancellationToken ct = default)
    {
        var tables = src.Tables(ct); var cols = src.Columns(ct).ToLookup(c => c.Schema + "." + c.Table, StringComparer.OrdinalIgnoreCase); var found = new List<CustodianFinding>(); int n = 0;
        // 1. Tables that are themselves lists of custodians. Read first: they supply names for ID columns elsewhere.
        foreach (var t in tables.Where(t => Strong.IsMatch(t.Name)))
        {
            var l = cols[t.Full].ToList(); var nm = l.Where(Text).OrderBy(c => Strong.IsMatch(c.Name) && NameCol.IsMatch(c.Name) ? 0 : NameCol.IsMatch(c.Name) ? 1 : 2).FirstOrDefault(); if (nm == null) continue;
            var id = l.Where(Int).OrderBy(c => c.IsKey ? 0 : 1).ThenBy(c => Strong.IsMatch(c.Name) ? 0 : 1).ThenBy(c => IdCol.IsMatch(c.Name) ? 0 : 1).FirstOrDefault(); var f = new CustodianFinding { Table = t.Full, Column = nm.Name, Location = $"{t.Full}.{nm.Name}", What = "Custodian table", Strength = "Strong", Rows = t.Rows, Explain = "The table's name refers to custodians." };
            if (t.IsView || t.Rows > autoLimit) f.Pending = true;
            else foreach (var r in src.Query($"SELECT {(id == null ? "NULL" : Q.Id(id.Name))}, {Q.Id(nm.Name)} FROM {t.Sql}", ct)) { var i = Fmt.Text(r[0]); var v = Fmt.Text(r[1]); if (string.IsNullOrWhiteSpace(v)) continue; if (i != null) names.TryAdd(i, v); if (f.Values.Count < MaxValues && !f.Values.Any(x => x.Value == v && x.Id == i)) f.Values.Add(new(v, i, null)); }
            found.Add(f);
        }
        // 2. Columns named for custodians in any table.
        foreach (var t in tables) foreach (var c in cols[t.Full])
        {
            bool s = Strong.IsMatch(c.Name); if (!s && !Weak.IsMatch(c.Name) || !(Text(c) || Int(c)) || found.Any(f => f.Table == t.Full && f.Column == c.Name) || Int(c) && found.Any(f => f.Table == t.Full && f.What == "Custodian table")) continue; ct.ThrowIfCancellationRequested(); p?.Report(new("Reading custodian columns", -1, $"{t.Full}.{c.Name}"));
            var f = new CustodianFinding { Table = t.Full, Column = c.Name, Location = $"{t.Full}.{c.Name}", What = Text(c) ? "Custodian column" : "Custodian ID column", Strength = s ? "Strong" : "Possible", Rows = t.Rows, Explain = s ? "The column's name refers to custodians." : "The column's name suggests an owner or entity, which may or may not be a custodian." }; if (t.IsView || t.Rows > autoLimit) f.Pending = true; else Read(f, ct); found.Add(f);
        }
        // 3. Values and settings in small tables that mention custodians, and source folders, which are often named after people.
        foreach (var t in tables.Where(t => !t.IsView))
        {
            ct.ThrowIfCancellationRequested(); p?.Report(new("Searching table contents", (double)n++ / tables.Count, t.Full)); var l = cols[t.Full].Where(c => Text(c) || LongText(c)).ToList(); if (t.Rows <= SmallTable && t.Rows != 0 && l.Count > 0) Content(t, l, found);
            else if (t.Rows > SmallTable && l.Count > 0) Log.Add($"{t.Full}: {t.Rows:N0} rows, contents not searched (large table)."); foreach (var c in cols[t.Full].Where(Bin)) if (t.Rows != 0) Binary(t, c, found, ct);
        }
        return found.OrderBy(f => f.Strength == "Strong" ? 0 : f.Strength == "Possible" ? 2 : 1).ThenByDescending(f => f.Values.Count > 0 && f.Values.Any(v => v.Value != null)).ThenBy(f => f.What == "Custodian table" ? 0 : 1).ThenBy(f => f.Location).ToList();

        void Content(TableInfo t, List<ColumnInfo> l, List<CustodianFinding> o)
        {
            var hits = l.Select(_ => new Dictionary<string, long>()).ToArray(); var folders = l.Select(_ => new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)).ToArray();
            foreach (var r in src.Query($"SELECT {string.Join(", ", l.Select(c => Q.Id(c.Name)))} FROM {t.Sql}", ct)) for (int i = 0; i < l.Count; i++)
            {
                if (Fmt.Text(r[i]) is not { Length: > 0 } v) continue; if (!Strong.IsMatch(l[i].Name)) { var m = Strong.Match(v); if (m.Success && hits[i].Count < 500) { var e = Around(v, m.Index); hits[i][e] = hits[i].GetValueOrDefault(e) + 1; } }
                if (PathCol.IsMatch(l[i].Name) && Folder(v) is { } d && folders[i].Count < 5000) folders[i][d] = folders[i].GetValueOrDefault(d) + 1;
            }
            for (int i = 0; i < l.Count; i++)
            {
                if (hits[i].Count > 0) o.Add(new() { Table = t.Full, Column = l[i].Name, Location = $"{t.Full}.{l[i].Name}", What = "Text mentioning custodians", Strength = "Clue", Rows = t.Rows, Explain = "Excerpts around the word. Useful for finding where and how custodians are stored.", Values = hits[i].OrderByDescending(x => x.Value).Select(x => new CustodianValue(x.Key, null, x.Value)).ToList() });
                if (folders[i].Count > 0) o.Add(new() { Table = t.Full, Column = l[i].Name, Location = $"{t.Full}.{l[i].Name}", What = "Folder paths", Strength = "Possible", Rows = t.Rows, Explain = "Collections are often stored in a folder per person. A folder name is a lead, not proof of a custodian.", Values = folders[i].OrderBy(x => x.Key).Select(x => new CustodianValue(x.Key, null, x.Value)).ToList() });
            }
        }
    }

    /// <summary>Reads distinct values and record counts for one column. On a very large table this scans the whole table.</summary>
    public void Read(CustodianFinding f, CancellationToken ct = default)
    {
        var i = f.Table.IndexOf('.'); var t = Q.Id(f.Table[..i]) + "." + Q.Id(f.Table[(i + 1)..]); f.Values.Clear(); bool id = f.What == "Custodian ID column";
        foreach (var r in src.Query($"SELECT {Q.Id(f.Column)}, SUM(CAST(1 AS bigint)) FROM {t} GROUP BY {Q.Id(f.Column)}", ct)) { if (Fmt.Text(r[0]) is not { Length: > 0 } v) continue; if (f.Values.Count >= MaxValues) break; f.Values.Add(id ? new(names.GetValueOrDefault(v), v, Convert.ToInt64(r[1])) : new(v, null, Convert.ToInt64(r[1]))); }
        f.Values.Sort((a, b) => (b.Records ?? 0).CompareTo(a.Records ?? 0)); f.Pending = false; if (id && f.Values.Count > 0 && f.Values.All(v => v.Value == null)) f.Explain += " Only ID numbers are stored here, and no table in this database gives their names. They are probably ArtifactIDs from the workspace (EDDS) database.";
    }

    /// Samples a binary column: many applications store metadata as compressed text, which SQL searches cannot see.
    void Binary(TableInfo t, ColumnInfo c, List<CustodianFinding> o, CancellationToken ct)
    {
        int n = 0, ok = 0; string how = null; var hits = new Dictionary<string, long>(); foreach (var r in src.Query($"SELECT {Q.Id(c.Name)} FROM {t.Sql}", ct)) { if (n >= 50) break; if (Bytes(r[0]) is not { Length: > 1 } b) continue; n++; if (Decode(b, out var h) is not { } s) continue; ok++; how = h; foreach (Match m in Strong.Matches(s).Take(5)) { var e = Around(s, m.Index); hits[e] = hits.GetValueOrDefault(e) + 1; } }
        if (n == 0) return; Log.Add($"{t.Full}.{c.Name}: binary, {(ok == 0 ? "not readable as text" : $"{how}, {ok} of {n} samples readable")}{(hits.Count > 0 ? ", mentions custodians" : "")}."); if (ok == 0 && !Regex.IsMatch(t.Name + c.Name, "meta|custod", RegexOptions.IgnoreCase)) return;
        o.Add(new() { Table = t.Full, Column = c.Name, Location = $"{t.Full}.{c.Name}", What = "Binary content (" + (ok == 0 ? "unknown format" : how) + ")", Strength = hits.Count > 0 ? "Clue" : "Possible", Rows = t.Rows, Explain = ok == 0 ? $"{n} samples were checked and none could be decoded, so this column may hold information the application cannot see." : hits.Count > 0 ? $"Custodians are mentioned inside this content. Only {n} rows were sampled; excerpts are shown." : $"{ok} of {n} samples were decoded and none mentions custodians.", Values = hits.Select(x => new CustodianValue(x.Key, null, x.Value)).ToList() });
    }
    static byte[] Bytes(object o) => o switch { byte[] b => b, string s when s.StartsWith("0x") => Convert.FromHexString(s[2..]), _ => null };
    static string Decode(byte[] b, out string how)
    {
        how = null; for (int off = 0; off <= 8 && off + 2 < b.Length; off += 4)
        {
            if (b[off] == 0x1F && b[off + 1] == 0x8B && Try(b, off, s => new GZipStream(s, CompressionMode.Decompress)) is { } g) { how = "GZip text"; return g; }
            if (b[off] == 0x78 && b[off + 1] is 0x01 or 0x5E or 0x9C or 0xDA && Try(b, off, s => new ZLibStream(s, CompressionMode.Decompress)) is { } z) { how = "ZLib text"; return z; }
        }
        if (Readable(b) is { } p) { how = "plain text"; return p; } if (Try(b, 0, s => new DeflateStream(s, CompressionMode.Decompress)) is { } d) { how = "Deflate text"; return d; } return null;
    }
    static string Try(byte[] b, int off, Func<Stream, Stream> open) { using var m = new MemoryStream(); try { using var s = open(new MemoryStream(b, off, b.Length - off)); var buf = new byte[8192]; int n; while (m.Length < 4_000_000 && (n = s.Read(buf)) > 0) m.Write(buf, 0, n); } catch (InvalidDataException) { } return m.Length > 3 ? Readable(m.ToArray()) : null; }
    static string Readable(byte[] b) { foreach (var e in new[] { Encoding.UTF8, Encoding.Unicode }) { var s = e.GetString(b, 0, Math.Min(b.Length, 2_000_000) & ~1); int good = 0, k = Math.Min(s.Length, 2000); for (int i = 0; i < k; i++) if (s[i] is >= ' ' and < '\uFFFD' or '\r' or '\n' or '\t') good++; int ascii = 0; for (int i = 0; i < k; i++) if (s[i] is >= ' ' and < (char)127) ascii++; if (k > 3 && good > k * .95 && ascii > k * .5) return s; } return null; }
    static string Around(string s, int i) { int a = Math.Max(0, i - 80), z = Math.Min(s.Length, i + 180); return (a > 0 ? "…" : "") + Regex.Replace(s[a..z], @"\s+", " ").Trim() + (z < s.Length ? "…" : ""); }
    /// The first folders of a path, enough to show a share, project and person without listing every subfolder.
    static string Folder(string v) { if (v.Length > 1000 || !v.Contains('\\')) return null; var unc = v.StartsWith(@"\\"); var p = v.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList(); if (p.Count > 1 && Regex.IsMatch(p[^1], @"\.\w{1,5}$")) p.RemoveAt(p.Count - 1); return p.Count == 0 ? null : (unc ? @"\\" : "") + string.Join('\\', p.Take(unc ? 7 : 5)); }
}
