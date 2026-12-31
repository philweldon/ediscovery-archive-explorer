using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using ArmExplorer.Core;
namespace ArmExplorer.App;

/// <summary>Small layout helpers so pages read as structure rather than property lists.</summary>
public static class Ui
{
    public static T Brush<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement { e.SetResourceReference(p, key); return e; }
    public static TextBlock Text(string s, double size = 0, bool bold = false, string color = "Fg", bool wrap = false) { var t = new TextBlock { Text = s, VerticalAlignment = VerticalAlignment.Center }; if (size > 0) t.FontSize = size; if (bold) t.FontWeight = FontWeights.SemiBold; if (wrap) t.TextWrapping = TextWrapping.Wrap; return t.Brush(TextBlock.ForegroundProperty, color); }
    public static TextBlock Note(string s) => Text(s, 0, false, "Fg2", true);
    public static Button Btn(string s, Action a, string style = null, string tip = null) { var b = new Button { Content = s, ToolTip = tip }; if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style); b.Click += (_, _) => { try { a(); } catch (Exception x) { App.Report(x); } }; return b; }
    public static Button Btn(string s, Func<Task> a, string style = null, string tip = null) { var b = new Button { Content = s, ToolTip = tip }; if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style); b.Click += async (_, _) => { b.IsEnabled = false; try { await a(); } catch (Exception x) { App.Report(x); } finally { b.IsEnabled = true; } }; return b; }
    public static StackPanel Row(params UIElement[] c) => Stack(Orientation.Horizontal, 8, c); public static StackPanel Col(double gap, params UIElement[] c) => Stack(Orientation.Vertical, gap, c);
    static StackPanel Stack(Orientation o, double gap, UIElement[] c) { var p = new StackPanel { Orientation = o }; bool first = true; foreach (var x in c) { if (x == null) continue; if (!first && x is FrameworkElement f) f.Margin = o == Orientation.Horizontal ? new Thickness(gap + f.Margin.Left, f.Margin.Top, f.Margin.Right, f.Margin.Bottom) : new Thickness(f.Margin.Left, gap + f.Margin.Top, f.Margin.Right, f.Margin.Bottom); first = false; p.Children.Add(x); } return p; }
    public static T M<T>(this T e, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement { e.Margin = new(l, t, r, b); return e; }
    public static T W<T>(this T e, double w) where T : FrameworkElement { e.Width = w; return e; }
    public static T Dock<T>(this T e, Dock d) where T : UIElement { DockPanel.SetDock(e, d); return e; }
    public static DockPanel Docked(params UIElement[] c) { var p = new DockPanel(); foreach (var x in c) if (x != null) p.Children.Add(x); return p; }
    public static Border Panel(UIElement c, double pad = 14) => new Border { Child = c, Padding = new(pad), BorderThickness = new(1) }.Brush(Border.BackgroundProperty, "Panel").Brush(Border.BorderBrushProperty, "Line");
    public static Grid Rows(params (GridLength H, UIElement E)[] r) { var g = new Grid(); foreach (var (h, e) in r) { g.RowDefinitions.Add(new() { Height = h }); if (e != null) { Grid.SetRow(e, g.RowDefinitions.Count - 1); g.Children.Add(e); } } return g; }
    public static Grid Cols(params (GridLength W, UIElement E)[] r) { var g = new Grid(); foreach (var (w, e) in r) { g.ColumnDefinitions.Add(new() { Width = w }); if (e != null) { Grid.SetColumn(e, g.ColumnDefinitions.Count - 1); g.Children.Add(e); } } return g; }
    public static GridSplitter SplitV() => new() { Width = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new(5, 0, 5, 0) }; public static GridSplitter SplitH() => new() { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Margin = new(0, 5, 0, 5) };
    public static readonly GridLength Auto = GridLength.Auto, Star = new(1, GridUnitType.Star); public static GridLength Px(double d) => new(d); public static GridLength St(double d) => new(d, GridUnitType.Star);
    /// Label and value pairs in two aligned columns.
    public static Grid Facts(params (string K, string V)[] f) { var g = new Grid(); g.ColumnDefinitions.Add(new() { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new()); foreach (var (k, v) in f) { if (v == null) continue; g.RowDefinitions.Add(new() { Height = GridLength.Auto }); var a = Text(k, 0, false, "Fg2").M(0, 2, 18, 2); a.VerticalAlignment = VerticalAlignment.Top; var b = new TextBox { Text = v, IsReadOnly = true, BorderThickness = new(0), Background = Brushes.Transparent, Padding = new(0), MinHeight = 0, TextWrapping = TextWrapping.Wrap }.M(0, 2, 0, 2); Grid.SetRow(a, g.RowDefinitions.Count - 1); Grid.SetRow(b, g.RowDefinitions.Count - 1); Grid.SetColumn(b, 1); g.Children.Add(a); g.Children.Add(b); } return g; }
    public static ScrollViewer Scroll(UIElement e) => new() { Content = e, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    public static Window Dialog(string title, UIElement body, double w, double h) => new Window { Title = title, Owner = App.Shell, Icon = App.Shell.Icon, Width = w, Height = h, Content = new Border { Child = body, Padding = new(18) }, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false, FontSize = App.Cat.Settings.TextSize }.Also(d => d.PreviewKeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; d.Close(); } });
    public static bool Confirm(string m) => MessageBox.Show(m, "eDiscovery Archive Explorer", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK;
    public static (string Path, ExportFormat F)? AskExport(string name) { var d = new SaveFileDialog { FileName = name, Filter = "CSV (*.csv)|*.csv|Tab-separated (*.tsv)|*.tsv|Excel workbook (*.xlsx)|*.xlsx|Parquet (*.parquet)|*.parquet|JSON (*.json)|*.json" }; return d.ShowDialog(App.Shell) == true ? (d.FileName, (ExportFormat)(d.FilterIndex - 1)) : null; }
    public static async Task Export(Func<DuckConn> open, string sql, string name)
    {
        if (AskExport(name) is not var (path, f)) return; ExportResult r = null; if (!await App.Shell.Job("Exporting " + Path.GetFileName(path), (p, ct) => Task.Run(() => { using var c = open(); r = Exporter.Run(c, sql, f, path, new Progress<long>(n => p.Report(new("Exporting", -1, $"{n:N0} rows"))), ct); }, ct))) return;
        App.Shell.Status($"Exported {r.Rows:N0} rows to {Path.GetFileName(path)}" + (r.Sheets > 1 ? $" on {r.Sheets} worksheets (Excel's row limit)" : "") + (r.TruncatedCells > 0 ? $". {r.TruncatedCells:N0} cells were cut to Excel's 32,767-character limit; use CSV or Parquet for full text" : ""));
    }
}
