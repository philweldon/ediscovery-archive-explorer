using System.Windows;
using System.Windows.Controls;
using ArmExplorer.Core;
namespace ArmExplorer.App;

/// <summary>Custodian search for databases that are not workspaces, such as Invariant.</summary>
public sealed class FinderView : UserControl
{
    readonly VirtualGrid places = new(), values = new(); readonly TextBlock head = Ui.Text("", 0, true), note = Ui.Note(""), vt = Ui.Text("", 0, true); readonly Button read; List<CustodianFinding> found = []; CustodianFinder finder; ISourceDb src; ArchiveRecord rec; CustodianFinding cur;
    static readonly string[] P = ["Where", "What", "Evidence", "Rows", "Result"], V = ["Value", "ID", "Records"];
    public FinderView()
    {
        read = Ui.Btn("Read values", ReadValues, null, "Reads this column from the whole table. Large tables can take a long time; you can cancel."); var left = Ui.Docked(head.M(0, 0, 0, 8).Dock(Dock.Top), places); var right = Ui.Docked(Ui.Docked(Ui.Row(read, Ui.Btn("Export", Export)).Dock(Dock.Right), vt).M(0, 0, 0, 6).Dock(Dock.Top), note.M(0, 0, 0, 8).Dock(Dock.Top), values);
        Content = Ui.Docked(Ui.Docked(Ui.Row(Ui.Btn("Search again", () => Run(rec)), Ui.Btn("What was searched", ShowLog)).Dock(Dock.Right), Ui.Note("Places in this database that refer to custodians. Strong means a table or column is named for them. Clue and Possible need checking.")).M(0, 0, 0, 10).Dock(Dock.Top), Ui.Cols((Ui.St(1.15), left), (Ui.Auto, Ui.SplitV()), (Ui.St(1), right))); places.RowFocused += v => Show(found.FirstOrDefault(f => f.Location == (string)v[0] && f.What == (string)v[1]));
    }
    public async Task Run(ArchiveRecord r)
    {
        rec = r; found = []; cur = null; head.Text = "Searching"; vt.Text = note.Text = ""; read.IsEnabled = false; places.Show(new Rows(P, [])); values.Show(new Rows(V, [])); src?.Dispose(); src = await App.Shell.Source(r); var f = finder = new CustodianFinder(src); List<CustodianFinding> l = null;
        if (!await App.Shell.Job("Looking for custodians", (p, ct) => Task.Run(() => l = f.Find(p, ct), ct))) { head.Text = "Search stopped"; return; } if (rec != r) return; found = l; int s = l.Count(x => x.Strength == "Strong"); head.Text = l.Count == 0 ? "No reference to custodians was found" : $"{l.Count} places found, {s} strong"; Fill(); if (l.Count == 0) note.Text = "Nothing in the readable parts of this database mentions custodians. Choose What was searched to see any large or undecodable tables that were left out.";
    }
    void Fill() { places.Show(new Rows(P, found.Select(f => new object[] { f.Location, f.What, f.Strength, f.Rows < 0 ? null : f.Rows, f.State }).ToList())); places.Columns[0].Width = 270; places.Columns[1].Width = 170; places.Columns[2].Width = 75; places.Columns[3].Width = 90; places.Columns[4].Width = 130; }
    void Show(CustodianFinding f) { if (f == null) return; cur = f; vt.Text = f.Location; note.Text = f.Explain + (f.Pending ? $" This table has {(f.Rows < 0 ? "an unknown number of" : f.Rows.ToString("N0"))} rows, so it is only read when you choose Read values." : ""); read.IsEnabled = f.Pending; values.Show(new Rows(V, f.Values.Select(x => new object[] { x.Value, x.Id, x.Records }).ToList())); values.Columns[0].Width = 330; values.Columns[1].Width = 90; }
    async Task ReadValues() { if (cur is not { Pending: true } f) return; if (await App.Shell.Job("Reading " + f.Location, (_, ct) => Task.Run(() => finder.Read(f, ct), ct))) { int i = found.IndexOf(f); Fill(); places.SelectedIndex = i; Show(f); } read.IsEnabled = cur?.Pending == true; }
    async Task Export() { var f = cur; if (f == null || f.Values.Count == 0) { App.Shell.Status("There are no values to export", true); return; } using var db = new DuckDb(); using (var c = db.Connect()) { c.Exec("CREATE TABLE v(\"Value\" VARCHAR, \"ID\" VARCHAR, \"Records\" BIGINT, \"Found In\" VARCHAR, \"Evidence\" VARCHAR)"); using var a = c.Appender("v"); foreach (var x in f.Values) { a.Add(x.Value); a.Add(x.Id); a.Add((object)x.Records); a.Add(f.Location); a.Add(f.Strength); a.EndRow(); } a.Close(); } await Ui.Export(db.Connect, "SELECT * FROM v ORDER BY rowid", "custodians"); }
    void ShowLog() => Ui.Dialog("What was searched", new TextBox { Text = finder == null || finder.Log.Count == 0 ? "All readable tables were searched." : "Every table and column name was checked. The contents of all small tables were searched. Exceptions and binary columns:\r\n\r\n" + string.Join("\r\n", finder.Log), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalContentAlignment = VerticalAlignment.Top, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 760, 520).ShowDialog();
}
