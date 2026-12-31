using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ArmExplorer.Core;
namespace ArmExplorer.App;

public abstract class Page : UserControl { public abstract string Title { get; } public virtual void Opened() { } public virtual void ArchiveChanged() { } public virtual Task Refresh() => Task.CompletedTask; protected static Workspace W => App.Shell.Ws; protected static ArchiveRecord Rec => App.Shell.Rec; }

public sealed class Shell : Window
{
    public Workspace Ws { get; private set; } public ArchiveRecord Rec { get; private set; } SqlEngine engine; readonly ListBox nav = new(); readonly Page[] pages; readonly ContentControl host = new() { Focusable = false }; readonly ComboBox arcs = new() { MinWidth = 300 };
    readonly TextBlock title = Ui.Text("", 20, true), status = Ui.Text("Ready"), jobText = Ui.Text(""), facts = Ui.Text("", 0, false, "Fg2"); readonly ProgressBar bar = new() { Width = 220, Maximum = 1 }; readonly Button cancel; readonly StackPanel jobBox; CancellationTokenSource job; bool filling;
    public Shell()
    {
        App.Shell = this; SetResourceReference(StyleProperty, typeof(Window)); Title = "eDiscovery Archive Explorer"; Width = Math.Min(1440, SystemParameters.WorkArea.Width * .94); Height = Math.Min(920, SystemParameters.WorkArea.Height * .94); MinWidth = 1160; MinHeight = 600; WindowStartupLocation = WindowStartupLocation.CenterScreen; AllowDrop = true; FontSize = App.Cat.Settings.TextSize; Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico"));
        status.TextTrimming = TextTrimming.CharacterEllipsis; cancel = Ui.Btn("Cancel", () => job?.Cancel()); cancel.MinHeight = 22; cancel.Padding = new(10, 1, 10, 1); jobBox = Ui.Row(jobText, bar, cancel); jobBox.Visibility = Visibility.Collapsed;
        pages = [new HomePage(), new DocumentsPage(), new ProductionsPage(), new CustodiansPage(), new ValidationPage(), new DatabasePage(), new SqlPage(), new HistoryPage(), new SettingsPage()];
        nav.SetResourceReference(BackgroundProperty, "NavBg"); nav.BorderThickness = new(0); nav.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "Nav"); foreach (var p in pages) nav.Items.Add(p.Title); nav.SelectionChanged += (_, _) => Go(nav.SelectedIndex);
        var brand = Ui.Col(1, Ui.Text("eDiscovery", 17, true, "NavOn"), Ui.Text("Archive Explorer", 17, true, "NavOn"), Ui.Text("For Relativity ARM files", 11, false, "NavFg")).M(22, 18, 12, 16); var foot = Ui.Text("Offline. No data leaves this computer.", 11, false, "NavFg", true).M(22, 10, 14, 14); var side = Ui.Docked(brand.Dock(System.Windows.Controls.Dock.Top), foot.Dock(System.Windows.Controls.Dock.Bottom), nav); side.SetResourceReference(Panel.BackgroundProperty, "NavBg");
        arcs.SelectionChanged += async (_, _) => { if (!filling && arcs.SelectedItem is ComboBoxItem { Tag: ArchiveRecord r } && r.Id != Rec?.Id) await Guard(() => Open(r)); };
        var head = Ui.Docked(Ui.Row(facts, Ui.Text("Archive", 0, false, "Fg2").M(10), arcs).Dock(System.Windows.Controls.Dock.Right), title).M(22, 14, 22, 12); var foot2 = new Border { BorderThickness = new(0, 1, 0, 0), Padding = new(22, 6, 22, 6), Child = Ui.Docked(jobBox.Dock(System.Windows.Controls.Dock.Right), status) }.Brush(Border.BorderBrushProperty, "Line").Brush(Border.BackgroundProperty, "Panel"); foot2.MinHeight = 36;
        Content = Ui.Cols((Ui.Px(204), side), (Ui.Star, Ui.Rows((Ui.Auto, head), (Ui.Star, host.M(22, 0, 22, 16)), (Ui.Auto, foot2)))); nav.SelectedIndex = 0; RefreshArchives();
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] f) { nav.SelectedIndex = 0; ((HomePage)pages[0]).Scan(f); } }; DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        PreviewKeyDown += (_, e) => { if (Keyboard.Modifiers == ModifierKeys.Control && e.Key >= Key.D1 && e.Key <= Key.D9) { nav.SelectedIndex = e.Key - Key.D1; e.Handled = true; } else if (e.Key == Key.F5 && host.Content is Page p) { e.Handled = true; _ = Guard(p.Refresh); } }; Closing += (_, e) => { if (job != null) { if (!Ui.Confirm("Work is still running. Cancel it and close?")) { e.Cancel = true; return; } job.Cancel(); } Ws?.Dispose(); };
        Loaded += async (_, _) => { var r = App.Cat.All().FirstOrDefault(x => x.Status == "Ready"); if (r != null) await Guard(() => Open(r)); };
    }
    void Go(int i) { if (i < 0) return; host.Content = pages[i]; title.Text = pages[i].Title; if (job == null) Status(Rec == null ? "Ready" : Rec.Name); try { pages[i].Opened(); } catch (Exception x) { App.Report(x); } }
    public T Go<T>() where T : Page { int i = Array.FindIndex(pages, p => p is T); if (nav.SelectedIndex == i) Go(i); else nav.SelectedIndex = i; return (T)pages[i]; }
    public void Status(string s, bool warn = false) { status.Text = s; status.ToolTip = s; status.SetResourceReference(TextBlock.ForegroundProperty, warn ? "Warn" : "Fg"); }
    static async Task Guard(Func<Task> f) { try { await f(); } catch (Exception x) { App.Report(x); } }
    public void RefreshArchives() { filling = true; arcs.Items.Clear(); foreach (var r in App.Cat.All().Where(r => r.Status == "Ready")) { var i = new ComboBoxItem { Content = $"{r.Name}  ({r.Imported:d MMM yyyy})", Tag = r }; arcs.Items.Add(i); if (r.Id == Rec?.Id) arcs.SelectedItem = i; } filling = false; }
    public async Task Open(ArchiveRecord r)
    {
        if (r.DatabaseOnly) { Close(false); Rec = r; facts.Text = "Database only"; RefreshArchives(); foreach (var p in pages) p.ArchiveChanged(); Go(nav.SelectedIndex); Status(r.Name + " is open. Custodians, Database Explorer and SQL Query are available."); return; }
        var f = App.Cat.DataFile(r); if (!File.Exists(f)) throw new FileNotFoundException("The analysis file for this archive is missing. Import the archive again."); Close(false); Status("Opening " + r.Name); var s = App.Cat.Settings; Ws = await Task.Run(() => new Workspace(f, s.TempFolder, s.MemoryMb)); Rec = r; facts.Text = $"{Ws.DocumentCount:N0} documents"; RefreshArchives(); foreach (var p in pages) p.ArchiveChanged(); Go(nav.SelectedIndex); Status($"{r.Name}: {Ws.DocumentCount:N0} documents ready");
    }
    public void Close(bool notify) { Ws?.Dispose(); Ws = null; Rec = null; facts.Text = ""; if (notify) { RefreshArchives(); foreach (var p in pages) p.ArchiveChanged(); } }
    public async Task<SqlEngine> Engine(bool restart = false) { if (engine == null || restart) { engine = null; Status("Starting the local SQL Server engine"); engine = await SqlEngine.Start(App.Cat.Settings.SqlInstance); Status($"{engine.Info.Edition} {engine.Info.Version} is ready"); } return engine; }
    public string StatusText => status.Text; public void ForgetEngine() => engine = null;
    /// The source database behind an archive: the restored SQL Server copy, or the file behind the sample workspace.
    public async Task<ISourceDb> Source(ArchiveRecord r) { if (r.Engine == "sample") return new DuckSource(Path.Combine(App.Cat.Dir(r), "source.duckdb")); if (string.IsNullOrEmpty(r.SqlDatabase)) throw new EngineException("The restored SQL Server copy of this archive was removed after import. Import the backup again with \"Keep restored database\" switched on in Settings."); var e = await Engine(); return await Task.Run(() => { if (!e.Exists(r.SqlDatabase)) throw new EngineException("The restored database is no longer on the local SQL Server engine. Import the backup again."); return e.OpenSource(r.SqlDatabase); }); }
    /// <summary>One long task at a time, with progress and Cancel in the status bar. Returns false when cancelled or failed.</summary>
    public async Task<bool> Job(string name, Func<IProgress<ImportProgress>, CancellationToken, Task> work)
    {
        if (job != null) { MessageBox.Show(this, "Another task is running. Wait for it to finish or cancel it first.", Title); return false; } using var cts = job = new CancellationTokenSource(); jobBox.Visibility = Visibility.Visible; jobText.Text = name; bar.IsIndeterminate = true; cancel.IsEnabled = true; Status(name); var last = DateTime.MinValue;
        var p = new Progress<ImportProgress>(x => { if ((DateTime.Now - last).TotalMilliseconds < 80 && x.Fraction < 1) return; last = DateTime.Now; jobText.Text = x.Stage + (x.Detail == "" ? "" : ": " + x.Detail); bar.IsIndeterminate = x.Fraction < 0; if (x.Fraction >= 0) bar.Value = x.Fraction; if (cts.IsCancellationRequested) { jobText.Text = "Cancelling"; cancel.IsEnabled = false; } });
        try { await work(p, cts.Token); Status(name + ": finished"); return true; }
        catch (Exception x) when (cts.IsCancellationRequested || x is OperationCanceledException) { Status(name + ": cancelled"); return false; }
        catch (Exception x) { Status(name + ": failed", true); App.Report(x); return false; } finally { job = null; jobBox.Visibility = Visibility.Collapsed; }
    }
}
