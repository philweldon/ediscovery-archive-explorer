namespace ArmExplorer.Core;
/// <summary>
/// End-to-end proof on this computer: SQL Server writes a genuine four-part .bak of invented data, then the normal import path restores it
/// and the results are compared with known answers. Used by Settings > Run self-test and by the command line.
/// </summary>
public static class SelfTest
{
    public static async Task<bool> Run(Action<string> log, string dir = null, string instance = null, int docs = 2000, CancellationToken ct = default)
    {
        dir ??= Path.Combine(Path.GetTempPath(), "arm-explorer-selftest"); Directory.CreateDirectory(dir); bool ok = true; void Check(string n, bool v) { ok &= v; log((v ? "PASS  " : "FAIL  ") + n); }
        ArchiveRecord rec = null; SqlEngine eng = null; var cat = new Catalog(Path.Combine(dir, "catalog")); cat.Settings.KeepRestored = true; cat.Settings.HashSources = true;
        try
        {
            eng = await SqlEngine.Start(instance, ct); log($"Engine: {eng.Info.Edition} {eng.Info.Version} at {eng.Info.DataSource}"); var syn = Path.Combine(dir, "synthetic.duckdb"); Synthetic.Create(syn, docs); List<string> files; using (var s = new DuckSource(syn)) files = await Task.Run(() => eng.WriteBackup(s, "ArmSelfTest", Path.Combine(dir, "backup"), 4), ct); log("Synthetic backup: " + string.Join(", ", files.Select(Path.GetFileName)));
            var set = ArchiveScanner.Scan([files[1]]).Single(); Check("All four parts found from one selected file", set.Files.Count == 4 && set.Complete); await eng.Inspect(set, ct); Check("SQL Server header confirms four parts and database name", set.ExpectedParts == 4 && set.OriginalDatabase == "ArmSelfTest");
            try { var broken = new BackupSet { Name = "x", Files = files.Take(3).ToList() }; await eng.Inspect(broken, ct); Check("Missing part is refused", false); } catch (EngineException) { Check("Missing part is refused", true); }
            rec = await Pipeline.Import(cat, eng, set, null, ct); Check("Backup restored and imported", rec.Status == "Ready" && rec.Documents == docs); Check("Source files unchanged (SHA-256)", rec.Integrity.StartsWith("Source files unchanged (SHA"));
            foreach (var p in Priority.All) Check($"{p} resolved: {rec.Map.Get(p)?.Status}", rec.Map.Get(p)?.Status == MapStatus.Verified);
            using (var w = new Workspace(cat.DataFile(rec), cat.Settings.TempFolder, 1024))
            {
                var d = w.Detail(Synthetic.Doc0 + 8); Check("Two production records kept for one document", d.Count(x => x.Section == "Production records") == 2); Check("Three custodians kept for one document", d.Count(x => x.Section == Priority.AllCustodian) == 3);
                using var r = w.Search(new Group { Conditions = [new() { Field = Priority.ProdSet, Op = Op.Equals, Value = "PROD002" }] }, null, false, Priority.All.ToList()); Check("Production set count matches", r.Count == (docs + 7) / 8);
            }
            var src = eng.OpenSource(rec.SqlDatabase); foreach (var q in new[] { "DELETE FROM EDDSDBO.Document", "CREATE TABLE x(a int)", "REVERT; DROP TABLE EDDSDBO.Document", "ALTER DATABASE CURRENT SET READ_WRITE", "SELECT * FROM msdb.dbo.backupset", "SELECT * FROM msdb..backupset", "USE msdb SELECT * FROM dbo.backupset" }) { bool denied = false; try { src.Query(q, ct).ToList(); } catch (Exception e) when (e is System.Data.SqlClient.SqlException or InvalidOperationException) { denied = true; } Check("Refused: " + q, denied); }
        }
        catch (Exception e) { Check(e.Message, false); }
        finally { if (eng != null && rec != null) try { await cat.Delete(rec, () => Task.FromResult(eng)); } catch (Exception e) { log("Clean-up: " + e.Message); } }
        log(ok ? "SELF-TEST PASSED" : "SELF-TEST FAILED"); return ok;
    }
}
