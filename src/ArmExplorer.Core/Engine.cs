using System.Data.SqlClient;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
namespace ArmExplorer.Core;

public class EngineException(string message, Exception inner = null) : Exception(message, inner);
public record EngineInfo(string DataSource, string Version, string Edition, int Major, long MaxDataBytes, bool IsLocalDb);

/// <summary>Drives a genuine local SQL Server engine. Backups are only ever named in RESTORE ... FROM DISK, which opens them read-only.</summary>
public sealed class SqlEngine
{
    /// Not shown to users. Changing it would hide databases restored by earlier versions.
    /// The Store version has its own instance, so the two versions cannot disturb each other.
    public static string InstanceName => StoreApp.Packaged ? "eDiscoveryArchive" : "ArmExplorer";
    readonly string dataSource; public EngineInfo Info { get; private set; } public string ServiceAccount { get; private set; }
    SqlEngine(string ds) => dataSource = ds;

    /// <summary>Remote servers are refused by design: only this computer's instances can be named.</summary>
    public static bool IsLocal(string ds)
    {
        if (string.IsNullOrWhiteSpace(ds)) return false; ds = ds.Trim();
        if (ds.IndexOfAny([';', '=', ',']) >= 0) return false;
        return Regex.IsMatch(ds, @"^(\(localdb\)\\[\w .\-]+|(\.|\(local\)|localhost|" + Regex.Escape(Environment.MachineName) + @")(\\[\w$\-]+)?)$", RegexOptions.IgnoreCase);
    }
    string Conn(string db) => new SqlConnectionStringBuilder { DataSource = dataSource, InitialCatalog = db, IntegratedSecurity = true, Pooling = false, ConnectTimeout = 60, ApplicationName = "eDiscovery Archive Explorer" }.ConnectionString;
    public SqlServerSource OpenSource(string db) => new(Conn(db), db);

