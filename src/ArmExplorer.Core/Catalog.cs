using System.Text.Json;
namespace ArmExplorer.Core;

public class Settings
{
    public string DataFolder { get; set; } public string RestoreFolder { get; set; } public string TempFolder { get; set; } public string SqlInstance { get; set; } = ""; public int MemoryMb { get; set; }
    public bool Dark { get; set; } public bool HashSources { get; set; } = true; public bool KeepRestored { get; set; } = true; public double TextSize { get; set; } = 12.5; public List<string> Columns { get; set; } public List<string> SqlHistory { get; set; } = [];
}
public class SourceFile { public string Path { get; set; } public long Bytes { get; set; } public DateTime ModifiedUtc { get; set; } public string Sha256 { get; set; } public string Sha256After { get; set; } }
public class ArchiveRecord
{
    /// "Workspace" has an analysis file. "Database" is browsed directly in the restored copy (for example Invariant).
    public string Kind { get; set; } = "Workspace"; public bool DatabaseOnly => Kind == "Database"; public string RestoreFolder { get; set; } public string ArchiveRoot { get; set; }
    public string Id { get; set; } public string Name { get; set; } public string Database { get; set; } public string SqlVersion { get; set; } public string RelativityVersion { get; set; } public DateTime? BackupDate { get; set; } public DateTime Imported { get; set; }
    public string Status { get; set; } = "Pending"; public string Error { get; set; } public long BackupBytes { get; set; } public long RestoredBytes { get; set; } public long Documents { get; set; } public double Seconds { get; set; }
    public List<SourceFile> Sources { get; set; } = []; public string SqlDatabase { get; set; } public string Engine { get; set; } public WorkspaceMap Map { get; set; } public List<string> Notes { get; set; } = []; public string Integrity { get; set; }
}

/// <summary>Local bookkeeping: every file the application creates lives under the folders named in Settings.</summary>
public sealed class Catalog
{
    static readonly JsonSerializerOptions J = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public string Root { get; } public Settings Settings { get; private set; }
    public Catalog(string root = null)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData); var now = Path.Combine(local, "eDiscoveryArchiveExplorer"); Root = root ?? (Directory.Exists(now) ? now : new[] { "ArmExplorer", "RelativityArmExplorer" }.Select(n => Path.Combine(local, n)).FirstOrDefault(d => File.Exists(Path.Combine(d, "settings.json")) || Directory.Exists(Path.Combine(d, "archives"))) ?? now); Directory.CreateDirectory(Root);
        try { Settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile)); } catch { Settings = new(); }
        Settings.DataFolder ??= Path.Combine(Root, "archives"); Settings.RestoreFolder ??= Path.Combine(Root, "restored"); Settings.TempFolder ??= Path.Combine(Root, "temp"); if (Settings.MemoryMb <= 0) Settings.MemoryMb = (int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1 << 20) / 2, 1024, 8192);
        try { foreach (var f in Directory.Exists(Settings.TempFolder) ? Directory.GetFiles(Settings.TempFolder, "*.duckdb*") : []) if (Path.GetFileName(f).StartsWith("work_") || Path.GetFileName(f).StartsWith("sql_")) try { File.Delete(f); } catch { } } catch { }
    }
    string SettingsFile => Path.Combine(Root, "settings.json"); public string LogFile => Path.Combine(Root, "logs", "diagnostic.log");
    static void Write(string p, string s) { Directory.CreateDirectory(Path.GetDirectoryName(p)); File.WriteAllText(p + ".tmp", s); File.Move(p + ".tmp", p, true); }
    public void Save() => Write(SettingsFile, JsonSerializer.Serialize(Settings, J)); public void Save(ArchiveRecord r) => Write(Path.Combine(Dir(r), "archive.json"), JsonSerializer.Serialize(r, J));
    public string Dir(ArchiveRecord r) => Path.Combine(Settings.DataFolder, r.Id); public string DataFile(ArchiveRecord r) => Path.Combine(Dir(r), "analysis.duckdb");
    public List<ArchiveRecord> All() { var l = new List<ArchiveRecord>(); if (Directory.Exists(Settings.DataFolder)) foreach (var d in Directory.GetDirectories(Settings.DataFolder)) { try { l.Add(JsonSerializer.Deserialize<ArchiveRecord>(File.ReadAllText(Path.Combine(d, "archive.json")))); } catch { } } return l.OrderByDescending(x => x.Imported).ToList(); }
    /// Diagnostic log: stages and errors only, stored locally, removable in Settings.
    public void Log(string m) { try { Directory.CreateDirectory(Path.GetDirectoryName(LogFile)); File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {m}\r\n"); } catch { } }
    public static long Size(string p) { try { return File.Exists(p) ? new FileInfo(p).Length : Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0; } }) : 0; } catch { return 0; } }
    /// The folder made for this database, once SQL Server has deleted its files. Only removed when empty.
    public static void RemoveFolder(ArchiveRecord r) { try { if (r.RestoreFolder != null && r.SqlDatabase != null) Directory.Delete(Path.Combine(r.RestoreFolder, r.SqlDatabase)); } catch { } }
    public async Task Delete(ArchiveRecord r, Func<Task<SqlEngine>> engine) { if (!string.IsNullOrEmpty(r.SqlDatabase)) { try { var e = await engine(); e.Drop(r.SqlDatabase); RemoveFolder(r); } catch (Exception x) { Log("Dropping " + r.SqlDatabase + " failed: " + x.Message); throw new EngineException("The restored SQL Server copy could not be removed, so nothing was deleted: " + x.Message, x); } } if (Directory.Exists(Dir(r))) Directory.Delete(Dir(r), true); }
}

