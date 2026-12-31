using System.Globalization;
using System.IO.Compression;
using System.Text;
namespace ArmExplorer.Core;

public enum ExportFormat { Csv, Tsv, Xlsx, Parquet, Json }
public record ExportResult(long Rows, int Sheets, long TruncatedCells);
/// <summary>Streams a query to a file. Output goes to a .partial file first, so a cancelled export never looks complete.</summary>
public static class Exporter
{
    public const int ExcelRows = 1_048_576, ExcelCell = 32_767, ExcelColumns = 16_384;
    public static string Extension(ExportFormat f) => f switch { ExportFormat.Csv => ".csv", ExportFormat.Tsv => ".tsv", ExportFormat.Xlsx => ".xlsx", ExportFormat.Parquet => ".parquet", _ => ".json" };
    public static ExportResult Run(DuckConn c, string sql, ExportFormat f, string path, IProgress<long> progress, CancellationToken ct, int rowsPerSheet = ExcelRows)
    {
        var tmp = path + ".partial"; try
        {
            ExportResult r; if (f == ExportFormat.Xlsx) r = Xlsx(c, sql, tmp, progress, ct, rowsPerSheet);
            else
            {
                // CSV/TSV: a null is an empty cell, an empty string is "" - the two stay distinguishable.
                var opt = f switch { ExportFormat.Csv => "FORMAT csv, HEADER true, DELIMITER ',', NULLSTR ''", ExportFormat.Tsv => "FORMAT csv, HEADER true, DELIMITER '\t', NULLSTR ''", ExportFormat.Parquet => "FORMAT parquet, COMPRESSION zstd", _ => "FORMAT json, ARRAY true" };
                using var q = c.Query($"COPY ({sql}) TO {Q.Str(tmp)} ({opt})", ct); long n = q.Read() ? Convert.ToInt64(q[0]) : 0; r = new(n, 0, 0);
            }
            ct.ThrowIfCancellationRequested(); File.Move(tmp, path, true); return r;
        }
        finally { try { File.Delete(tmp); } catch { } }
    }
    static string ColName(int i) { var s = ""; for (i++; i > 0; i = (i - 1) / 26) s = (char)('A' + (i - 1) % 26) + s; return s; }
    static void Esc(StringBuilder sb, string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i]; switch (ch)
            {
                case '&': sb.Append("&amp;"); break; case '<': sb.Append("&lt;"); break; case '>': sb.Append("&gt;"); break; case '\t' or '\n': sb.Append(ch); break;
                case '_' when i + 6 < s.Length && s[i + 1] == 'x' && s[i + 6] == '_': sb.Append("_x005F_"); break;
                default: if (char.IsHighSurrogate(ch) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { sb.Append(ch).Append(s[++i]); } else if (ch < 0x20 || char.IsSurrogate(ch) || ch >= 0xFFFE) sb.Append("_x").Append(((int)ch).ToString("X4")).Append('_'); else sb.Append(ch); break;
            }
        }
    }
    static ExportResult Xlsx(DuckConn c, string sql, string path, IProgress<long> progress, CancellationToken ct, int perSheet)
    {
        using var r = c.Stream(sql, ct); if (r.FieldCount > ExcelColumns) throw new InvalidOperationException($"Excel allows {ExcelColumns:N0} columns; this result has {r.FieldCount:N0}. Use CSV or Parquet.");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20); using var z = new ZipArchive(fs, ZipArchiveMode.Create); long rows = 0, cut = 0; int sheet = 0; bool more = r.Read(); var cols = Enumerable.Range(0, r.FieldCount).Select(ColName).ToArray(); var sb = new StringBuilder(1 << 16);
        do
        {
            sheet++; using var w = new StreamWriter(z.CreateEntry($"xl/worksheets/sheet{sheet}.xml", CompressionLevel.Fastest).Open(), new UTF8Encoding(false), 1 << 16);
            sb.Clear().Append("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><sheetData><row r=\"1\">");
            for (int i = 0; i < cols.Length; i++) { sb.Append("<c r=\"").Append(cols[i]).Append("1\" s=\"1\" t=\"inlineStr\"><is><t xml:space=\"preserve\">"); Esc(sb, r.Names[i]); sb.Append("</t></is></c>"); } sb.Append("</row>"); int n = 1;
            while (more && n < perSheet)
            {
                n++; rows++; sb.Append("<row r=\"").Append(n).Append("\">");
                for (int i = 0; i < cols.Length; i++)
                {
                    var v = r[i]; if (v == null) continue; sb.Append("<c r=\"").Append(cols[i]).Append(n).Append('"');
                    // Only values Excel can hold exactly are written as numbers; everything else stays text, so identifiers keep every digit.
                    if (v is long l && Math.Abs(l) < 1_000_000_000_000_000) sb.Append("><v>").Append(l).Append("</v></c>");
                    else if (v is double d && double.IsFinite(d)) sb.Append("><v>").Append(d.ToString("R", CultureInfo.InvariantCulture)).Append("</v></c>");
                    else if (v is bool b) sb.Append(" t=\"b\"><v>").Append(b ? 1 : 0).Append("</v></c>");
                    else { var s = Fmt.Text(v); if (s.Length > ExcelCell) { s = s[..ExcelCell]; cut++; } sb.Append(" t=\"inlineStr\"><is><t xml:space=\"preserve\">"); Esc(sb, s); sb.Append("</t></is></c>"); }
                }
                sb.Append("</row>"); if (sb.Length > 60000) { w.Write(sb); sb.Clear(); } if (rows % 10000 == 0) { progress?.Report(rows); ct.ThrowIfCancellationRequested(); }
                more = r.Read();
            }
            sb.Append("</sheetData></worksheet>"); w.Write(sb);
        } while (more);
        void Put(string name, string x) { using var w = new StreamWriter(z.CreateEntry(name).Open(), new UTF8Encoding(false)); w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + x); } var ids = Enumerable.Range(1, sheet).ToList();
        Put("xl/workbook.xml", "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets>" + string.Concat(ids.Select(i => $"<sheet name=\"Results{(sheet > 1 ? " " + i : "")}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>")) + "</sheets></workbook>");
        Put("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" + string.Concat(ids.Select(i => $"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>")) + $"<Relationship Id=\"rId{sheet + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
        Put("xl/styles.xml", "<styleSheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border/></borders><cellStyleXfs count=\"1\"><xf/></cellStyleXfs><cellXfs count=\"2\"><xf fontId=\"0\"/><xf fontId=\"1\" applyFont=\"1\"/></cellXfs></styleSheet>");
        Put("_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Put("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>" + string.Concat(ids.Select(i => $"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>")) + "</Types>");
        return new(rows, sheet, cut);
    }
}
