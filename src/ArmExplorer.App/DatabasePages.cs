using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using ArmExplorer.Core;
namespace ArmExplorer.App;

/// <summary>Structure of the Analysis file, exposed through the same interface as a source database.</summary>
static class Dbs { public static readonly string[] Names = ["Restored database (original structure)", "Analysis database (fast copy)"]; public static async Task<ISourceDb> Open(int which) => which == 0 ? await App.Shell.Source(App.Shell.Rec) : new DuckSource(App.Cat.DataFile(App.Shell.Rec)); }

public sealed class DatabasePage : ArchivePage
{
    public override string Title => "Database Explorer"; protected override bool Ready => Rec != null; public override Task Refresh() => Rec == null ? Task.CompletedTask : Load(); readonly ComboBox db = new() { ItemsSource = Dbs.Names, SelectedIndex = 0, Width = 290 }; readonly TextBox find = new(); readonly VirtualGrid tables = new(), cols = new(), keys = new(), prev = new(); readonly TextBlock name = Ui.Text("", 15, true); List<TableInfo> all = []; ILookup<string, ColumnInfo> cl; List<ForeignKey> fk = []; bool busy; int seq;
    public DatabasePage()
    {
        var t = new TabControl(); t.Items.Add(new TabItem { Header = "Columns", Content = cols }); t.Items.Add(new TabItem { Header = "Relationships", Content = keys }); t.Items.Add(new TabItem { Header = "First 500 rows", Content = prev }); System.Windows.Automation.AutomationProperties.SetName(find, "Filter tables"); var left = Ui.Docked(Ui.Col(8, Ui.Text("Filter tables and columns by name", 0, false, "Fg2"), find).M(0, 0, 0, 8).Dock(Dock.Top), tables); Body(Ui.Docked(Ui.Row(db, Ui.Btn("Refresh", Load), Ui.Btn("Query this table", () => { if (Sel() is { } x) App.Shell.Go<SqlPage>().Suggest(db.SelectedIndex, x); }), Ui.Btn("Export structure report", () => Report(Rec), null, "Table, column and field names only; no document data"), Ui.Btn("Export natives", () => NativesDialog.Show(null), null, "Copy files from the archive, named by control number")).M(0, 0, 0, 10).Dock(Dock.Top), Ui.Cols((Ui.St(1), left), (Ui.Auto, Ui.SplitV()), (Ui.St(1.5), Ui.Docked(name.M(0, 0, 0, 6).Dock(Dock.Top), t)))));
        find.TextChanged += (_, _) => Fill(); db.SelectionChanged += async (_, _) => { if (Rec != null && IsLoaded) try { await Load(); } catch (Exception x) { App.Report(x); } }; tables.RowFocused += v => Show((string)v[0]);
    }
    TableInfo Sel() => tables.SelectedItem is RowView { V: { } v } ? all.FirstOrDefault(t => t.Full == (string)v[0]) : null;
    protected override async Task Load() { if (busy) return; busy = true; try { db.IsEnabled = !Rec.DatabaseOnly; if (Rec.DatabaseOnly) db.SelectedIndex = 0; if (db.SelectedIndex == 0 && Rec.Engine != "sample" && string.IsNullOrEmpty(Rec.SqlDatabase)) { busy = false; db.SelectedIndex = 1; return; } App.Shell.Status("Reading database structure"); var s = await Dbs.Open(db.SelectedIndex); await Task.Run(() => { using (s) { all = s.Tables(); cl = s.Columns().ToLookup(c => c.Schema + "." + c.Table); fk = s.ForeignKeys(); } }); Fill(); App.Shell.Status($"{all.Count(t => !t.IsView):N0} tables and {all.Count(t => t.IsView):N0} views"); } finally { busy = false; } }
    void Fill() { if (cl == null) return; var q = find.Text.Trim(); tables.Show(new Rows(["Table", "Rows", "Type"], all.Where(t => q == "" || t.Full.Contains(q, StringComparison.OrdinalIgnoreCase) || cl[t.Full].Any(c => c.Name.Contains(q, StringComparison.OrdinalIgnoreCase))).Select(t => new object[] { t.Full, t.Rows < 0 ? null : t.Rows, t.IsView ? "View" : "Table" }).ToList())); tables.Columns[0].Width = 260; tables.Columns[1].Width = 90; }
    async void Show(string f)
    {
        var t = all.FirstOrDefault(x => x.Full == f); if (t == null) return; int me = ++seq; name.Text = f + (t.Rows >= 0 ? $"  {t.Rows:N0} rows" : ""); cols.Show(new Rows(["Column", "Type", "Allows null", "Primary key"], cl[f].Select(c => new object[] { c.Name, c.Type, c.Nullable, c.IsKey ? "Yes" : "" }).ToList())); keys.Show(new Rows(["Foreign key", "Table", "Column", "References", "Referenced column"], fk.Where(k => k.Table == f || k.RefTable == f).Select(k => new object[] { k.Name, k.Table, k.Column, k.RefTable, k.RefColumn }).ToList()));
        try { var s = await Dbs.Open(db.SelectedIndex); var rows = await Task.Run(() => { using (s) return s.Query("SELECT * FROM " + t.Sql).Take(500).Select(r => r.Select(v => v is byte[] b ? "0x" + Convert.ToHexString(b.AsSpan(0, Math.Min(b.Length, 64))) : v).ToArray()).ToList(); }); if (me == seq) prev.Show(new Rows(cl[f].Select(c => c.Name).ToArray(), rows)); } catch (Exception x) { if (me == seq) prev.Show(new Rows(["Note"], [[x.Message]])); }
    }
    public static async Task EmailFormat(ArchiveRecord r)
    {
        var s = await App.Shell.Source(r); using (s)
        {
            if (!await Task.Run(() => MetadataProbe.Supports(s))) { App.Shell.Status("This database has no packed email fields to report on.", true); return; } var d = new Microsoft.Win32.SaveFileDialog { FileName = "email-format-report", Filter = "Text (*.txt)|*.txt" }; if (d.ShowDialog(App.Shell) != true) return;
            if (await App.Shell.Job("Checking the email format", (p, ct) => Task.Run(() => File.WriteAllText(d.FileName, MetadataProbe.Report(s, ct)), ct))) App.Shell.Status("Email format report saved. Names, addresses and text in it are hidden.");
        }
    }
    public static async Task Report(ArchiveRecord r)
    {
        var d = new Microsoft.Win32.SaveFileDialog { FileName = "structure-report", Filter = "Text (*.txt)|*.txt" }; if (d.ShowDialog(App.Shell) != true) return; var s = await App.Shell.Source(r); await Task.Run(() => { using (s) File.WriteAllText(d.FileName, SchemaResolver.Diagnostics(s, r.Map ?? SchemaResolver.Resolve(s))); }); App.Shell.Status("Structure report saved. It holds table, column and field names only.");
    }
}