public static class Pipeline
{
    /// <summary>Hash, restore, discover, import, then confirm the source files are untouched.</summary>
    public static async Task<ArchiveRecord> Import(Catalog cat, SqlEngine eng, BackupSet s, IProgress<ImportProgress> p, CancellationToken ct, Func<WorkspaceMap, Task<WorkspaceMap>> review = null, string restoreTo = null, bool? hashSources = null)
    {
        var into = restoreTo ?? cat.Settings.RestoreFolder; bool hash = hashSources ?? cat.Settings.HashSources; var t0 = System.Diagnostics.Stopwatch.StartNew(); var set = cat.Settings; if (!s.HeaderVerified) await eng.Inspect(s, ct);
        var stop = eng.Preflight(s, into); if (stop != null) throw new EngineException(stop);
        var id = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..4]; var r = new ArchiveRecord { Id = id, Name = s.WorkspaceName ?? s.OriginalDatabase ?? s.Name, Database = s.OriginalDatabase, SqlVersion = s.SqlVersion, RelativityVersion = s.RelativityVersion, BackupDate = s.BackupDate, BackupBytes = s.BackupBytes, RestoredBytes = s.RestoredBytes, Imported = DateTime.Now, Engine = eng.Info.DataSource, RestoreFolder = into, ArchiveRoot = ArchiveFiles.FindRoot(s.Files[0]) };
        try
        {
            foreach (var f in s.Files) { var i = new FileInfo(f); r.Sources.Add(new() { Path = f, Bytes = i.Length, ModifiedUtc = i.LastWriteTimeUtc }); } if (hash) await Hash(r, false, s.BackupBytes, p, ct);
            var db = "arm_" + id; r.Status = "Restoring"; cat.Save(r); await eng.Restore(s, db, into, new Progress<double>(x => p?.Report(new("Restoring backup", x, $"{Fmt.Bytes(x * s.RestoredBytes)} of {Fmt.Bytes(s.RestoredBytes)}"))), ct); r.SqlDatabase = db; r.Status = "Restored"; cat.Save(r);
            await ImportData(cat, eng, r, p, ct, review); if (!set.KeepRestored && !r.DatabaseOnly) { eng.Drop(db); Catalog.RemoveFolder(r); r.SqlDatabase = null; }
            if (hash) await Hash(r, true, s.BackupBytes, p, ct); bool same = r.Sources.All(x => { var i = new FileInfo(x.Path); return i.Exists && i.Length == x.Bytes && i.LastWriteTimeUtc == x.ModifiedUtc && x.Sha256 == x.Sha256After; });
            r.Integrity = same ? (hash ? "Source files unchanged (SHA-256 verified before and after)" : "Source files unchanged (size and modified time)") : "WARNING: a source file changed during the import"; r.Seconds = t0.Elapsed.TotalSeconds; cat.Save(r); return r;
        }
        catch (Exception e) { r.Status = ct.IsCancellationRequested ? "Cancelled" : r.SqlDatabase != null ? "Restored, not imported" : "Failed"; r.Error = e.Message; try { cat.Save(r); } catch { } cat.Log($"{r.Status}: {e.Message}"); throw; }
    }
    public static async Task ImportData(Catalog cat, SqlEngine eng, ArchiveRecord r, IProgress<ImportProgress> p, CancellationToken ct, Func<WorkspaceMap, Task<WorkspaceMap>> review = null)
    {
        using var src = eng.OpenSource(r.SqlDatabase); p?.Report(new("Reading workspace structure", 0, "")); var map = r.Map ?? await Task.Run(() => SchemaResolver.Resolve(src, ct), ct); if (review != null) map = await review(map) ?? throw new OperationCanceledException(); r.Map = map; cat.Save(r);
        if (map.DocumentTable == null) { r.Kind = "Database"; r.Map = null; r.Notes = ["This database has no Relativity Document table, so it is opened directly from the restored copy. Custodians, Database Explorer and SQL Query are available."]; r.Status = "Ready"; r.Error = null; cat.Save(r); return; }
        Directory.CreateDirectory(cat.Dir(r)); var tmp = cat.DataFile(r) + ".new"; var rep = await Task.Run(() => Importer.Run(src, map, tmp, cat.Settings.TempFolder, cat.Settings.MemoryMb, p, ct), ct); File.Move(tmp, cat.DataFile(r), true); r.Documents = rep.Documents; r.Notes = rep.Notes; r.Status = "Ready"; r.Error = null; cat.Save(r); cat.Log($"Imported {rep.Documents} documents in {rep.Elapsed.TotalSeconds:0.0}s");
    }
    static async Task Hash(ArchiveRecord r, bool after, long total, IProgress<ImportProgress> p, CancellationToken ct) { long done = 0; var pr = new Sync(n => { done += n; p?.Report(new(after ? "Confirming source files are unchanged" : "Hashing source files (SHA-256)", total == 0 ? 1 : (double)done / total, $"{Fmt.Bytes(done)} of {Fmt.Bytes(total)}")); }); foreach (var s in r.Sources) { var h = await ArchiveScanner.Sha256(s.Path, pr, ct); if (after) s.Sha256After = h; else s.Sha256 = h; } }
    sealed class Sync(Action<long> a) : IProgress<long> { public void Report(long v) => a(v); }
}
