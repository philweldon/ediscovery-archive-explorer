using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using ArmExplorer.Core;
namespace ArmExplorer.App;

public sealed class DocumentsPage : Page
{
    public override string Title => "Document Explorer"; readonly VirtualGrid grid = new(); readonly StackPanel groups = new(), detail = new(); readonly TextBlock count = Ui.Text("", 0, true); readonly ComboBox combine = new() { ItemsSource = new[] { "Match all groups", "Match any group" }, SelectedIndex = 0 }; readonly Button stop; readonly Grid body; readonly Border empty;
    Workspace.DocResult result; List<string> columns = []; string sort; bool desc; CancellationTokenSource run; readonly List<GroupBox2> boxes = [];
    public DocumentsPage()
    {
        stop = Ui.Btn("Stop", () => run?.Cancel()); stop.IsEnabled = false; var bar = Ui.Docked(Ui.Row(count.M(0, 0, 8, 0), Ui.Btn("Columns", PickColumns), Ui.Btn("Export list", Export), Ui.Btn("Export natives", () => result == null ? Task.CompletedTask : NativesDialog.Show(result), null, "Copy the native files for these documents, named by control number")).Dock(Dock.Right), Ui.Row(Ui.Btn("Search", () => Search(), "Primary"), stop, Ui.Btn("Clear", () => { Reset(); return Search(); }), Ui.Btn("Add group", () => AddGroup()), combine, Ui.Btn("Paste a list", BulkList, null, "Find many Control Numbers, ArtifactIDs or Bates numbers at once"))).M(0, 10, 0, 10);
        var side = Ui.Panel(Ui.Docked(Ui.Text("Document detail", 0, true).M(0, 0, 0, 8).Dock(Dock.Top), Ui.Scroll(detail)), 12); body = Ui.Rows((Ui.Auto, new ScrollViewer { Content = groups, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }), (Ui.Auto, bar), (Ui.Star, Ui.Cols((Ui.St(3.2), grid), (Ui.Auto, Ui.SplitV()), (Ui.St(1), side))));
        empty = NoArchive(); Content = Ui.Rows((Ui.Star, body)); ((Grid)Content).Children.Add(empty); grid.SortAsked += async (f, d) => { sort = f; desc = d; await Search(); }; grid.RowFocused += Detail; PreviewKeyDown += async (_, e) => { if (e.Key == Key.Enter && e.OriginalSource is TextBox { IsReadOnly: false }) { e.Handled = true; await Search(); } };
    }
    public static Border NoArchive()
    {
        var t = Ui.Text("", 15, true); var n = Ui.Note(""); var b = Ui.Panel(Ui.Col(8, t, n, Ui.Row(Ui.Btn("Go to Home", () => { App.Shell.Go<HomePage>(); }), Ui.Btn("Find custodians", () => { App.Shell.Go<CustodiansPage>(); }))), 18).Also(x => x.VerticalAlignment = VerticalAlignment.Top);
        b.IsVisibleChanged += (_, _) => { bool d = Rec?.DatabaseOnly == true; t.Text = d ? "Not available for this database" : "No archive is open"; n.Text = d ? "Documents, productions and validation come from a workspace (EDDS) backup. This backup is a different kind of database. You can look for custodians in it, browse its tables, or query it." : "Open an archive or load the sample workspace from Home. Imported archives can be chosen at the top right."; ((UIElement)((StackPanel)((StackPanel)b.Child).Children[2]).Children[1]).Visibility = d ? Visibility.Visible : Visibility.Collapsed; }; return b;
    }
    public override async void ArchiveChanged()
    {
        result = null; Reset(); sort = null; desc = false; bool on = W != null; body.Visibility = on ? Visibility.Visible : Visibility.Collapsed; empty.Visibility = on ? Visibility.Collapsed : Visibility.Visible; if (!on) return;
        columns = App.Cat.Settings.Columns?.Where(W.Has).ToList() is { Count: > 0 } c ? c : W.Fields.Where(f => f.Priority).Select(f => f.Name).ToList(); await Search();
    }
    public override void Opened() { bool on = W != null; body.Visibility = on ? Visibility.Visible : Visibility.Collapsed; empty.Visibility = on ? Visibility.Collapsed : Visibility.Visible; }
    public override Task Refresh() => Search();
    void Reset() { groups.Children.Clear(); boxes.Clear(); combine.SelectedIndex = 0; if (W != null) AddGroup(); }
    GroupBox2 AddGroup() { var g = new GroupBox2(x => { boxes.Remove(x); groups.Children.Remove(x); if (boxes.Count == 0) AddGroup(); }); boxes.Add(g); groups.Children.Add(g); return g; }
    /// Used by other sections to jump here with a filter already applied.
    public async Task Filter(params Condition[] c) { Reset(); boxes[0].Set(c); await Search(); }
    Group Build() { var gs = boxes.Select(b => b.Build()).Where(g => g.Conditions.Count > 0).ToList(); return gs.Count == 0 ? null : gs.Count == 1 ? gs[0] : new Group { Any = combine.SelectedIndex == 1, Groups = gs }; }
    async Task Search()
    {
        if (W == null) return; run?.Cancel(); var cts = run = new CancellationTokenSource(); stop.IsEnabled = true; count.Text = "Searching"; var w = W; var t = Stopwatch.StartNew();
        try { var f = Build(); var cols = Cols(); var r = await Task.Run(() => w.Search(f, sort, desc, cols, cts.Token)); if (cts != run) { r.Dispose(); return; } var old = result; result = r; grid.SortField = sort; grid.SortDesc = desc; grid.Show(r); old?.Dispose(); count.Text = r.Count == w.DocumentCount ? $"{r.Count:N0} documents" : $"{r.Count:N0} of {w.DocumentCount:N0} documents"; App.Shell.Status($"Search took {t.Elapsed.TotalSeconds:0.00} seconds"); if (r.Count == 0) { detail.Children.Clear(); detail.Children.Add(Ui.Note("No documents match. Check the conditions, or use Clear to show everything.")); } }
        catch (Exception x) { if (cts == run) { count.Text = result == null ? "" : $"{result.Count:N0} documents"; if (cts.IsCancellationRequested || x is OperationCanceledException) App.Shell.Status("Search stopped"); else App.Report(x); } }
        finally { if (cts == run) stop.IsEnabled = false; }
    }
    // ArtifactID is always fetched so the detail panel can identify the row, even when its column is hidden.
    List<string> Cols() { var c = columns.ToList(); if (!c.Contains(Priority.Artifact)) c.Add(Priority.Artifact); return c; }
    async void Detail(object[] row)
    {
        try
        {
            var w = W; var i = Array.IndexOf(result.Columns, Priority.Artifact); if (i < 0 || row[i] is not long id) return; var d = await Task.Run(() => w.Detail(id)); if (w != W) return; detail.Children.Clear();
            foreach (var g in d.GroupBy(x => x.Section)) { detail.Children.Add(Ui.Text(g.Key == "Fields" ? "Fields" : $"{g.Key} ({g.Count()})", 0, true, "AccentText").M(0, detail.Children.Count == 0 ? 0 : 12, 0, 4)); foreach (var (_, n, v) in g) { detail.Children.Add(Ui.Text(n, 11, false, "Fg2")); detail.Children.Add(new TextBox { Text = v ?? "(empty)", IsReadOnly = true, BorderThickness = new(0), Background = System.Windows.Media.Brushes.Transparent, Padding = new(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap, Opacity = v == null ? .6 : 1 }.M(0, 0, 0, 6)); } }
        }
        catch (Exception x) { App.Shell.Status(x.Message, true); }
    }
    async Task PickColumns()
    {
        var lb = new ListBox { SelectionMode = SelectionMode.Multiple }; var cur = grid.Shown.Where(columns.Contains).ToList(); foreach (var f in W.Fields) { var c = new CheckBox { Content = f.Name, Tag = f.Name, IsChecked = cur.Contains(f.Name), ToolTip = $"{f.Type}\n{f.Evidence}" }; lb.Items.Add(c); } Window d = null; var find = new TextBox(); find.TextChanged += (_, _) => { foreach (CheckBox c in lb.Items) c.Visibility = ((string)c.Tag).Contains(find.Text, StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed; };
        d = Ui.Dialog("Columns", Ui.Docked(Ui.Col(6, Ui.Note("Drag headings in the grid to reorder or resize. The choice is remembered."), find).Dock(Dock.Top), Ui.Row(Ui.Btn("Apply", () => { d.DialogResult = true; }, "Primary"), Ui.Btn("Priority fields only", () => { foreach (CheckBox c in lb.Items) c.IsChecked = W.Field((string)c.Tag).Priority; })).M(0, 10).Dock(Dock.Bottom), lb.M(0, 8)), 460, 620); if (d.ShowDialog() != true) return;
        var on = lb.Items.Cast<CheckBox>().Where(c => c.IsChecked == true).Select(c => (string)c.Tag).ToList(); if (on.Count == 0) return; columns = cur.Where(on.Contains).Concat(on.Except(cur)).ToList(); App.Cat.Settings.Columns = columns; App.Cat.Save(); var r = result.With(Cols()); result = r; grid.Show(r); await Task.CompletedTask;
    }
    async Task Export() { if (result == null) return; var r = result.With(grid.Shown); await Ui.Export(W.Connect, r.ExportSql, "documents"); }
    async Task BulkList()
    {
        var box = new TextBox { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top, MaxLength = 0 }; box.SetResourceReference(FontFamilyProperty, "Mono"); var fld = new ComboBox { ItemsSource = new[] { Priority.Control, Priority.Artifact, Priority.Bates }.Where(W.Has).ToList(), SelectedIndex = 0, MinWidth = 220 }; Window d = null;
        d = Ui.Dialog("Find a list of documents", Ui.Docked(Ui.Col(8, Ui.Note("One value per line, or separated by commas, semicolons or tabs. For a report of what is missing, use Validation > Compare a list."), Ui.Row(Ui.Text("Values are"), fld, Ui.Btn("Load from file", () => { var o = new OpenFileDialog { Filter = "Text or CSV|*.txt;*.csv;*.tsv|All files|*.*" }; if (o.ShowDialog(d) == true) box.Text = string.Join("\r\n", ListFile.Read(o.FileName, 0, false)); }))).Dock(Dock.Top), Ui.Row(Ui.Btn("Find documents", () => { d.DialogResult = true; }, "Primary")).M(0, 10).Dock(Dock.Bottom), box.M(0, 10)), 560, 600); if (d.ShowDialog() != true) return;
        var v = box.Text.Split(['\n', '\r', ',', ';', '\t'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList(); if (v.Count > 0) await Filter(new Condition { Field = (string)fld.SelectedItem, Op = Op.InList, List = v });
    }
}
public static class Ext { public static T Also<T>(this T t, Action<T> a) { a(t); return t; } }

/// <summary>A set of conditions joined by "all" or "any".</summary>
public sealed class GroupBox2 : Border
{
    readonly StackPanel rows = new(); readonly ComboBox any = new() { ItemsSource = new[] { "All of these (AND)", "Any of these (OR)" }, SelectedIndex = 0, Width = 170, Height = 30 };
    static readonly (string T, Op O)[] Ops = [("contains", Op.Contains), ("is exactly", Op.Equals), ("starts with", Op.StartsWith), ("ends with", Op.EndsWith), ("does not contain", Op.NotContains), ("is not", Op.NotEquals), ("is greater than", Op.GreaterThan), ("is at least", Op.AtLeast), ("is less than", Op.LessThan), ("is at most", Op.AtMost), ("is between", Op.Between), ("is empty", Op.Empty), ("is not empty", Op.NotEmpty), ("is in list", Op.InList)];
    public GroupBox2(Action<GroupBox2> remove) { BorderThickness = new(1); Padding = new(12, 10, 12, 10); Margin = new(0, 0, 0, 8); SetResourceReference(BackgroundProperty, "Panel"); SetResourceReference(BorderBrushProperty, "Line"); var g = Ui.Cols((Ui.Auto, any.Also(a => a.VerticalAlignment = VerticalAlignment.Top)), (Ui.Star, rows.M(12)), (Ui.Auto, Ui.Row(Ui.Btn("Add condition", () => { Add(null); }, "Quiet").Also(b => b.Height = 30), Ui.Btn("Remove group", () => remove(this), "Quiet").Also(b => b.Height = 30)).Also(a => a.VerticalAlignment = VerticalAlignment.Top))); Child = g; Add(null); }
    sealed class Line : Grid { public ComboBox F, O; public TextBox A, B; public List<string> List; }
    public void Set(Condition[] c) { rows.Children.Clear(); foreach (var x in c) Add(x); }
    void Add(Condition c)
    {
        var fields = App.Shell.Ws.Fields.Select(f => f.Name).ToList(); var l = new Line { F = new() { ItemsSource = fields, Width = 220, SelectedItem = c?.Field ?? fields[0] }, O = new() { ItemsSource = Ops.Select(o => o.T).ToList(), Width = 150, SelectedIndex = c == null ? 0 : Array.FindIndex(Ops, o => o.O == c.Op) }, A = new() { MinWidth = 140, MaxWidth = 420, Text = c?.Value ?? "" }, B = new() { Width = 160, Text = c?.Value2 ?? "" }, List = c?.List };
        var info = Ui.Text("", 0, false, "Fg2"); var values = Ui.Btn("Values", () => Pick(l), null, "Choose from the values present in this field"); var del = Ui.Btn("Remove", () => { rows.Children.Remove(l); if (rows.Children.Count == 0) Add(null); }, "Quiet"); var p = Ui.Docked(l.F.Dock(Dock.Left), l.O.M(8).Dock(Dock.Left), del.M(4).Dock(Dock.Right), values.M(8).Dock(Dock.Right), l.B.M(8).Dock(Dock.Right), info.M(8).Dock(Dock.Left), l.A.M(8)); l.A.HorizontalAlignment = HorizontalAlignment.Stretch; l.A.MaxWidth = double.PositiveInfinity; foreach (FrameworkElement x in p.Children) { if (x is not TextBlock) x.Height = 30; x.VerticalAlignment = VerticalAlignment.Center; if (x is Button b) b.Padding = new(b.Padding.Left, 0, b.Padding.Right, 0); } l.Children.Add(p); if (rows.Children.Count > 0) l.Margin = new(0, 6, 0, 0);
        void Sync() { var o = Ops[Math.Max(0, l.O.SelectedIndex)].O; bool none = o is Op.Empty or Op.NotEmpty or Op.InList; l.A.Visibility = none ? Visibility.Hidden : Visibility.Visible; l.B.Visibility = o == Op.Between ? Visibility.Visible : Visibility.Collapsed; info.Text = o == Op.InList ? $"{l.List?.Count ?? 0:N0} values" : ""; info.Visibility = o == Op.InList ? Visibility.Visible : Visibility.Collapsed; } l.O.SelectionChanged += (_, _) => Sync(); Sync(); System.Windows.Automation.AutomationProperties.SetName(l.A, "Value"); System.Windows.Automation.AutomationProperties.SetName(l.F, "Field"); System.Windows.Automation.AutomationProperties.SetName(l.O, "Comparison"); rows.Children.Add(l);
        void Pick(Line x)
        {
            var find = new TextBox(); var g = new VirtualGrid(); Window d = null; var w = App.Shell.Ws; var f = (string)x.F.SelectedItem; int seq = 0; async void Load() { int me = ++seq; await Task.Delay(200); if (me != seq) return; try { var s = find.Text; var v = await Task.Run(() => w.Distinct(f, s, 5000)); if (me == seq) { g.Show(new Rows(["Value", "Documents"], v.Select(y => new object[] { y.Value, y.Documents }).ToList())); g.Columns[0].Width = 340; } } catch (Exception e) { App.Report(e); } }
            void Use() { var sel = g.SelectedItems.OfType<RowView>().Where(r => r.V != null).Select(r => Fmt.Text(r.V[0])).ToList(); if (sel.Count == 0) return; if (sel.Count == 1) { x.List = null; x.A.Text = sel[0]; x.O.SelectedIndex = Array.FindIndex(Ops, o => o.O == Op.Equals); } else { x.List = sel; x.O.SelectedIndex = Array.FindIndex(Ops, o => o.O == Op.InList); Sync(); } d.Close(); }
            find.TextChanged += (_, _) => Load(); g.RowOpened += _ => Use(); d = Ui.Dialog("Values in " + f, Ui.Docked(Ui.Col(6, Ui.Note("Up to 5,000 values, most common first. Type to narrow. Select several to match any of them."), find).Dock(Dock.Top), Ui.Row(Ui.Btn("Use selected", Use, "Primary")).M(0, 10).Dock(Dock.Bottom), g.M(0, 8)), 540, 600); Load(); d.ShowDialog();
        }
    }
    public Group Build() => new() { Any = any.SelectedIndex == 1, Conditions = rows.Children.OfType<Line>().Select(l => new Condition { Field = (string)l.F.SelectedItem, Op = Ops[l.O.SelectedIndex].O, Value = l.A.Text.Trim(), Value2 = l.B.Text.Trim(), List = l.List }).Where(c => c.Op is Op.Empty or Op.NotEmpty || c.Op == Op.InList && c.List?.Count > 0 || c.Op != Op.InList && c.Value != "").ToList() };
}
/// <summary>Reads one column of identifiers from TXT, CSV or TSV without altering them.</summary>
public static class ListFile
{
    public static IEnumerable<string> Read(string path, int column, bool skipHeader)
    {
        var tab = path.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase); bool plain = path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase); using var r = new StreamReader(path, System.Text.Encoding.UTF8, true); bool first = true; string line;
        while ((line = r.ReadLine()) != null) { if (first && skipHeader) { first = false; continue; } first = false; var c = plain && !line.Contains('\t') && column == 0 ? [line] : Split(line, tab || plain ? '\t' : ','); if (column < c.Count) yield return c[column]; }
    }
    /// Two columns per row, for lists of control numbers and file paths.
    public static IEnumerable<(string A, string B)> Rows(string path, int a, int b) { using var r = new StreamReader(path, System.Text.Encoding.UTF8, true); char d = path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ',' : '\t'; r.ReadLine(); string line; while ((line = r.ReadLine()) != null) { if (line == "") continue; var c = Split(line, d); if (Math.Max(a, b) < c.Count) yield return (c[a], c[b]); } }
    public static List<string> Header(string path) { using var r = new StreamReader(path, System.Text.Encoding.UTF8, true); return Split(r.ReadLine() ?? "", path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? ',' : '\t'); }
    static List<string> Split(string s, char d) { var l = new List<string>(); var b = new System.Text.StringBuilder(); bool q = false; for (int i = 0; i < s.Length; i++) { char c = s[i]; if (q) { if (c == '"') { if (i + 1 < s.Length && s[i + 1] == '"') { b.Append('"'); i++; } else q = false; } else b.Append(c); } else if (c == '"' && b.Length == 0) q = true; else if (c == d) { l.Add(b.ToString()); b.Clear(); } else b.Append(c); } l.Add(b.ToString()); return l; }
}
