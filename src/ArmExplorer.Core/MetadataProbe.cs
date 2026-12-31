using System.IO.Compression;
using System.Text;
namespace ArmExplorer.Core;

/// <summary>
/// Describes how a processing database packs its metadata, without showing the metadata. Letters become x, digits become 9, and only
/// built-in field names and .NET type names stay readable. The packed format is not documented, so it has to be seen before it is decoded.
/// </summary>
public static class MetadataProbe
{
    public static (string Kind, byte[] Data) Unpack(byte[] b)
    {
        byte[] Try(Func<Stream, Stream> f) { try { using var s = f(new MemoryStream(b)); using var o = new MemoryStream(); s.CopyTo(o); return o.Length > 0 ? o.ToArray() : null; } catch (InvalidDataException) { return null; } }
        if (b.Length > 2 && b[0] == 0x1F && b[1] == 0x8B && Try(s => new GZipStream(s, CompressionMode.Decompress)) is { } g) return ("gzip", g); if (b.Length > 2 && b[0] == 0x78 && Try(s => new ZLibStream(s, CompressionMode.Decompress)) is { } z) return ("zlib", z);
        return Try(s => new DeflateStream(s, CompressionMode.Decompress)) is { } d ? ("deflate", d) : ("not compressed or unknown", b);
    }
    /// SQL Server returns bytes. The sample engine shows binary values as text starting with 0x.
    internal static byte[] Bytes(object v) => v as byte[] ?? (v is string s && s.StartsWith("0x") ? Convert.FromHexString(s.AsSpan(2)) : null);
    static bool Letter(byte c) => c is >= 65 and <= 90 or >= 97 and <= 122; static bool Digit(byte c) => c is >= 48 and <= 57;
    public static string Mask(byte[] b, HashSet<string> keep, int max = 6000)
    {
        int n = b.Length; var o = new StringBuilder(); var known = new bool[n];
        // Names may be stored one or two bytes per character. A name is kept only as a whole word, so ordinary text cannot show through in part.
        foreach (int w in new[] { 1, 2 }) for (int i = 0; i < n; i++)
        {
            bool W(int p) => p >= 0 && p + w <= n && (Letter(b[p]) || Digit(b[p]) || b[p] is (byte)'_' or (byte)'/' or (byte)'.' or (byte)'-' or (byte)'@') && (w == 1 || b[p + 1] == 0);
            if (!W(i) || W(i - w)) continue; int e = i; var t = new StringBuilder(); while (W(e)) { t.Append((char)b[e]); e += w; } var s = t.ToString();
            // One leading character may be a length byte that happens to be a letter.
            foreach (int skip in new[] { 0, 1 }) if (s.Length - skip >= 5 && Kept(s[skip..], keep)) { for (int k = i + skip * w; k < e; k++) known[k] = true; break; } i = e - 1;
        }
        for (int i = 0; i < n && i < max; i++)
        {
            byte c = b[i]; int u = c is >= 0xC2 and <= 0xDF ? 2 : c is >= 0xE0 and <= 0xEF ? 3 : c is >= 0xF0 and <= 0xF4 ? 4 : 0; bool multi = u > 0 && i + u <= n; for (int k = 1; multi && k < u; k++) if ((b[i + k] & 0xC0) != 0x80) multi = false;
            if (known[i]) o.Append(c == 0 ? "\\00" : (char)c); else if (c is >= 97 and <= 122) o.Append('x'); else if (c is >= 65 and <= 90) o.Append('X'); else if (Digit(c)) o.Append('9'); else if (multi) { o.Append('u', u); i += u - 1; }
            // A non-zero high byte next to a letter-like byte is two-byte text, not a number, so it is hidden too.
            else if (c is >= 32 and < 127 && c != '\\') o.Append((char)c); else o.Append('\\').Append(c.ToString("X2")); if (o.Length > 0 && (i + 1) % 160 == 0) o.Append('\n');
        }
        if (n > max) o.Append($"\n[{n - max:N0} more bytes]"); return o.ToString();
    }
    static bool Kept(string s, HashSet<string> keep) => keep.Contains(s) || s.StartsWith("System.", StringComparison.Ordinal) && !s.Contains('@') && s.Length < 80 || s.StartsWith("Invariant.", StringComparison.Ordinal) && !s.Contains('@') && s.Length < 80 || s is "mscorlib" or "Version" or "Culture" or "neutral" or "PublicKeyToken";

    public static bool Supports(ISourceDb s, CancellationToken ct = default) { var t = s.Tables(ct).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase); return t.Contains("Metadata") && t.Contains("Storage") && t.Contains("MigratedMetadataTypes"); }
    public static string Report(ISourceDb s, CancellationToken ct = default)
    {
        string T(string n) => s.Tables(ct).Where(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(t => t.Sql).FirstOrDefault(); var o = new StringBuilder("Packed metadata format report\nText is hidden: x and X are letters, 9 is a digit, u is an accented or non-Latin character, \\00 is a byte value.\nPunctuation and lengths are real. Only built-in field names and program type names are readable.\n\n[Built-in fields]\n"); var keep = new HashSet<string>(StringComparer.Ordinal);
        // Later entries can be names taken from the documents themselves, so only the first, built-in ones are read.
        foreach (var (tab, tag) in new[] { ("MigratedMetadataTypes", "file"), ("MigratedDocMetadataTypes", "document") }) if (T(tab) is { } q) foreach (var r in s.Query($"SELECT \"TypeId\", \"Name\", \"Datatype\" FROM {q} WHERE \"TypeId\" <= 90 ORDER BY \"TypeId\"", ct)) { keep.Add((string)r[1] ?? ""); o.Append($"{tag} {r[0]} {r[1]} {r[2]}\n"); }
        void Sample(string title, string sql, int count) { int k = 0; foreach (var r in s.Query(sql, ct).Take(count)) { k++; if (Bytes(r[0]) is not { } b) { o.Append($"\n[{title} {k}] empty\n"); continue; } var (kind, d) = Unpack(b); o.Append($"\n[{title} {k}] {kind}, {b.Length:N0} bytes packed, {d.Length:N0} unpacked\n{Mask(d, keep)}\n"); } if (k == 0) o.Append($"\n[{title}] none\n"); }
        foreach (var (e, k) in new[] { ("eml", 4), ("msg", 3), ("pdf", 1), ("docx", 1) }) Sample(e, $"SELECT m.\"LongBinaryValue\" FROM {T("Metadata")} m JOIN {T("Storage")} g ON g.\"StorageId\" = m.\"StorageId\" WHERE g.\"FileExtension\" IN ('{e}', '.{e}')", k);
        if (T("DocMetadata") is { } dm) Sample("document record", $"SELECT \"LongBinaryValue\" FROM {dm}", 3); return o.ToString();
    }
}
