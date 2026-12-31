using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using ArmExplorer.Core;
namespace ArmExplorer.App;

public sealed class RowView(VirtualList list, int index) : INotifyPropertyChanged
{
    public int Index => index; public object[] V { get; private set; } public event PropertyChangedEventHandler PropertyChanged;
    public string this[int i] => V == null ? "…" : i < V.Length ? V[i] is long n && list.IsCount(i) ? n.ToString("N0") : V[i] is long b && list.IsBytes(i) ? Fmt.Bytes(b) : OneLine(Fmt.Text(V[i])) : null;
    static string OneLine(string s) => s == null ? null : (s.Length > 400 ? s[..400] + "…" : s).Replace("\r\n", " ").Replace('\n', ' ');
    public void Set(object[] v) { V = v; PropertyChanged?.Invoke(this, new("Item[]")); }
    public override bool Equals(object o) => o is RowView r && r.Index == index && r.Owner == Owner; public override int GetHashCode() => index; VirtualList Owner => list; public bool In(object source) => ReferenceEquals(source, list);
}
/// <summary>Presents millions of rows to WPF while holding only the pages near the viewport.</summary>
public sealed class VirtualList(IPaged src, System.Windows.Threading.Dispatcher ui) : IList, INotifyCollectionChanged
{
    const int Size = 200, Keep = 40; readonly Dictionary<int, RowView[]> pages = []; readonly LinkedList<int> lru = new(); readonly Stack<int> want = new(); bool busy; readonly CancellationTokenSource cts = new();
    static readonly HashSet<string> Counts = ["Documents", "Rows", "Records", "Files", "Numbered", "In All Custodians", "As Custodian", "Production Records", "Missing Begin Bates", "Repeated Begin Bates", "Null", "Empty Text", "Populated", "Documents Found", "Times in List"]; readonly bool[] count = src.Columns.Select(Counts.Contains).ToArray(); public bool IsCount(int i) => count[i]; public bool IsBytes(int i) => src.Columns[i] == "Bytes"; public static bool CountName(string n) => n == "Bytes" || Counts.Contains(n);
    public IPaged Source => src; public int Count => (int)Math.Min(src.Count, int.MaxValue - 1); public event NotifyCollectionChangedEventHandler CollectionChanged { add { } remove { } }
    public object this[int i] { get { int p = i / Size; if (!pages.TryGetValue(p, out var a)) { a = new RowView[Math.Min(Size, Count - p * Size)]; for (int k = 0; k < a.Length; k++) a[k] = new(this, p * Size + k); pages[p] = a; want.Push(p); Pump(); } lru.Remove(p); lru.AddFirst(p); while (lru.Count > Keep) { pages.Remove(lru.Last.Value); lru.RemoveLast(); } return a[i % Size]; } set => throw new NotSupportedException(); }
    async void Pump()
    {
        if (busy) return; busy = true;
        try { while (want.Count > 0 && !cts.IsCancellationRequested) { int p = want.Pop(); if (!pages.TryGetValue(p, out var a) || a[0].V != null) continue; var rows = await Task.Run(() => src.Page((long)p * Size, Size, cts.Token)); for (int i = 0; i < a.Length && i < rows.Length; i++) a[i].Set(rows[i]); if (pages.TryGetValue(p, out var b) && b != a) for (int i = 0; i < b.Length && i < rows.Length; i++) b[i].Set(rows[i]); await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background); } }
        catch (OperationCanceledException) { } catch (Exception e) { if (!cts.IsCancellationRequested) App.Shell.Status("Rows could not be read: " + e.Message, true); } finally { busy = false; }
    }
    public void Close() { cts.Cancel(); _ = ui; } public int IndexOf(object v) => v is RowView r ? r.Index : -1; public bool Contains(object v) => IndexOf(v) >= 0;
    public IEnumerator GetEnumerator() { for (int i = 0; i < Count; i++) yield return this[i]; } public void CopyTo(Array a, int i) { if (Count > 5000) throw new NotSupportedException(); foreach (var x in this) a.SetValue(x, i++); }
    public bool IsFixedSize => true; public bool IsReadOnly => true; public bool IsSynchronized => false; public object SyncRoot => this; public int Add(object v) => throw new NotSupportedException(); public void Clear() => throw new NotSupportedException(); public void Insert(int i, object v) => throw new NotSupportedException(); public void Remove(object v) => throw new NotSupportedException(); public void RemoveAt(int i) => throw new NotSupportedException();
}
public sealed class VirtualGrid : DataGrid
{
    VirtualList list; string[] names = []; readonly Dictionary<string, double> widths = []; public IPaged Data => list?.Source; public event Action<string, bool> SortAsked; public event Action<object[]> RowOpened, RowFocused; public string SortField; public bool SortDesc;
    public VirtualGrid()
    {
        SetResourceReference(StyleProperty, typeof(DataGrid)); SelectionMode = DataGridSelectionMode.Extended; SelectionUnit = DataGridSelectionUnit.FullRow; ClipboardCopyMode = DataGridClipboardCopyMode.None;
        ContextMenu = new() { ItemsSource = new[] { Item("Copy cell", CopyCell), Item("Copy selected rows", () => CopyRows(false)), Item("Copy selected rows with headings", () => CopyRows(true)) } };
        MouseDoubleClick += (_, e) => { if (Over(e.OriginalSource) is { V: { } v }) RowOpened?.Invoke(v); }; SelectionChanged += (_, _) => Focused(); CommandBindings.Add(new(ApplicationCommands.SelectAll, (_, _) => { if (Items.Count <= 20000) SelectAll(); else App.Shell.Status($"Select All is limited to 20,000 rows. Use Export for all {Items.Count:N0}.", true); }));
        PreviewKeyDown += (_, e) => { if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control) { CopyRows(false); e.Handled = true; } else if (e.Key == Key.C && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)) { CopyCell(); e.Handled = true; } else if (e.Key == Key.Enter && CurrentItem is RowView { V: { } v }) { RowOpened?.Invoke(v); e.Handled = true; } };
    }
    async void Focused() { var r = SelectedItem as RowView; for (int i = 0; i < 20 && r is { V: null }; i++) await Task.Delay(50); if (r?.V != null && ReferenceEquals(r, SelectedItem)) RowFocused?.Invoke(r.V); }
    static MenuItem Item(string h, Action a) { var m = new MenuItem { Header = h }; m.Click += (_, _) => a(); return m; }
    static RowView Over(object o) { var d = o as DependencyObject; while (d != null && d is not DataGridRow) d = d is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); return (d as DataGridRow)?.Item as RowView; }
    /// Off where a selection decides what is exported: nothing may be chosen on the user's behalf.
    public bool SelectFirst { get; init; } = true;
    public void Show(IPaged p)
    {
        foreach (var c in Columns) if (c.ActualWidth > 0) widths[(string)c.SortMemberPath] = c.ActualWidth; list?.Close();
        if (!names.SequenceEqual(p.Columns)) { ItemsSource = null; Columns.Clear(); names = p.Columns; for (int i = 0; i < names.Length; i++) Columns.Add(new DataGridTextColumn { Header = names[i], SortMemberPath = names[i], Binding = new Binding($"[{i}]") { Mode = BindingMode.OneWay }, Width = widths.TryGetValue(names[i], out var w) ? w : Guess(names[i]), MinWidth = 40, ElementStyle = VirtualList.CountName(names[i]) ? Num : Cell }); }
        ItemsSource = list = new VirtualList(p, Dispatcher); foreach (var c in Columns) c.SortDirection = c.SortMemberPath == SortField ? SortDesc ? ListSortDirection.Descending : ListSortDirection.Ascending : null; if (Items.Count > 0) { ScrollIntoView(Items[0]); if (SelectFirst) SelectedIndex = 0; }
    }
    static readonly Style Cell = MakeCell(false), Num = MakeCell(true); static Style MakeCell(bool num) { var s = new Style(typeof(TextBlock)); s.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis)); s.Setters.Add(new Setter(VerticalAlignmentProperty, VerticalAlignment.Center)); if (num) { s.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right)); s.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 14, 0))); } return s; }
    static double Guess(string n) => n switch { "ArtifactID" or "Line" or "Status" => 95, "Documents" => 100, "Note" => 560, "evidence" or "What it means" => 380, _ when n.StartsWith("Production") => 210, _ when n.Contains("Custodian") => 200, _ => Math.Clamp(n.Length * 8 + 40, 110, 240) };
    protected override void OnSorting(DataGridSortingEventArgs e) { e.Handled = true; if (SortAsked == null) return; var f = e.Column.SortMemberPath; SortAsked(f, SortField == f && !SortDesc); }
    /// Column names in on-screen order, so an export or copy matches what is shown.
    public List<string> Shown => Columns.OrderBy(c => c.DisplayIndex).Select(c => c.SortMemberPath).ToList();
    void CopyCell() { if (CurrentItem is RowView { V: { } v } && CurrentColumn != null) Put(Fmt.Text(v[Array.IndexOf(names, CurrentColumn.SortMemberPath)]) ?? ""); }
    void CopyRows(bool head)
    {
        var idx = SelectedItems.OfType<RowView>().Select(r => r.Index).OrderBy(i => i).ToList(); if (idx.Count == 0) return; var ord = Columns.OrderBy(c => c.DisplayIndex).Select(c => Array.IndexOf(names, c.SortMemberPath)).ToArray(); var sb = new StringBuilder(); static string T(string s) => s == null ? "" : s.IndexOfAny(['\t', '\n', '\r', '"']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s; if (head) sb.AppendLine(string.Join('\t', ord.Select(i => T(names[i]))));
        for (int k = 0; k < idx.Count;) { int j = k; while (j + 1 < idx.Count && idx[j + 1] == idx[j] + 1 && j - k < 4999) j++; foreach (var r in list.Source.Page(idx[k], j - k + 1, default)) sb.AppendLine(string.Join('\t', ord.Select(i => T(Fmt.Text(r[i]))))); k = j + 1; } Put(sb.ToString()); App.Shell.Status($"Copied {idx.Count:N0} rows");
    }
    static void Put(string s) { try { Clipboard.SetDataObject(s, true); } catch (Exception) { App.Shell.Status("The clipboard is in use by another application. Try again.", true); } }
}
/// <summary>In-memory rows shown through the same grid (archive lists, small tables).</summary>
public sealed class Rows(string[] cols, List<object[]> rows) : IPaged { public long Count => rows.Count; public string[] Columns => cols; public object[][] Page(long o, int n, CancellationToken ct) => rows.Skip((int)o).Take(n).ToArray(); public List<object[]> All => rows; }
