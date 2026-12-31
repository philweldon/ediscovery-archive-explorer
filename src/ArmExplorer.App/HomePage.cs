using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ArmExplorer.Core;
namespace ArmExplorer.App;

public sealed class HomePage : Page
{
    public override string Title => "Home"; readonly StackPanel found = new(), recent = new(), engine = new(); readonly TextBlock arcPath = Ui.Text("Not chosen", 0, false, "Fg2", true), resPath = Ui.Text("", 0, false, "Fg", true); Action refresh;
    public HomePage()
    {
        var drop = Ui.Panel(Ui.Col(10, Ui.Text("Open an archive", 15, true), Ui.Note("Choose the ARM archive, and where its database should be restored. The two can be on different drives. Source files are only ever read."),
            Line("1. ARM archive", arcPath, Ui.Row(Ui.Btn("Open archive folder", PickFolder, "Primary"), Ui.Btn("Open .bak files", PickFiles))), Line("2. Restore location", resPath, Ui.Row(Ui.Btn("Choose folder", PickRestore, null, "The restored database is much larger than the backup. Pick a drive with enough room."))),
            Ui.Row(Ui.Btn("Load sample workspace", Sample, "Quiet", "Creates 20,000 invented documents so you can try every section without a backup"))), 18);
        Content = Ui.Scroll(Ui.Col(16, drop, engine, found, recent));
    }
    static UIElement Line(string label, TextBlock t, UIElement b) => Ui.Docked(Ui.Text(label, 0, true).W(140).Dock(Dock.Left), b.Dock(Dock.Right), t.M(0, 0, 12, 0));
    void ShowRestore() { var f = App.Cat.Settings.RestoreFolder; resPath.Text = f + "\n" + Disk.FreeText(f); }
    void PickRestore() { var d = new OpenFolderDialog { Title = "Choose where restored databases should go" }; if (d.ShowDialog(App.Shell) != true) return; App.Cat.Settings.RestoreFolder = d.FolderName; App.Cat.Save(); ShowRestore(); refresh?.Invoke(); }
    public override void Opened() { ShowRestore(); Engine(); Recent(); }
    void Engine()
    {
        engine.Children.Clear(); if (!string.IsNullOrWhiteSpace(App.Cat.Settings.SqlInstance) || SqlEngine.InstalledLocalDb().Count > 0) return; if (SqlEngine.InstalledInstances() is { Count: > 0 } full) { engine.Children.Add(Ui.Panel(Ui.Col(8, Ui.Text("Choose a database engine", 15, true, "Warn"), Ui.Note($"SQL Server is installed on this computer ({string.Join(", ", full.Select(x => x.Edition))}). Choose it in Settings to restore backups with it."), Ui.Row(Ui.Btn("Open Settings", () => { App.Shell.Go<SettingsPage>(); }))), 18)); return; }
        engine.Children.Add(Ui.Panel(Ui.Col(8, Ui.Text("Database engine needed", 15, true, "Warn"), Ui.Note("Restoring a .bak file needs Microsoft SQL Server LocalDB, which is not installed on this computer. It is free and works offline. Archives that are already imported open without it."), Ui.Row(Ui.Btn("Set up in Settings", () => { App.Shell.Go<SettingsPage>(); }))), 18));
    }
    void Recent()
    {
        recent.Children.Clear(); var l = App.Cat.All().Where(r => r.Status == "Ready").Take(6).ToList(); if (l.Count == 0) return; var p = new StackPanel(); foreach (var r in l) { var x = r; p.Children.Add(Ui.Docked(Ui.Btn(r.Id == Rec?.Id ? "Browse" : "Open", async () => { if (x.Id != Rec?.Id) await App.Shell.Open(x); if (x.DatabaseOnly) App.Shell.Go<CustodiansPage>(); else App.Shell.Go<DocumentsPage>(); }).Dock(Dock.Right), Ui.Col(1, Ui.Text(r.Name, 0, true), Ui.Text((r.DatabaseOnly ? "Database only" : $"{r.Documents:N0} documents") + $", imported {r.Imported:d MMM yyyy HH:mm}" + (r.Integrity == null ? "" : ". " + r.Integrity), 0, false, "Fg2"))).M(0, 6, 0, 6)); } recent.Children.Add(Ui.Panel(Ui.Col(8, Ui.Text("Imported archives", 15, true), p), 18));
    }
    void PickFolder() { var d = new OpenFolderDialog { Title = "Choose the ARM archive folder" }; if (d.ShowDialog(App.Shell) == true) Scan([d.FolderName]); }
    void PickFiles() { var d = new OpenFileDialog { Title = "Choose one or more parts of a backup", Filter = "SQL Server backups (*.bak)|*.bak|All files|*.*", Multiselect = true }; if (d.ShowDialog(App.Shell) == true) Scan(d.FileNames); }
    public async void Scan(string[] paths)
    {
        try
        {
            found.Children.Clear(); refresh = null; arcPath.Text = paths.Length == 1 ? paths[0] : $"{paths.Length} files in {Path.GetDirectoryName(paths[0])}"; arcPath.SetResourceReference(TextBlock.ForegroundProperty, "Fg"); App.Shell.Status("Looking for backups"); var sets = await Task.Run(() => ArchiveScanner.Scan(paths)); App.Shell.Status($"Found {sets.Count} backup(s)");
            var root = paths.Select(ArchiveFiles.FindRoot).FirstOrDefault(r => r != null); if (root != null) found.Children.Add(FilesCard(root, sets.Any(s => s.Role == "Workspace")));
            if (sets.Count == 0 && root != null) return; if (sets.Count == 0) { found.Children.Add(Ui.Panel(Ui.Note("No .bak files were found there. In an ARM archive they are normally in the Database folder."), 18)); return; } foreach (var s in sets) found.Children.Add(Card(s).M(0, found.Children.Count == 0 ? 0 : 12)); if (root != null && sets.Any(s => s.Role == "Workspace")) { var x = found.Children[0]; found.Children.RemoveAt(0); found.Children.Add(((Border)x).M(0, 12)); ((Border)found.Children[0]).Margin = new(0); }
        }
        catch (Exception x) { App.Report(x); }
    }
    static Border FilesCard(string root, bool hasDb)
    {
        bool audit = ArchiveFiles.HasAudit(root); return Ui.Panel(Ui.Col(8, Ui.Text(hasDb ? "Read the archive's other files" : "No workspace database in this archive", 15, true, hasDb ? "Fg" : "Warn"), Ui.Note((hasDb ? "The workspace backup below is the fuller source. " : "Without an EDDS backup, coding, fields and productions are not available. ") + (audit ? "The audit log can still name custodians, processing sources and documents that had activity. It needs no SQL Server and far less disk space than a restore." : "This archive has no audit log either, so only a list of its files can be read.")), Ui.Text(root, 0, false, "Fg2", true), Ui.Row(Ui.Btn("Read archive files", () => ReadFiles(root), hasDb ? null : "Primary"))), 18);
    }
    static async Task ReadFiles(string root)
    {
        ArchiveRecord r = null; if (!await App.Shell.Job("Reading archive files", (p, ct) => Task.Run(() => { var n = new DirectoryInfo(root).Name; r = new() { Id = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_files", Kind = "Database", Engine = "sample", Database = "Archive files", Imported = DateTime.Now, Status = "Reading", ArchiveRoot = root, Name = (n.Length > 48 ? n[..48] + "…" : n) + " (files only)" }; var d = App.Cat.Dir(r); Directory.CreateDirectory(d); try { var rep = ArchiveFiles.Build(root, Path.Combine(d, "source.duckdb"), App.Cat.Settings.TempFolder, App.Cat.Settings.MemoryMb, p, ct); r.Notes = rep.Notes; r.Seconds = rep.Elapsed.TotalSeconds; r.Status = "Ready"; App.Cat.Save(r); } catch { Directory.Delete(d, true); throw; } }, ct))) return;
        await App.Shell.Open(r); App.Shell.Go<CustodiansPage>(); MessageBox.Show(App.Shell, string.Join("\n\n", r.Notes) + "\n\nDatabase Explorer also lists DataSources, DocumentsSeen, AuditEvents and ArchiveFiles.", "Archive files");
    }
    Border Card(BackupSet s)
    {
        // Hashing reads every byte twice more, so it starts switched off for very large backups.
        var hash = new CheckBox { Content = $"Hash the source files before and after (reads {Fmt.Bytes(s.BackupBytes)} twice more)", IsChecked = App.Cat.Settings.HashSources && s.BackupBytes < 500L << 30 }; var body = new StackPanel(); void Fill()
        {
            body.Children.Clear(); var into = App.Cat.Settings.RestoreFolder; var free = Disk.Free(into); bool main = s.Role != "Processing (Invariant)";
            body.Children.Add(Ui.Row(Ui.Text(s.WorkspaceName != null && main ? s.WorkspaceName : s.OriginalDatabase ?? s.Name, 15, true), Ui.Text(s.Role, 0, false, "Fg2")));
            body.Children.Add(Ui.Facts(("Original database", s.OriginalDatabase ?? "Read the header to find out"), ("Files", s.PartsText + " in " + Path.GetDirectoryName(s.Files[0])), ("Backup date", s.BackupDate?.ToString("d MMM yyyy HH:mm") + (s.HeaderVerified ? "" : " (file date)")), ("SQL Server version", s.SqlVersion ?? "Unknown until the header is read"), ("Relativity version", s.RelativityVersion), ("Backup size", Fmt.Bytes(s.BackupBytes)), ("Estimated restored size", s.RestoredBytes > 0 ? Fmt.Bytes(s.RestoredBytes) : "Unknown until the header is read"), ("Restore to", $"{into} ({Disk.FreeText(into)})"), ("Encryption", s.Encrypted == true ? s.EncryptionNote ?? "Encrypted" : s.Encrypted == false ? "None" : "Unknown until the header is read"), ("Document count", "Counted during import"), ("Status", s.Complete ? "Not imported" : "Incomplete"), ("Details from", s.InfoSource)).M(0, 10, 0, 0));
            if (s.RestoredBytes > 0 && free < s.RestoredBytes * 1.02) body.Children.Add(Ui.Text($"The restore location needs {Fmt.Bytes(s.RestoredBytes * 1.02)} but has {Fmt.Bytes(free.Value)} free. Choose another drive under Restore location above.", 0, true, "Bad", true).M(0, 6)); if (s.DataBytes > 10L << 30) body.Children.Add(Ui.Text(s.DataBytes > 50L << 30 ? "Too large for LocalDB (50 GB limit in 2025, 10 GB in 2022). This needs a full SQL Server on this computer, chosen under Settings > Database engine." : "Over 10 GB, so this needs LocalDB 2025 or a full SQL Server on this computer.", 0, true, "Warn", true).M(0, 6)); foreach (var p in s.Problems) body.Children.Add(Ui.Text(p, 0, true, "Bad", true).M(0, 6)); if (!main) body.Children.Add(Ui.Note("This is the processing database. It can be searched for custodians and browsed table by table. Documents, coding and productions are in the workspace (EDDS) backup.").M(0, 6));
            var import = Ui.Btn(main ? "Restore and import" : "Restore and open", () => Import(s, Fill, into, hash.IsChecked == true), "Primary"); import.IsEnabled = s.Complete; (hash.Parent as Panel)?.Children.Remove(hash); body.Children.Add(hash.M(0, 10, 0, 0)); body.Children.Add(Ui.Row(import, Ui.Btn("Read backup header", async () => { var e = await App.Shell.Engine(); await e.Inspect(s); Fill(); if (e.Preflight(s, App.Cat.Settings.RestoreFolder) is { } stop) MessageBox.Show(App.Shell, stop, "Restore check"); }, null, "Asks SQL Server to read the backup's own header without restoring it"), Ui.Btn("SHA-256", () => Hash(s), null, "Calculates a hash for each source file")).M(0, 12, 0, 0));
        }
        Fill(); refresh += Fill; return Ui.Panel(body, 18);
    }
    static async Task Hash(BackupSet s)
    {
        var l = new List<object[]>(); if (!await App.Shell.Job("Hashing source files", async (p, ct) => { long d = 0; foreach (var f in s.Files) l.Add([Path.GetFileName(f), await Task.Run(() => ArchiveScanner.Sha256(f, new Progress<long>(n => p.Report(new("Hashing", (double)Interlocked.Add(ref d, n) / s.BackupBytes, Path.GetFileName(f)))), ct), ct)]); })) return;
        var g = new VirtualGrid(); g.Show(new Rows(["File", "SHA-256"], l)); g.Columns[0].Width = 280; g.Columns[1].Width = 520; Ui.Dialog("SHA-256 of source files", g, 900, 360).ShowDialog();
    }
    static async Task Import(BackupSet s, Action done, string into, bool hash)
    {
        ArchiveRecord r = null; bool ok = await App.Shell.Job("Importing " + (s.WorkspaceName ?? s.Name), async (p, ct) => { var e = await App.Shell.Engine(); r = await Pipeline.Import(App.Cat, e, s, p, ct, m => App.Shell.Dispatcher.InvokeAsync(() => MappingDialog.ReviewIfNeeded(m, e, s)).Task, into, hash); }); done(); App.Shell.RefreshArchives(); if (ok && r != null) { await App.Shell.Open(r); if (r.DatabaseOnly) { App.Shell.Go<CustodiansPage>(); return; } App.Shell.Go<DocumentsPage>(); if (r.Notes.Count > 0) App.Shell.Status($"Imported with {r.Notes.Count} note(s). See Import History.", true); }
    }
    static async Task Sample()
    {
        ArchiveRecord r = null; if (!await App.Shell.Job("Creating sample workspace", (p, ct) => Task.Run(() =>
        {
            r = new() { Id = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_sample", Name = "Sample workspace (invented data)", Database = "Sample", Engine = "sample", Imported = DateTime.Now, Status = "Importing" }; var d = App.Cat.Dir(r); Directory.CreateDirectory(d); var f = Path.Combine(d, "source.duckdb"); Synthetic.Create(f, 20000, App.Cat.Settings.TempFolder); using var s = new DuckSource(f); r.Map = SchemaResolver.Resolve(s, ct); var rep = Importer.Run(s, r.Map, App.Cat.DataFile(r), App.Cat.Settings.TempFolder, App.Cat.Settings.MemoryMb, p, ct); r.Documents = rep.Documents; r.Notes = rep.Notes; r.Seconds = rep.Elapsed.TotalSeconds; r.Status = "Ready"; App.Cat.Save(r);
        }, ct))) return; await App.Shell.Open(r); App.Shell.Go<DocumentsPage>();
    }
}