public sealed class SqlPage : ArchivePage
{
    public override string Title => "SQL Query"; protected override bool Ready => Rec != null; readonly ComboBox db = new() { ItemsSource = Dbs.Names, SelectedIndex = 1, Width = 290 }; readonly RichTextBox ed = new() { AcceptsTab = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(1), Padding = new(6), IsUndoEnabled = true }; readonly VirtualGrid g = new(); readonly TextBlock info = Ui.Text("", 0, true); readonly ListBox hist = new(); readonly Button run, stop; SqlSession ses; Workspace.TableResult res; CancellationTokenSource cts; bool painting; readonly System.Windows.Threading.DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    static readonly Regex Tok = new(@"(?<c>--[^\r\n]*|/\*.*?(\*/|$))|(?<s>N?'(?:[^']|'')*'?)|(?<i>""[^""]*""?|\[[^\]]*\]?)|(?<n>\b\d+(\.\d+)?\b)|(?<k>\b(SELECT|FROM|WHERE|AND|OR|NOT|IN|IS|NULL|LIKE|ILIKE|BETWEEN|JOIN|INNER|LEFT|RIGHT|FULL|OUTER|CROSS|APPLY|ON|GROUP|BY|ORDER|HAVING|AS|DISTINCT|TOP|LIMIT|OFFSET|FETCH|NEXT|ROWS|ONLY|UNION|ALL|EXCEPT|INTERSECT|CASE|WHEN|THEN|ELSE|END|WITH|EXISTS|ASC|DESC|OVER|PARTITION|CAST|CONVERT|COUNT|SUM|MIN|MAX|AVG|COALESCE|ISNULL)\b)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    public SqlPage()
    {
        run = Ui.Btn("Run (F5)", Run, "Primary"); stop = Ui.Btn("Cancel", () => cts?.Cancel()); stop.IsEnabled = false; ed.Brush(BackgroundProperty, "Input").Brush(ForegroundProperty, "Fg").Brush(BorderBrushProperty, "Line2").Brush(System.Windows.Controls.Primitives.TextBoxBase.CaretBrushProperty, "Fg").Brush(FontFamilyProperty, "Mono"); ed.Document.PagePadding = new(2); ed.Document.PageWidth = 4000; System.Windows.Automation.AutomationProperties.SetName(ed, "SQL text"); DataObject.AddPastingHandler(ed, (_, e) => { if (e.DataObject.GetData(DataFormats.UnicodeText) is string s) { e.CancelCommand(); ed.Selection.Text = s; ed.CaretPosition = ed.Selection.End; } });
        hist.MouseDoubleClick += (_, _) => { if (hist.SelectedItem is TextBlock { Tag: string s }) Set(s); }; var side = Ui.Docked(Ui.Docked(Ui.Btn("Clear", () => { App.Cat.Settings.SqlHistory.Clear(); App.Cat.Save(); History(); }, "Quiet").Dock(Dock.Right), Ui.Text("History (double-click to reuse)", 0, true)).M(0, 0, 0, 4).Dock(Dock.Top), hist); Body(Ui.Rows((Ui.Auto, Ui.Docked(Ui.Btn("Export", Export).Dock(Dock.Right), Ui.Row(db, run, stop, info)).M(0, 0, 0, 10)), (Ui.St(1), Ui.Cols((Ui.St(3), ed), (Ui.Auto, Ui.SplitV()), (Ui.St(1), side))), (Ui.Auto, Ui.SplitH()), (Ui.St(1.5), g)));
        ed.TextChanged += (_, _) => { if (!painting) { timer.Stop(); timer.Start(); } }; timer.Tick += (_, _) => { timer.Stop(); Paint(); }; History();
    }
    string Text => new TextRange(ed.Document.ContentStart, ed.Document.ContentEnd).Text; void Set(string s) { ed.Document.Blocks.Clear(); foreach (var l in s.Replace("\r\n", "\n").Split('\n')) ed.Document.Blocks.Add(new Paragraph(new Run(l)) { Margin = new(0) }); Paint(); }
    public override void ArchiveChanged() { base.ArchiveChanged(); ses?.Dispose(); ses = null; res = null; }
    public override Task Refresh() => Rec == null ? Task.CompletedTask : Run();
    protected override Task Load() { db.IsEnabled = !Rec.DatabaseOnly; if (Rec.DatabaseOnly) { db.SelectedIndex = 0; if (string.IsNullOrWhiteSpace(Text) || Text.Contains("docs holds one row")) Set(Rec.Engine == "sample" ? "SELECT schema_name, table_name, estimated_size\nFROM duckdb_tables()\nWHERE database_name = 'arc'" : "SELECT s.name AS [Schema], t.name AS [Table], SUM(p.rows) AS [Rows]\nFROM sys.tables t\nJOIN sys.schemas s ON s.schema_id = t.schema_id\nJOIN sys.partitions p ON p.object_id = t.object_id AND p.index_id IN (0, 1)\nGROUP BY s.name, t.name\nORDER BY [Rows] DESC"); return Task.CompletedTask; } if (string.IsNullOrWhiteSpace(Text)) Set("-- docs holds one row per document; the fields table lists which column holds which field\nSELECT * FROM fields"); return Task.CompletedTask; }
    public void Suggest(int which, TableInfo t) { db.SelectedIndex = which; Set(which == 0 && Rec.Engine != "sample" ? $"SELECT TOP (1000) *\nFROM {t.Sql}" : $"SELECT *\nFROM {t.Sql}\nLIMIT 1000"); }
    void History() { hist.Items.Clear(); foreach (var s in App.Cat.Settings.SqlHistory) hist.Items.Add(new TextBlock { Text = Regex.Replace(s, @"\s+", " "), Tag = s, ToolTip = s, TextTrimming = TextTrimming.CharacterEllipsis }); }
    void Paint()
    {
        painting = true; try
        {
            var all = new TextRange(ed.Document.ContentStart, ed.Document.ContentEnd); all.ClearAllProperties(); var t = Text; if (t.Length > 20000) return; var spans = new List<(TextPointer A, TextPointer B, string K)>(); var ptr = ed.Document.ContentStart; var runs = new List<(int Off, TextPointer P, int Len)>(); int off = 0; foreach (var p in ed.Document.Blocks.OfType<Paragraph>()) { foreach (var r in p.Inlines.OfType<Run>()) { runs.Add((off, r.ContentStart, r.Text.Length)); off += r.Text.Length; } off += 2; }
            TextPointer At(int i, bool end) { foreach (var (o, p, n) in runs) if (i >= o && (end ? i <= o + n : i < o + n)) return p.GetPositionAtOffset(i - o); return null; }
            foreach (Match m in Tok.Matches(t)) { var k = m.Groups["c"].Success ? "Fg2" : m.Groups["s"].Success ? "Good" : m.Groups["n"].Success ? "Warn" : m.Groups["k"].Success ? "AccentText" : null; if (k != null && At(m.Index, false) is { } a && At(m.Index + m.Length, true) is { } b) spans.Add((a, b, k)); }
            foreach (var (a, b, k) in spans) { var r = new TextRange(a, b); r.ApplyPropertyValue(TextElement.ForegroundProperty, FindResource(k)); if (k == "AccentText") r.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.SemiBold); }
        }
        finally { painting = false; }
    }
    async Task Run()
    {
        if (cts != null) return; var sql = (ed.Selection.IsEmpty ? Text : ed.Selection.Text).Trim(); if (sql == "") return; cts = new(); var ct = cts.Token; run.IsEnabled = false; stop.IsEnabled = true; info.Text = "Running"; info.SetResourceReference(TextBlock.ForegroundProperty, "Fg"); var t = Stopwatch.StartNew(); var h = App.Cat.Settings.SqlHistory; h.Remove(sql); h.Insert(0, sql); if (h.Count > 100) h.RemoveRange(100, h.Count - 100); App.Cat.Save(); History();
        try
        {
            var rec = Rec; bool server = db.SelectedIndex == 0 && rec.Engine != "sample"; var file = db.SelectedIndex == 1 ? App.Cat.DataFile(rec) : server ? null : Path.Combine(App.Cat.Dir(rec), "source.duckdb"); var old = ses; var s = App.Cat.Settings; var src = server ? (SqlServerSource)await App.Shell.Source(rec) : null; var progress = new Progress<long>(n => info.Text = $"Running: {n:N0} rows received");
            (ses, res) = await Task.Run(() =>
            {
                var x = new SqlSession(file, s.TempFolder, s.MemoryMb); try
                {
                    if (!server) return (x, x.Run(sql, ct)); QueryGuard.Check(sql); using var c = src.Open(); using var k = c.CreateCommand(); k.CommandText = sql; k.CommandTimeout = 0; using var reg = ct.Register(() => { try { k.Cancel(); } catch { } }); using var r = k.ExecuteReader(); if (r.FieldCount == 0) throw new InvalidOperationException("The statement returned no result set. This connection is read-only."); return (x, x.Load(r, ct, n => ((IProgress<long>)progress).Report(n)));
                } catch { x.Dispose(); throw; }
            }); g.Show(res); old?.Dispose(); info.Text = $"{res.Count:N0} rows in {t.Elapsed.TotalSeconds:0.00} s";
        }
        catch (Exception x) { bool c = ct.IsCancellationRequested; info.Text = c ? "Cancelled" : "Query failed"; if (!c) { info.SetResourceReference(TextBlock.ForegroundProperty, "Bad"); App.Report(x); } }
        finally { cts.Dispose(); cts = null; run.IsEnabled = true; stop.IsEnabled = false; }
    }
    // The query session has file access locked, so exports page the finished result out of it into a separate writer.
    async Task Export() { if (res == null) return; var r = res; var tmp = Path.Combine(App.Cat.Settings.TempFolder, $"sql_{Guid.NewGuid():N}.duckdb"); if (Ui.AskExport("query-results") is not var (path, f)) return; ExportResult er = null; bool ok = await App.Shell.Job("Exporting " + Path.GetFileName(path), (p, ct) => Task.Run(() => { try { using var d = new DuckDb(tmp); using var c = d.Connect(); r.CopyTo(c, ct); er = Exporter.Run(c, "SELECT * FROM result ORDER BY rowid", f, path, new Progress<long>(n => p.Report(new("Exporting", -1, $"{n:N0} rows"))), ct); } finally { try { File.Delete(tmp); File.Delete(tmp + ".wal"); } catch { } } }, ct)); if (ok) App.Shell.Status($"Exported {er.Rows:N0} rows to {Path.GetFileName(path)}"); }
}