    /// <summary>Installed LocalDB versions, highest first. Read from the registry key documented for the LocalDB instance API.</summary>
    public static List<Version> InstalledLocalDb()
    {
        var l = new List<Version>(); if (!OperatingSystem.IsWindows()) return l;
        using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions");
        if (k != null) foreach (var n in k.GetSubKeyNames()) if (Version.TryParse(n, out var v)) l.Add(v);
        return l.OrderByDescending(v => v).ToList();
    }
    /// Full SQL Server instances on this computer, as names accepted in Settings, with their edition.
    public static List<(string Name, string Edition, int Major)> InstalledInstances()
    {
        var l = new List<(string, string, int)>(); if (!OperatingSystem.IsWindows()) return l; const string b = @"SOFTWARE\Microsoft\Microsoft SQL Server"; using var k = Registry.LocalMachine.OpenSubKey(b + @"\Instance Names\SQL"); if (k == null) return l;
        foreach (var n in k.GetValueNames()) { using var s = Registry.LocalMachine.OpenSubKey($@"{b}\{k.GetValue(n)}\Setup"); l.Add((n.Equals("MSSQLSERVER", StringComparison.OrdinalIgnoreCase) ? "." : @".\" + n, s?.GetValue("Edition") as string ?? "SQL Server", int.TryParse((s?.GetValue("Version") as string)?.Split('.')[0], out var m) ? m : 0)); } return l;
    }
    static string Tool(Version v) { var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft SQL Server", v.Major + "0", "Tools", "Binn", "SqlLocalDB.exe"); return File.Exists(p) ? p : "SqlLocalDB.exe"; }
    static string RunTool(Version v, params string[] args)
    {
        var si = new ProcessStartInfo(Tool(v)) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var a in args) si.ArgumentList.Add(a);
        using var p = Process.Start(si); var e = p.StandardError.ReadToEndAsync(); var o = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        if (p.ExitCode != 0) throw new EngineException($"SqlLocalDB {string.Join(' ', args)} failed: {(o + " " + e.Result).Trim()}"); return o;
    }

    public static async Task<SqlEngine> Start(string preferredInstance = null, CancellationToken ct = default) => await Task.Run(() =>
    {
        SqlEngine e;
        if (!string.IsNullOrWhiteSpace(preferredInstance))
        {
            if (!IsLocal(preferredInstance)) throw new EngineException("Only SQL Server instances on this computer can be used. Remote connections are disabled by design.");
            e = new SqlEngine(preferredInstance.Trim());
        }
        else
        {
            var v = InstalledLocalDb(); if (v.Count == 0) throw new EngineException("No SQL Server engine is installed. Install SQL Server LocalDB from Settings > Database engine, or name a local SQL Server instance there.");
            // One private instance per major version, so an upgrade never collides with an older instance's system databases.
            var name = InstanceName + v[0].Major; RunTool(v[0], "create", name, v[0].ToString(2)); RunTool(v[0], "start", name); e = new SqlEngine(@"(localdb)\" + name);
        }
        ct.ThrowIfCancellationRequested(); e.Probe(); return e;
    }, ct);
    void Probe()
    {
        using var c = new SqlConnection(Conn("master"));
        try { c.Open(); } catch (SqlException x) { throw new EngineException($"Could not connect to the local SQL Server engine {dataSource}: {x.Message}", x); }
        using var k = c.CreateCommand(); k.CommandText = "SELECT CAST(SERVERPROPERTY('ProductVersion') AS nvarchar(50)), CAST(SERVERPROPERTY('Edition') AS nvarchar(100)), CAST(SERVERPROPERTY('EngineEdition') AS int), CAST(ISNULL(SERVERPROPERTY('IsLocalDB'),0) AS int), IS_SRVROLEMEMBER('sysadmin')";
        using var r = k.ExecuteReader(); r.Read(); var ver = r.GetString(0); int major = int.Parse(ver.Split('.')[0]);
        if (r.GetInt32(4) != 1) throw new EngineException("Restoring needs sysadmin rights on the local SQL Server instance. The current Windows user does not have them.");
        bool isLocal = r.GetInt32(3) == 1; string edition = r.GetString(1); long max = r.GetInt32(2) == 4 ? (major >= 17 ? 50L << 30 : 10L << 30) : long.MaxValue;
        r.Close(); if (!isLocal) try { k.CommandText = "SELECT TOP (1) service_account FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server (%'"; ServiceAccount = k.ExecuteScalar() as string; } catch (SqlException) { }
        Info = new(dataSource, ver, edition, major, max, isLocal);
    }

    static string Disks(IEnumerable<string> f) => string.Join(", ", f.Select(x => "DISK = N" + Q.Str(x)));
    static object Col(SqlDataReader r, string n) { for (int i = 0; i < r.FieldCount; i++) if (r.GetName(i).Equals(n, StringComparison.OrdinalIgnoreCase)) return r.IsDBNull(i) ? null : r.GetValue(i); return null; }

    /// <summary>Asks SQL Server to read the backup's own headers. Nothing is restored.</summary>
    public async Task Inspect(BackupSet s, CancellationToken ct = default) => await Task.Run(() =>
    {
        using var c = new SqlConnection(Conn("master")); c.Open(); using var k = c.CreateCommand(); k.CommandTimeout = 0; using var reg = ct.Register(() => { try { k.Cancel(); } catch { } });
        try
        {
            var ids = new HashSet<string>(); var seq = new HashSet<int>(); int family = 0;
            foreach (var f in s.Files)
            {
                k.CommandText = "RESTORE LABELONLY FROM " + Disks([f]); using var r = k.ExecuteReader(); if (!r.Read()) continue;
                ids.Add(Convert.ToString(Col(r, "MediaSetId"))); seq.Add(Convert.ToInt32(Col(r, "FamilySequenceNumber"))); family = Convert.ToInt32(Col(r, "FamilyCount"));
            }
            if (ids.Count > 1) throw new EngineException("These files come from different backups (their media set identifiers differ). Select only parts of one backup.");
            s.ExpectedParts = family; s.MissingParts = Enumerable.Range(1, family).Except(seq).ToList();
            if (!s.Complete) throw new EngineException($"This backup was written as {family} parts and part(s) {string.Join(", ", s.MissingParts)} are missing. All parts are required.");
            k.CommandText = "RESTORE HEADERONLY FROM " + Disks(s.Files); int sets = 0;
            using (var r = k.ExecuteReader()) while (r.Read())
                {
                    if (Convert.ToInt32(Col(r, "BackupType")) != 1) continue; sets++;
                    s.OriginalDatabase = Col(r, "DatabaseName") as string; s.BackupDate = Col(r, "BackupFinishDate") as DateTime?;
                    s.SqlVersion = $"{Col(r, "SoftwareVersionMajor")}.{Col(r, "SoftwareVersionMinor")}.{Col(r, "SoftwareVersionBuild")}";
                    if (Col(r, "EncryptorThumbprint") != null) { s.Encrypted = true; s.EncryptionNote = $"Backup encryption ({Col(r, "KeyAlgorithm")})"; } else s.Encrypted = false;
                    s.Position = Convert.ToInt32(Col(r, "Position"));
                }
            if (sets == 0) throw new EngineException("The file holds no full database backup (only differential or log backups were found).");
            k.CommandText = $"RESTORE FILELISTONLY FROM {Disks(s.Files)} WITH FILE = {s.Position}"; s.LogicalFiles.Clear();
            using (var r = k.ExecuteReader()) while (r.Read())
                {
                    s.LogicalFiles.Add(new((string)Col(r, "LogicalName"), (string)Col(r, "Type"), Convert.ToInt64(Col(r, "Size"))));
                    if (Col(r, "TDEThumbprint") != null) { s.Encrypted = true; s.EncryptionNote = "Transparent Data Encryption: the original certificate is needed"; }
                }
            s.RestoredBytes = s.LogicalFiles.Sum(x => x.Bytes); s.DataBytes = s.LogicalFiles.Where(x => x.Type == "D").Sum(x => x.Bytes); s.HeaderVerified = true; s.InfoSource = "SQL Server backup header";
        }
        catch (SqlException x) { ct.ThrowIfCancellationRequested(); throw Explain(x); }
    }, ct);

    public string Preflight(BackupSet s, string dir)
    {
        if (!s.Complete) return $"Part(s) {string.Join(", ", s.MissingParts)} are missing.";
        if (int.TryParse(s.SqlVersion?.Split('.')[0], out var mj) && mj > Info.Major) return $"The backup was made by SQL Server version {s.SqlVersion}, newer than this engine ({Info.Version}). SQL Server cannot restore a backup to an older version. Install a newer LocalDB.";
        if (s.DataBytes > Info.MaxDataBytes) return $"The database holds {Fmt.Bytes(s.DataBytes)} of data files. {Info.Edition} is limited to {Fmt.Bytes(Info.MaxDataBytes)} per database. Install a full SQL Server on this computer (Standard, Enterprise, Developer or Evaluation edition) and choose it in Settings > Database engine. LocalDB 2025 is enough up to 50 GB.";
        if (Info.IsLocalDb && s.LogicalFiles.Any(f => f.Type == "S")) return "The backup contains FILESTREAM or memory-optimised data, which LocalDB does not support. Use a full local SQL Server instance.";
        Directory.CreateDirectory(dir); long free = Disk.Free(dir) ?? long.MaxValue; var fmt = Disk.Format(dir);
        if (fmt is "FAT32" or "FAT" && s.LogicalFiles.Any(f => f.Bytes >= 4L << 30)) return $"The drive for {dir} is formatted as {fmt}, which cannot hold files over 4 GB. Use an NTFS drive.";
        if (s.RestoredBytes * 1.02 > free) return $"Restoring needs {Fmt.Bytes(s.RestoredBytes * 1.02)} in {dir}, but only {Fmt.Bytes(free)} is free. Choose a restore location on a larger drive.";
        return null;
    }

    public async Task Restore(BackupSet s, string dbName, string dir, IProgress<double> progress, CancellationToken ct) => await Task.Run(() =>
    {
        var stop = Preflight(s, dir); if (stop != null) throw new EngineException(stop);
        // Each database gets its own folder. A full instance runs under a service account, which needs access to it.
        dir = Path.Combine(dir, dbName); Directory.CreateDirectory(dir); if (!Info.IsLocalDb) Disk.Grant(dir, ServiceAccount);
        var moves = new List<string>(); int i = 0; foreach (var f in s.LogicalFiles) moves.Add($"MOVE N{Q.Str(f.LogicalName)} TO N{Q.Str(Path.Combine(dir, $"{dbName}_{i++}{(f.Type == "L" ? ".ldf" : f.Type == "S" ? "" : i == 1 ? ".mdf" : ".ndf")}"))}");
        using var c = new SqlConnection(Conn("master")); c.Open(); using var k = c.CreateCommand(); k.CommandTimeout = 0;
        k.CommandText = "SELECT @@SPID"; int spid = Convert.ToInt32(k.ExecuteScalar());
        k.CommandText = $"RESTORE DATABASE {Q.Id(dbName)} FROM {Disks(s.Files)} WITH FILE = {s.Position}, {string.Join(", ", moves)}, RECOVERY";
        using var done = new CancellationTokenSource(); var poll = Task.Run(async () =>
        {
            using var p = new SqlConnection(Conn("master")); await p.OpenAsync();
            while (!done.IsCancellationRequested) { using var q = p.CreateCommand(); q.CommandText = "SELECT percent_complete FROM sys.dm_exec_requests WHERE session_id=" + spid; if (await q.ExecuteScalarAsync() is float f) progress?.Report(f / 100.0); try { await Task.Delay(500, done.Token); } catch { } }
        });
        bool ok = false;
        try
        {
            using (ct.Register(() => { try { k.Cancel(); } catch { } })) k.ExecuteNonQuery();
            ct.ThrowIfCancellationRequested(); Harden(dbName); ok = true; progress?.Report(1);
        }
        catch (SqlException x) { ct.ThrowIfCancellationRequested(); if (x.Errors.Cast<SqlError>().Any(e => e.Number is 5123 or 5133 or 3156 or 3634)) throw new EngineException($"SQL Server could not create the database files in {dir}. Check that the drive is connected and that SQL Server's account{(ServiceAccount == null ? "" : $" ({ServiceAccount})")} has Full control of the folder.\n\nSQL Server said: {x.Message}", x); throw Explain(x); }
        finally { done.Cancel(); try { poll.Wait(5000); } catch { } if (!ok) { try { Drop(dbName); } catch { } try { Directory.Delete(dir); } catch { } } }
    }, ct);

    /// <summary>Applied to the restored working copy only: untrusted triggers off, least-privilege reader added, then READ_ONLY.</summary>
    void Harden(string db)
    {
        var n = Q.Id(db);
        Admin(db, "DISABLE TRIGGER ALL ON DATABASE");
        Admin("master", $"ALTER DATABASE {n} SET TRUSTWORTHY OFF");
        Admin(db, $"IF USER_ID('{SqlServerSource.ReaderUser}') IS NULL CREATE USER {SqlServerSource.ReaderUser} WITHOUT LOGIN; ALTER ROLE db_datareader ADD MEMBER {SqlServerSource.ReaderUser}; GRANT VIEW DEFINITION TO {SqlServerSource.ReaderUser}; DENY INSERT, UPDATE, DELETE, ALTER TO {SqlServerSource.ReaderUser};");
        Admin("master", $"ALTER DATABASE {n} SET READ_ONLY WITH ROLLBACK IMMEDIATE");
    }
    /// One statement batch as sent; SqlClient sessions already have QUOTED_IDENTIFIER on, and CREATE SCHEMA must open its batch.
    public void Admin(string db, string sql) { using var c = new SqlConnection(Conn(db)); c.Open(); using var k = c.CreateCommand(); k.CommandTimeout = 0; k.CommandText = sql; k.ExecuteNonQuery(); }
    public bool Exists(string db) { using var c = new SqlConnection(Conn("master")); c.Open(); using var k = c.CreateCommand(); k.CommandText = "SELECT CASE WHEN DB_ID(@n) IS NULL THEN 0 ELSE 1 END"; k.Parameters.AddWithValue("@n", db); return (int)k.ExecuteScalar() == 1; }
    public void Drop(string db) => Admin("master", $"IF DB_ID(N{Q.Str(db)}) IS NOT NULL BEGIN IF DATABASEPROPERTYEX(N{Q.Str(db)},'Status')='ONLINE' ALTER DATABASE {Q.Id(db)} SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE {Q.Id(db)}; END");

    /// <summary>Self-test helper: writes a genuine multi-part SQL Server backup from any source laid out like a database.</summary>
    public List<string> WriteBackup(ISourceDb src, string dbName, string dir, int parts)
    {
        Directory.CreateDirectory(dir); Drop(dbName); Admin("master", $"CREATE DATABASE {Q.Id(dbName)} ON (NAME='d', FILENAME=N{Q.Str(Path.Combine(dir, dbName + ".mdf"))}) LOG ON (NAME='l', FILENAME=N{Q.Str(Path.Combine(dir, dbName + ".ldf"))})");
        try
        {
            Admin("master", $"ALTER DATABASE {Q.Id(dbName)} SET RECOVERY SIMPLE");
            var cols = src.Columns().GroupBy(c => (c.Schema, c.Table)).ToDictionary(g => g.Key, g => g.OrderBy(c => c.Ordinal).ToList());
            foreach (var sc in src.Tables().Select(t => t.Schema).Distinct().Where(x => x != "main" && x != "dbo")) Admin(dbName, "CREATE SCHEMA " + Q.Id(sc));
            foreach (var t in src.Tables().Where(t => !t.IsView))
            {
                var cl = cols[(t.Schema, t.Name)]; string T(string d) => d switch { "bigint" => "bigint", "integer" => "int", "boolean" => "bit", "timestamp" => "datetime", "double" => "float", _ => "nvarchar(450)" };
                bool pk = cl[0].Name == "ArtifactID"; Admin(dbName, $"CREATE TABLE {t.Sql} ({string.Join(", ", cl.Select((c, i) => Q.Id(c.Name) + " " + T(c.Type) + (pk && i == 0 ? " NOT NULL PRIMARY KEY" : " NULL")))})");
                using var bc = new SqlBulkCopy(Conn(dbName), SqlBulkCopyOptions.TableLock) { DestinationTableName = t.Sql, BatchSize = 20000, BulkCopyTimeout = 0 };
                using var dt = new System.Data.DataTable(); foreach (var c in cl) dt.Columns.Add(c.Name, typeof(object));
                void Flush() { if (dt.Rows.Count > 0) { bc.WriteToServer(dt); dt.Clear(); } }
                foreach (var row in src.Query("SELECT * FROM " + t.Sql)) { dt.Rows.Add(row.Select(x => x is Dec d ? d.ToString() : x ?? DBNull.Value).ToArray()); if (dt.Rows.Count >= 20000) Flush(); }
                Flush();
            }
            var files = Enumerable.Range(1, parts).Select(i => Path.Combine(dir, $"{dbName}_Part_{i}_of_{parts}.bak")).ToList(); foreach (var f in files) File.Delete(f);
            Admin("master", $"BACKUP DATABASE {Q.Id(dbName)} TO {Disks(files)} WITH INIT, FORMAT, CHECKSUM"); return files;
        }
        finally { Drop(dbName); }
    }

    static EngineException Explain(SqlException x)
    {
        var n = x.Errors.Cast<SqlError>().Select(e => e.Number).ToHashSet(); string m =
            n.Contains(3169) ? "The backup was made by a newer SQL Server version than the installed engine. Install a newer LocalDB." :
            n.Contains(33111) ? "The backup is encrypted. It can only be restored where the original certificate or key is installed; ask the archive's provider for an unencrypted copy or the certificate." :
            n.Contains(3132) || n.Contains(3231) ? "Some parts of this multi-part backup are missing. Select every part." :
            n.Contains(3241) || n.Contains(3242) || n.Contains(3203) || n.Contains(3183) || n.Contains(3189) ? "SQL Server reports that a backup file is damaged, incomplete or not a SQL Server backup." :
            n.Contains(1827) || n.Contains(1105) ? "The restored database would exceed the size limit of this free SQL Server edition. Use LocalDB 2025 (50 GB) or a local instance without this limit." :
            n.Contains(3257) || n.Contains(112) ? "There is not enough free disk space for the restored database." :
            n.Contains(3201) ? "SQL Server could not open the backup file. If you use a full SQL Server instance, its service account needs read access to the folder." :
            "SQL Server could not complete the operation.";
        return new EngineException(m + "\n\nSQL Server said: " + string.Join(" ", x.Errors.Cast<SqlError>().Take(4).Select(e => $"[{e.Number}] {e.Message}")), x);
    }
}
