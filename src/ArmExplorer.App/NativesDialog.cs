using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ArmExplorer.Core;
namespace ArmExplorer.App;

/// <summary>Exports files from the archive folder, named by control number.</summary>
public static class NativesDialog
{
    public static async Task Show(Workspace.DocResult scope)
    {
        var rec = App.Shell.Rec; var ws = App.Shell.Ws; NativeExport.FileTable ft = null; List<TableInfo> tabs = []; ILookup<string, ColumnInfo> cols = null; string srcNote = null;
        try { App.Shell.Status("Looking for file records"); var s0 = await App.Shell.Source(rec); await Task.Run(() => { using (s0) { ft = NativeExport.FindFileTable(s0); tabs = s0.Tables(); cols = s0.Columns().ToLookup(c => c.Schema + "." + c.Table); } }); App.Shell.Status(rec.Name); } catch (EngineException x) { srcNote = x.Message; }
        string root = rec.ArchiveRoot, dest = null, csv = null; TextBlock lr = Ui.Text(root ?? "Not chosen", 0, false, "Fg", true), ld = Ui.Text("Not chosen", 0, false, "Fg", true), lc = Ui.Text("No file chosen", 0, false, "Fg2"); Window d = null;
        UIElement Row(string l, UIElement e) => Ui.Docked(Ui.Text(l, 0, false, "Fg2").W(170).Dock(Dock.Left), e).M(0, 4); UIElement Pick(TextBlock t, string title, Action<string> set) => Ui.Docked(Ui.Btn("Choose", () => { var o = new OpenFolderDialog { Title = title }; if (o.ShowDialog(d) == true) { set(o.FolderName); t.Text = o.FolderName; } }).Dock(Dock.Right), t);
        var from = new List<string>(); if (ft != null && ws != null) from.Add("Relativity file records (recommended)"); if (tabs.Count > 0) from.Add("A table in this database"); from.Add("A CSV or TXT list"); var mode = new ComboBox { ItemsSource = from, SelectedIndex = 0 }; var opt = new StackPanel();
        var type = new ComboBox { ItemsSource = ft?.Types.Select(t => t.Type == 0 ? $"Type 0: native files ({t.Count:N0})" : $"Type {t.Type} ({t.Count:N0})").ToList() }; if (ft?.Types.Count > 0) type.SelectedIndex = Math.Max(0, ft.Types.FindIndex(t => t.Type == 0));
        ComboBox B() => new() { IsTextSearchEnabled = true }; var tb = B(); tb.ItemsSource = tabs.Where(t => !t.IsView).Select(t => t.Full).ToList(); ComboBox ctl = B(), loc = B(), nam = B(), c1 = B(), c2 = B(); void Cols(ComboBox b, IEnumerable<string> l, bool blank = false) { b.ItemsSource = blank ? l.Prepend("(none)").ToList() : l.ToList(); if (blank) b.SelectedIndex = 0; } tb.SelectionChanged += (_, _) => { var l = cols[(string)tb.SelectedItem].Select(c => c.Name).ToList(); Cols(ctl, l); Cols(loc, l); Cols(nam, l, true); };
        void Options()
        {
            opt.Children.Clear(); switch ((string)mode.SelectedItem)
            {
                case "A table in this database": opt.Children.Add(Ui.Note("For databases without Relativity's own file records, such as Invariant. Choose the table that holds both the control number and the stored file path.").M(0, 2, 0, 4)); opt.Children.Add(Row("Table", tb)); opt.Children.Add(Row("Control number column", ctl)); opt.Children.Add(Row("File path column", loc)); opt.Children.Add(Row("Original name column", nam)); break;
                case "A CSV or TXT list": opt.Children.Add(Ui.Note("For example a load file or processing report, with one column of control numbers and one of file paths.").M(0, 2, 0, 4)); opt.Children.Add(Row("List", Ui.Docked(Ui.Btn("Choose", () => { var o = new OpenFileDialog { Filter = "CSV, TXT or TSV|*.csv;*.txt;*.tsv|All files|*.*" }; if (o.ShowDialog(d) != true) return; csv = o.FileName; lc.Text = Path.GetFileName(csv); var h = ListFile.Header(csv); Cols(c1, h); Cols(c2, h); }).Dock(Dock.Right), lc))); opt.Children.Add(Row("Control number column", c1)); opt.Children.Add(Row("File path column", c2)); break;
                default: opt.Children.Add(Ui.Note((scope == null || scope.Count == ws.DocumentCount ? $"All {ws.DocumentCount:N0} documents" : $"The {scope.Count:N0} documents in the current search") + ", using the storage path Relativity recorded for each file.").M(0, 2, 0, 4)); opt.Children.Add(Row("File type", type)); break;
            }
        }
        mode.SelectionChanged += (_, _) => Options(); Options(); var split = new ComboBox { ItemsSource = new[] { "One folder", "1,000 files per folder", "5,000 files per folder" }, SelectedIndex = 2, Width = 200 }; var hash = new CheckBox { Content = "Verify every copy with SHA-256 and record it in the report", IsChecked = true }; bool go = false;
        string Missing() { if (root == null || !Directory.Exists(root)) return "Choose the archive folder that holds the files."; if (dest == null) return "Choose a destination folder."; return (string)mode.SelectedItem switch { "A table in this database" when tb.SelectedItem == null || ctl.SelectedItem == null || loc.SelectedItem == null => "Choose the table, control number column and file path column.", "A CSV or TXT list" when csv == null || c1.SelectedItem == null || c2.SelectedItem == null => "Choose the list and its two columns.", _ => null }; }
        d = Ui.Dialog("Export natives by control number", Ui.Docked(Ui.Row(Ui.Btn("Check files", () => { if (Missing() is { } m) { MessageBox.Show(d, m, "Export natives"); return; } go = true; d.Close(); }, "Primary"), Ui.Btn("Close", () => d.Close())).M(0, 14).Dock(Dock.Bottom), Ui.Scroll(Ui.Col(6, Ui.Note("Files are copied from the archive and named by control number. The archive is not changed. You will see what was found before anything is copied."), srcNote == null ? null : Ui.Text(srcNote, 0, false, "Warn", true), Row("Archive folder", Pick(lr, "Choose the ARM archive folder", x => root = x)), Row("Export to", Pick(ld, "Choose where to put the exported files", x => { dest = x; })), Row("Names come from", mode), opt, Row("Folders", Ui.Row(split)), hash))), 700, 560); d.ShowDialog(); if (!go) return;

        var per = split.SelectedIndex switch { 0 => 0, 1 => 1000, _ => 5000 }; string how = (string)mode.SelectedItem, table = (string)tb.SelectedItem, kc = (string)ctl.SelectedItem, kl = (string)loc.SelectedItem, kn = nam.SelectedIndex > 0 ? (string)nam.SelectedItem : null; int i1 = c1.SelectedIndex, i2 = c2.SelectedIndex; long ty = ft?.Types.Count > 0 && type.SelectedIndex >= 0 ? ft.Types[type.SelectedIndex].Type : 0; bool sha = hash.IsChecked == true; NativeExport ex = null; NativeSummary sum = null; NativeResult res = null;
        try
        {
            using var src = how == "A CSV or TXT list" ? null : await App.Shell.Source(rec);
            if (!await App.Shell.Job("Checking files", (p, ct) => Task.Run(() =>
            {
                ex = new NativeExport(App.Cat.Settings.TempFolder); if (how.StartsWith("Relativity")) sum = ex.Prepare(root, NativeExport.FromFileTable(src, ft, ty, ct), Wanted(ws, scope, ct), per, p, ct); else if (how.StartsWith("A table")) sum = ex.Prepare(root, NativeExport.FromTable(src, table, kc, kl, kn, ct), null, per, p, ct); else sum = ex.Prepare(root, ListFile.Rows(csv, i1, i2).Select(x => new NativeItem(x.A, null, x.B, null)), null, per, p, ct);
            }, ct))) return;
            var msg = $"{sum.Ready:N0} of {sum.Documents:N0} files were found and can be exported ({Fmt.Bytes(sum.Bytes)}).\n\n" + (sum.NotInArchive > 0 ? $"Not in this archive: {sum.NotInArchive:N0}\n" : "") + (sum.Ambiguous > 0 ? $"More than one possible file, so not copied: {sum.Ambiguous:N0}\n" : "") + (sum.NoRecord > 0 ? $"No file recorded: {sum.NoRecord:N0}\n" : "") + (sum.Renamed > 0 ? $"Names adjusted (repeats, missing numbers or characters Windows does not allow): {sum.Renamed:N0}\n" : "") + $"\nDestination: {dest} ({Disk.FreeText(dest)})\n\n" + (sum.Ready == 0 ? "Nothing can be exported. A report listing the reasons will be saved." : "Start the export? A report listing every file will be saved with it.");
            if (!Ui.Confirm(msg)) return; if (!await App.Shell.Job("Exporting natives", (p, ct) => Task.Run(() => { res = ex.Copy(root, dest, sha, p, ct); }, ct))) { App.Shell.Status("Export stopped. Run it again with the same settings to continue; finished files are kept.", true); return; }
            App.Shell.Status($"Exported {res.Copied:N0} files" + (res.AlreadyThere > 0 ? $", {res.AlreadyThere:N0} were already there" : "") + (res.Failed > 0 ? $", {res.Failed:N0} could not be copied" : "") + ". Report: " + Path.GetFileName(res.Report), res.Failed > 0); if (Ui.Confirm(App.Shell.StatusText + "\n\nOpen the destination folder?")) Process.Start("explorer.exe", dest);
        }
        finally { ex?.Dispose(); }
    }
    static IEnumerable<(long, string)> Wanted(Workspace w, Workspace.DocResult scope, CancellationToken ct) { bool c = w.Has(Priority.Control); var r = (scope ?? w.Search(null, null, false, [Priority.Artifact])).With(c ? [Priority.Artifact, Priority.Control] : [Priority.Artifact]); using var k = w.Connect(); using var q = k.Stream(r.ExportSql, ct); while (q.Read()) yield return ((long)q[0], c ? Fmt.Text(q[1]) : null); }
}
