using System.Diagnostics;
using ArmExplorer.Core;
// Command-line companion: benchmarks, and the end-to-end engine self-test against a genuine SQL Server backup.
var cmd = args.FirstOrDefault() ?? "help"; string Opt(string n, string d = null) { var i = Array.IndexOf(args, "--" + n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : d; }
switch (cmd)
{
    case "bench": Bench.Run(long.Parse(Opt("docs", "100000")), Opt("dir", Path.GetTempPath()), int.Parse(Opt("memory", "4096"))); return 0;
    case "synthetic": Synthetic.Create(Opt("out", "synthetic.duckdb"), long.Parse(Opt("docs", "10000"))); return 0;
    case "selftest": return await SelfTest.Run(Console.WriteLine, Opt("dir"), Opt("instance"), int.Parse(Opt("docs", "2000"))) ? 0 : 1;
    case "inspect": { foreach (var s in ArchiveScanner.Scan(args.Skip(1).Where(a => !a.StartsWith("--")))) Console.WriteLine($"{s.Role}: {s.Name} | {s.PartsText} | {s.SqlVersion} | backup {Fmt.Bytes(s.BackupBytes)} | restored {Fmt.Bytes(s.RestoredBytes)} | {s.InfoSource} {string.Join(" ", s.Problems)}"); return 0; }
    default: Console.WriteLine("eDiscoveryArchiveExplorerCli selftest [--dir folder] [--instance (local)\\NAME] [--docs n]\neDiscoveryArchiveExplorerCli bench --docs n --dir folder [--memory MB]\neDiscoveryArchiveExplorerCli synthetic --docs n --out file.duckdb\neDiscoveryArchiveExplorerCli inspect <file or folder>"); return 0;
}
static class Bench
{
    public static void Run(long n, string dir, int mem)
    {
        Directory.CreateDirectory(dir); var src = Path.Combine(dir, $"src_{n}.duckdb"); var dst = Path.Combine(dir, $"arc_{n}.duckdb"); var tmp = Path.Combine(dir, "tmp"); var me = Process.GetCurrentProcess(); void L(string k, double ms, string x = "") { me.Refresh(); Console.WriteLine($"{n}\t{k}\t{ms:0.0}\t{x}\tpeakMB={Peak() / 1048576}"); }
        double T(Action a) { var s = Stopwatch.StartNew(); a(); return s.Elapsed.TotalMilliseconds; } if (!File.Exists(src)) { L("generate", T(() => Synthetic.Create(src, n, tmp)), Fmt.Bytes(new FileInfo(src).Length)); return; }
        if (!File.Exists(dst)) { ImportReport rep = null; double ms; using (var s = new DuckSource(src)) { WorkspaceMap m = null; L("resolve schema", T(() => m = SchemaResolver.Resolve(s))); ms = T(() => rep = Importer.Run(s, m, dst, tmp, mem, null, default)); } L("import", ms, $"{rep.Documents} docs, {rep.Links} links, {rep.ProductionRecords} production records, {Fmt.Bytes(new FileInfo(dst).Length)}"); return; }
        using var w = new Workspace(dst, tmp, mem); var cols = Priority.All.Where(w.Has).ToList(); Condition C(string f, Op o, string v, string v2 = null) => new() { Field = f, Op = o, Value = v, Value2 = v2 };
        void Q(string name, Group g, string sort = null, bool desc = false) { Workspace.DocResult r = null; var ms = T(() => r = w.Search(g, sort, desc, cols)); var first = T(() => r.Page(0, 200, default)); var rnd = new Random(1); var l = new List<double>(); for (int i = 0; i < 10 && r.Count > 200; i++) l.Add(T(() => r.Page(rnd.NextInt64(r.Count - 200), 200, default))); L(name, ms, $"rows={r.Count} firstPage={first:0.0}ms randomPageMax={(l.Count > 0 ? l.Max() : 0):0.0}ms"); r.Dispose(); }
        Group G(params Condition[] c) => new() { Conditions = [.. c] }; Q("browse all", null); Q("exact control number", G(C(Priority.Control, Op.Equals, "DOC" + (n / 2).ToString("D9")))); Q("exact ArtifactID", G(C(Priority.Artifact, Op.Equals, (Synthetic.Doc0 + n / 2).ToString()))); Q("control number contains", G(C(Priority.Control, Op.Contains, "777"))); Q("custodian equals", G(C(Priority.Custodian, Op.Equals, "Person, 007")));
        Q("all custodian equals (multi)", G(C(Priority.AllCustodian, Op.Equals, "Person, 007"))); Q("production set + Bates prefix", G(C(Priority.ProdSet, Op.Equals, "PROD002"), C(Priority.Bates, Op.StartsWith, "XYZ00"))); Q("4-field AND/OR", new Group { Conditions = [C("File Size", Op.Between, "1000", "9000000"), C("Has Images", Op.Equals, "yes")], Groups = [new Group { Any = true, Conditions = [C(Priority.Custodian, Op.StartsWith, "person, 00"), C("Issues", Op.Equals, "Fraud")] }] });
        Q("sort all by Control Number desc", null, Priority.Control, true); Q("sort all by All Custodian", null, Priority.AllCustodian); var ids = Enumerable.Range(0, 100000).Select(i => "DOC" + ((long)i * 17 % (n + n / 10)).ToString("D9")).ToList(); Q("bulk list, 100,000 values", G(new Condition { Field = Priority.Control, Op = Op.InList, List = ids }));
        L("reconcile 100,000 values", T(() => { var r = w.Reconcile(ids, Priority.Control, false); ids.Clear(); })); L("full validation", T(() => { foreach (var _ in w.Validate()) { } })); var all = w.Search(null, null, false, cols);
        foreach (var f in Enum.GetValues<ExportFormat>()) { var p = Path.Combine(dir, "x" + Exporter.Extension(f)); ExportResult r = null; using var k = w.Connect(); var ms = T(() => r = Exporter.Run(k, all.ExportSql, f, p, null, default)); L("export all " + f, ms, $"{r.Rows} rows, {r.Sheets} sheets, {Fmt.Bytes(new FileInfo(p).Length)}"); File.Delete(p); }
        var cts = new CancellationTokenSource(100); var cm = Stopwatch.StartNew(); try { using var r = w.Search(null, "File Name", true, cols, cts.Token); L("cancel (finished first)", 0); } catch (Exception e) when (e is OperationCanceledException or DuckException) { L("cancel latency", cm.Elapsed.TotalMilliseconds - 100); }
    }
    static long Peak() { try { foreach (var l in File.ReadLines("/proc/self/status")) if (l.StartsWith("VmHWM")) return long.Parse(new string(l.Where(char.IsDigit).ToArray())) * 1024; } catch { } var p = Process.GetCurrentProcess(); return p.PeakWorkingSet64; }
}
