using System.Text.RegularExpressions;
namespace ArmExplorer.Core;

public enum MapKind { Unresolved, Column, Lookup, Link, Production }
public enum MapStatus { Unresolved, Inferred, Verified, Manual }

/// <summary>Where one Relativity field physically lives, and how that was established.</summary>
public class FieldMap
{
    public string Name { get; set; } public long? FieldId { get; set; } public int? TypeId { get; set; } public string TypeName { get; set; }
    public MapKind Kind { get; set; } public MapStatus Status { get; set; } public string Evidence { get; set; } = "";
    public bool Priority { get; set; } public bool Include { get; set; } = true;
    /// Column/Lookup: column on the Document table. Link: relation table with document and target key columns.
    public string Column { get; set; } public string LinkTable { get; set; } public string LinkDocColumn { get; set; } public string LinkTargetColumn { get; set; } public string LinkFilter { get; set; }
    public string NameTable { get; set; } public string NameKey { get; set; } public string NameColumn { get; set; }
    /// Production fields: column on the production record table (see ProductionMap).
    public string SqlType { get; set; }
    public FieldMap Clone() => (FieldMap)MemberwiseClone();
}
/// <summary>One row per document per production. Kept as records so Bates numbers stay paired with their production set.</summary>
public class ProductionMap
{
    public string Table { get; set; } public string KeyColumn { get; set; } public string DocColumn { get; set; } public string BeginColumn { get; set; } public string EndColumn { get; set; } public string SetColumn { get; set; }
    public string SetNameTable { get; set; } public string SetNameKey { get; set; } public string SetNameColumn { get; set; }
    public MapStatus Status { get; set; } public string Evidence { get; set; } = "";
}
public class WorkspaceMap
{
    public string DocumentTable { get; set; } public string DocumentKey { get; set; } = "ArtifactID"; public long DocumentCount { get; set; }
    public List<FieldMap> Fields { get; set; } = []; public ProductionMap Production { get; set; } public List<string> Log { get; set; } = [];
    public FieldMap Get(string n) => Fields.FirstOrDefault(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase));
}
public static class Priority
{
    public const string Control = "Control Number", Artifact = "ArtifactID", Custodian = "Custodian", AllCustodian = "All Custodian", Bates = "Production::Begin Bates", ProdSet = "Production::Production Set", EndBates = "Production::End Bates";
    public static readonly string[] All = [Control, Artifact, Custodian, AllCustodian, Bates, ProdSet];
    /// Display names seen across workspaces. A match is still confirmed against the physical schema before use.
    public static readonly Dictionary<string, string[]> Names = new()
    {
        [Control] = ["Control Number", "ControlNumber", "Document Identifier", "Doc ID", "DocID"], [Custodian] = ["Custodian", "Custodian Name", "Primary Custodian"],
        [AllCustodian] = ["All Custodian", "All Custodians", "AllCustodians", "Custodian All", "All Custodian(s)"],
    };
}

/// <summary>
/// Resolves display names to storage using the workspace's own metadata tables. Every table and column is checked to exist before
/// it is queried, relationship direction is confirmed by sampling keys, and whatever cannot be confirmed is reported, not assumed.
/// </summary>
public sealed class SchemaResolver
{
    readonly ISourceDb src; readonly CancellationToken ct; readonly WorkspaceMap map = new();
    readonly Dictionary<string, TableInfo> tables; readonly Dictionary<string, List<ColumnInfo>> cols; TableInfo doc;
    record F(long Id, string Name, int Type, int ObjType, long? ViewField, long? CodeType, long? AssocType, bool Identifier) { public string Column; }
    List<F> fields = []; readonly Dictionary<long, string> objNames = []; readonly Dictionary<long, string> typeNames = []; List<object[]> relations; readonly Dictionary<long, TableInfo> objTables = [];
    static readonly Dictionary<int, string> TypeNames = new() { [0] = "Fixed-length text", [1] = "Whole number", [2] = "Date", [3] = "Yes/No", [4] = "Long text", [5] = "Single choice", [6] = "Decimal", [7] = "Currency", [8] = "Multiple choice", [9] = "File", [10] = "Single object", [11] = "User", [13] = "Multiple object" };

    SchemaResolver(ISourceDb s, CancellationToken t)
    {
        src = s; ct = t; tables = s.Tables(t).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.OrderBy(x => x.IsView).ThenBy(x => x.Schema.Equals("EDDSDBO", StringComparison.OrdinalIgnoreCase) ? 0 : 1).First(), StringComparer.OrdinalIgnoreCase);
        cols = s.Columns(t).GroupBy(c => c.Schema + "." + c.Table, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
    }
    public static WorkspaceMap Resolve(ISourceDb s, CancellationToken ct = default) => new SchemaResolver(s, ct).Run();
    TableInfo T(string n) => n != null && tables.TryGetValue(n, out var t) ? t : null;
    ColumnInfo C(TableInfo t, params string[] names) { if (t == null || !cols.TryGetValue(t.Full, out var l)) return null; foreach (var n in names) { var c = l.FirstOrDefault(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); if (c != null) return c; } return null; }
    static string Norm(string s) => Regex.Replace(s ?? "", @"[^\p{L}\p{N}]", "").ToLowerInvariant();
    static long? L(object o) => o == null ? null : Convert.ToInt64(o);
    void Log(string m) => map.Log.Add(m);

    WorkspaceMap Run()
    {
        doc = T("Document"); if (doc == null || C(doc, "ArtifactID") == null) { Log("No Document table with an ArtifactID column was found. This may not be a Relativity workspace database; use field mapping to choose a document table."); foreach (var p in Priority.All) map.Fields.Add(new() { Name = p, Priority = true, Evidence = "No Document table found" }); return map; }
        map.DocumentTable = doc.Full; map.DocumentKey = C(doc, "ArtifactID").Name; map.DocumentCount = doc.Rows; Log($"Document table: {doc.Full} ({doc.Rows:N0} rows).");
        LoadFields(); LoadObjects(); LoadRelations();
        map.Fields.Add(new() { Name = Priority.Artifact, Priority = true, Kind = MapKind.Column, Column = map.DocumentKey, Status = MapStatus.Verified, TypeName = "Whole number", Evidence = $"{doc.Full}.{map.DocumentKey}", SqlType = C(doc, "ArtifactID").Type });
        foreach (var f in fields.Where(f => f.ObjType == 10)) { ct.ThrowIfCancellationRequested(); var m = ResolveDoc(f); if (m != null && !m.Name.Equals("Artifact ID", StringComparison.OrdinalIgnoreCase)) map.Fields.Add(m); }
        Orphans(); Name(Priority.Control, true); Name(Priority.Custodian, false); Name(Priority.AllCustodian, false); ResolveProduction();
        foreach (var p in Priority.All) if (map.Get(p) == null) map.Fields.Add(new() { Name = p, Priority = true, Evidence = "Not found in this workspace's field definitions" });
        var order = Priority.All.ToList(); map.Fields = map.Fields.OrderBy(f => { var i = order.IndexOf(f.Name); return i < 0 ? 99 : i; }).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var f in map.Fields) if (f.Priority) Log($"{f.Name}: {f.Status} - {f.Evidence}"); return map;
    }

    void LoadFields()
    {
        var t = T("Field"); var id = C(t, "ArtifactID"); var nm = C(t, "DisplayName"); var ty = C(t, "FieldTypeID"); var ot = C(t, "FieldArtifactTypeID");
        if (id == null || nm == null || ty == null || ot == null) { Log("Field definitions could not be read (Field table or its expected columns are absent). Columns are matched by name only."); return; }
        string O(params string[] n) { var c = C(t, n); return c == null ? "NULL" : Q.Id(c.Name); }
        foreach (var r in src.Query($"SELECT {Q.Id(id.Name)}, {Q.Id(nm.Name)}, {Q.Id(ty.Name)}, {Q.Id(ot.Name)}, {O("ArtifactViewFieldID")}, {O("CodeTypeID")}, {O("AssociativeArtifactTypeID")}, {O("FieldCategoryID")} FROM {t.Sql}", ct))
            if (r[1] != null && r[2] != null && r[3] != null) fields.Add(new((long)L(r[0]), Convert.ToString(r[1]), (int)L(r[2]), (int)L(r[3]), L(r[4]), L(r[5]), L(r[6]), L(r[7]) == 2));
        Log($"{fields.Count:N0} field definitions read from {t.Full}, {fields.Count(f => f.ObjType == 10):N0} on Document.");
        var v = T("ArtifactViewField"); var vi = C(v, "ArtifactViewFieldID"); var vc = C(v, "ColumnName");
        if (vi != null && vc != null) { var d = new Dictionary<long, string>(); foreach (var r in src.Query($"SELECT {Q.Id(vi.Name)}, {Q.Id(vc.Name)} FROM {v.Sql}", ct)) if (r[0] != null && r[1] != null) d[(long)L(r[0])] = Convert.ToString(r[1]); foreach (var f in fields) if (f.ViewField is long k && d.TryGetValue(k, out var c)) f.Column = c; Log($"Physical column names read from {v.Full}."); }
        else Log("ArtifactViewField not available: physical columns are matched by simplified display name.");
    }
    void LoadObjects()
    {
        var t = T("ObjectType"); var id = C(t, "DescriptorArtifactTypeID", "ArtifactTypeID"); var nm = C(t, "Name"); if (id != null && nm != null) foreach (var r in src.Query($"SELECT {Q.Id(id.Name)}, {Q.Id(nm.Name)} FROM {t.Sql}", ct)) if (r[0] != null && r[1] != null) objNames[(long)L(r[0])] = Convert.ToString(r[1]);
        t = T("ArtifactType"); id = C(t, "ArtifactTypeID"); nm = C(t, "ArtifactType"); if (id != null && nm != null) foreach (var r in src.Query($"SELECT {Q.Id(id.Name)}, {Q.Id(nm.Name)} FROM {t.Sql}", ct)) if (r[0] != null && r[1] != null) typeNames[(long)L(r[0])] = Convert.ToString(r[1]);
    }
    void LoadRelations()
    {
        var t = T("ObjectsFieldRelation"); var c = new[] { "RelationalTableSchemaName", "FieldArtifactId1", "FieldArtifactId2", "RelationalTableFieldColumnName1", "RelationalTableFieldColumnName2" }.Select(n => C(t, n)).ToArray();
        if (t != null && c.All(x => x != null)) { relations = src.Query($"SELECT {string.Join(", ", c.Select(x => Q.Id(x.Name)))} FROM {t.Sql}", ct).ToList(); Log($"{relations.Count:N0} object relationships read from {t.Full}."); } else { relations = []; Log("ObjectsFieldRelation not available: relation tables are located by their f<id>f<id> name."); }
    }
    TableInfo ObjTable(long type)
    {
        if (objTables.TryGetValue(type, out var t)) return t; var cand = new List<string>(); if (typeNames.TryGetValue(type, out var a)) cand.Add(a); if (objNames.TryGetValue(type, out var b)) { cand.Add(Regex.Replace(b, @"[^\p{L}\p{N}_]", "")); cand.Add(b); }
        t = cand.Select(T).FirstOrDefault(x => x != null && C(x, "ArtifactID") != null) ?? tables.Values.FirstOrDefault(x => cand.Any(n => Norm(n) == Norm(x.Name)) && C(x, "ArtifactID") != null); return objTables[type] = t;
    }
    /// Object display names: Artifact.TextIdentifier is common to every object; the object's own Name column is the fallback.
    bool Names(FieldMap m, long? type)
    {
        var a = T("Artifact"); var id = C(a, "ArtifactID"); var tx = C(a, "TextIdentifier"); if (id != null && tx != null) { (m.NameTable, m.NameKey, m.NameColumn) = (a.Full, id.Name, tx.Name); return true; }
        var o = type is long t ? ObjTable(t) : null; id = C(o, "ArtifactID"); tx = C(o, "Name", "FullName", "DisplayName"); if (id != null && tx != null) { (m.NameTable, m.NameKey, m.NameColumn) = (o.Full, id.Name, tx.Name); return true; }
        return false;
    }
    ColumnInfo Physical(TableInfo t, F f, out bool meta) { meta = true; var c = f.Column == null ? null : C(t, f.Column); if (c != null) return c; meta = false; return cols.TryGetValue(t.Full, out var l) ? l.FirstOrDefault(x => Norm(x.Name) == Norm(f.Name)) ?? (f.Name.Contains("::") ? l.FirstOrDefault(x => Norm(x.Name) == Norm(f.Name[(f.Name.LastIndexOf("::") + 2)..])) : null) : null; }

    FieldMap ResolveDoc(F f)
    {
        var m = new FieldMap { Name = f.Name, FieldId = f.Id, TypeId = f.Type, TypeName = TypeNames.GetValueOrDefault(f.Type, "Type " + f.Type) };
        switch (f.Type)
        {
            case 9: return null;
            case 5 or 8: Choice(m, f); break;
            case 13: MultiObject(m, f); break;
            default:
                var c = Physical(doc, f, out var meta); if (c == null) { m.Evidence = f.Column == null ? "No matching column on " + doc.Full : $"Defined as {f.Column}, but that column is not on {doc.Full} (it may be stored outside the database, such as in Data Grid)"; m.Include = false; break; }
                m.Column = c.Name; m.SqlType = c.Type; m.Kind = MapKind.Column; m.Status = meta ? MapStatus.Verified : MapStatus.Inferred; m.Evidence = $"{doc.Full}.{c.Name}" + (meta ? "" : " (matched by name)"); m.Include = f.Type != 4;
                if (f.Type is 10 or 11) { if (Names(m, f.AssocType)) { m.Kind = MapKind.Lookup; m.Evidence += $" -> {m.NameTable}.{m.NameColumn}"; } else m.Evidence += " (no name table found; showing IDs)"; }
                break;
        }
        if (m.Kind == MapKind.Unresolved) m.Include = false; return m;
    }
    void Choice(FieldMap m, F f)
    {
        var code = T("Code"); var ci = C(code, "ArtifactID"); var cn = C(code, "Name"); if (f.CodeType == null || ci == null || cn == null) { m.Evidence = "Choice list (Code table or CodeTypeID) not available"; return; }
        var t = T("ZCodeArtifact_" + f.CodeType); if (t == null) { t = T("CodeArtifact"); var ty = C(t, "CodeTypeID"); if (ty == null) { m.Evidence = $"Neither ZCodeArtifact_{f.CodeType} nor CodeArtifact exists"; return; } m.LinkFilter = Q.Id(ty.Name) + " = " + f.CodeType; }
        var a = C(t, "CodeArtifactID"); var d = C(t, "AssociatedArtifactID"); if (a == null || d == null) { m.Evidence = t.Full + " does not have the expected key columns"; return; }
        m.Kind = MapKind.Link; m.Status = MapStatus.Verified; (m.LinkTable, m.LinkDocColumn, m.LinkTargetColumn) = (t.Full, d.Name, a.Name); (m.NameTable, m.NameKey, m.NameColumn) = (code.Full, ci.Name, cn.Name); m.Evidence = $"{t.Full} -> {code.Full}.{cn.Name}";
    }
    void MultiObject(FieldMap m, F f)
    {
        TableInfo t = null; string dc = null, tc = null; bool meta = false; var id = f.Id;
        foreach (var r in relations) { bool one = L(r[1]) == id, two = L(r[2]) == id; if (!one && !two) continue; t = T(Convert.ToString(r[0])); string c1 = C(t, Convert.ToString(r[3]))?.Name, c2 = C(t, Convert.ToString(r[4]))?.Name; if (t == null || c1 == null || c2 == null) { t = null; continue; } (dc, tc) = one ? (c1, c2) : (c2, c1); meta = true; break; }
        if (t == null)
        {
            t = tables.Values.FirstOrDefault(x => Regex.Match(x.Name, @"^f(\d+)f(\d+)$", RegexOptions.IgnoreCase) is { Success: true } k && (k.Groups[1].Value == id.ToString() || k.Groups[2].Value == id.ToString()));
            var k2 = t == null ? null : cols[t.Full].Where(c => Regex.IsMatch(c.Name, @"^f\d+ArtifactID$", RegexOptions.IgnoreCase)).ToList(); if (k2 is not { Count: 2 }) { m.Evidence = "No relation table found for field " + id; return; }
            (dc, tc) = (k2[0].Name, k2[1].Name);
        }
        // The definition says which tables are related; the data says which side holds documents.
        double a = DocShare(t, dc), b = DocShare(t, tc); bool probed = a >= 0; if (probed && b > a) { (dc, tc) = (tc, dc); (a, b) = (b, a); }
        if (probed && a < 0.5) { m.Evidence = $"{t.Full} was found, but neither key column holds document IDs"; return; }
        m.Kind = MapKind.Link; (m.LinkTable, m.LinkDocColumn, m.LinkTargetColumn) = (t.Full, dc, tc); bool sure = probed && a > b; m.Status = sure ? MapStatus.Verified : MapStatus.Inferred;
        m.Evidence = $"{t.Full} ({dc} -> {tc})" + (sure ? ", direction confirmed by sampling" : probed ? ", both sides are documents; direction taken from metadata" : meta ? ", table is empty; direction taken from metadata" : ", table is empty; direction not confirmed");
        if (Names(m, f.AssocType)) m.Evidence += $" -> {m.NameTable}.{m.NameColumn}"; else m.Evidence += " (no name table found; showing IDs)";
    }
    readonly Dictionary<string, double> shares = [];
    double DocShare(TableInfo t, string col)
    {
        var key = t.Full + "|" + col; if (shares.TryGetValue(key, out var s)) return s; var ids = new HashSet<long>(); int n = 0;
        foreach (var r in src.Query($"SELECT {Q.Id(col)} FROM {t.Sql}", ct)) { if (r[0] != null) ids.Add((long)L(r[0])); if (++n >= 5000 || ids.Count >= 200) break; }
        if (ids.Count == 0) return shares[key] = -1; long hit = src.Query($"SELECT COUNT(*) FROM {doc.Sql} WHERE {Q.Id(map.DocumentKey)} IN ({string.Join(",", ids)})", ct).Select(r => (long)L(r[0])).First(); return shares[key] = (double)hit / ids.Count;
    }
    /// Columns on Document that no field definition claims are still offered, so nothing is silently dropped.
    void Orphans()
    {
        var used = map.Fields.Where(f => f.Column != null).Select(f => f.Column).ToHashSet(StringComparer.OrdinalIgnoreCase); int n = 0;
        foreach (var c in cols[doc.Full]) if (!used.Contains(c.Name) && !Regex.IsMatch(c.Type, "binary|image|xml|timestamp$|hierarchyid|geo")) { var nm = c.Name; while (map.Get(nm) != null) nm += " (column)"; map.Fields.Add(new() { Name = nm, Kind = MapKind.Column, Column = c.Name, SqlType = c.Type, TypeName = "Database column", Status = fields.Count > 0 ? MapStatus.Verified : MapStatus.Inferred, Evidence = $"{doc.Full}.{c.Name} (no field definition)", Include = false }); n++; }
        if (n > 0) Log($"{n} Document columns have no field definition. They are available but not imported by default.");
    }
    void Name(string canon, bool identifier)
    {
        FieldMap m = null; string how = ""; foreach (var n in Priority.Names[canon]) if ((m = map.Fields.FirstOrDefault(f => f.Name.Equals(n, StringComparison.OrdinalIgnoreCase) && f.Kind != MapKind.Unresolved) ?? map.Fields.FirstOrDefault(f => Norm(f.Name) == Norm(n))) != null) break;
        if (m == null && identifier) { var ids = fields.Where(f => f.ObjType == 10 && f.Identifier).ToList(); if (ids.Count == 1 && (m = map.Fields.FirstOrDefault(f => f.FieldId == ids[0].Id)) != null) how = $" (workspace identifier field, named \"{m.Name}\")"; }
        if (m == null) return; if (!m.Name.Equals(canon, StringComparison.OrdinalIgnoreCase) && how == "") how = $" (named \"{m.Name}\" in this workspace)"; m.Evidence += how; m.Name = canon; m.Priority = true; m.Include = m.Kind != MapKind.Unresolved;
    }

    void ResolveProduction()
    {
        void Add(string n, string col, MapStatus st, string ev) => map.Fields.Add(new() { Name = n, Priority = n != Priority.EndBates, Kind = MapKind.Production, Column = col, Status = st, Evidence = ev, TypeName = n == Priority.ProdSet ? "Production record (object)" : "Production record (text)" });
        foreach (var n in new[] { Priority.Bates, Priority.ProdSet, Priority.EndBates }) if (map.Get(n) is { Kind: MapKind.Unresolved } u) map.Fields.Remove(u);
        string Short(string n) => n.Contains("::") ? n[(n.LastIndexOf("::") + 2)..].Trim() : n.Trim();
        F Pick(IEnumerable<F> g, string n) => g.FirstOrDefault(f => f.Name.Equals("Production::" + n, StringComparison.OrdinalIgnoreCase)) ?? g.FirstOrDefault(f => Norm(Short(f.Name)) == Norm(n));
        var tried = new List<string>();
        foreach (var g in fields.Where(f => f.ObjType != 10).GroupBy(f => f.ObjType).OrderBy(g => Norm(objNames.GetValueOrDefault(g.Key)) == "productioninformation" ? 0 : 1))
        {
            var b = Pick(g, "Begin Bates"); if (b == null) continue; var t = ObjTable(g.Key); var label = objNames.GetValueOrDefault(g.Key, "object type " + g.Key); if (t == null) { tried.Add(label + ": its table was not found"); continue; }
            var bc = Physical(t, b, out var m1); var links = g.Where(f => f.Type == 10 && f.AssocType == 10).ToList(); var df = links.FirstOrDefault(f => Norm(Short(f.Name)) == "document") ?? links.FirstOrDefault(); var dc = df == null ? null : Physical(t, df, out _);
            var sf = Pick(g, "Production Set") ?? g.FirstOrDefault(f => f.Type == 10 && Norm(Short(f.Name)) == "production"); var sc = sf == null ? null : Physical(t, sf, out _); var ef = Pick(g, "End Bates"); var ec = ef == null ? null : Physical(t, ef, out _);
            if (bc == null || dc == null) { tried.Add($"{label} ({t.Full}): " + (bc == null ? "Begin Bates column" : "link to Document") + " not found"); continue; }
            var share = DocShare(t, dc.Name); if (share >= 0 && share < 0.5) { tried.Add($"{t.Full}.{dc.Name} does not hold document IDs"); continue; }
            var p = new ProductionMap { Table = t.Full, KeyColumn = C(t, "ArtifactID").Name, DocColumn = dc.Name, BeginColumn = bc.Name, EndColumn = ec?.Name, SetColumn = sc?.Name, Status = m1 && share > 0 ? MapStatus.Verified : MapStatus.Inferred };
            if (sf != null && sc != null) { if (sf.Type == 10) { var x = new FieldMap(); if (Names(x, sf.AssocType)) (p.SetNameTable, p.SetNameKey, p.SetNameColumn) = (x.NameTable, x.NameKey, x.NameColumn); } }
            p.Evidence = $"One record per document per production in {t.Full}; documents through {dc.Name}" + (share > 0 ? " (confirmed by sampling)" : " (table is empty)"); map.Production = p; Log(p.Evidence);
            foreach (var (n, c) in new[] { (Priority.Bates, bc), (Priority.ProdSet, sc), (Priority.EndBates, ec) }) if (c != null) { var clash = map.Get(n); if (clash != null) { clash.Name += " (Document field)"; clash.Priority = false; } Add(n, c.Name, p.Status, $"{t.Full}.{c.Name}" + (n == Priority.ProdSet && p.SetNameTable != null ? $" -> {p.SetNameTable}.{p.SetNameColumn}" : "")); }
            return;
        }
        if (tried.Count > 0) Log("Production records not resolved: " + string.Join("; ", tried));
        foreach (var n in new[] { Priority.Bates, Priority.ProdSet }) { var ex = map.Get(n); if (ex != null) { ex.Priority = true; continue; } map.Fields.Add(new() { Name = n, Priority = true, Include = false, Evidence = tried.Count > 0 ? string.Join("; ", tried) : "No object type with a Begin Bates field and a Document link was found" }); }
    }

    /// <summary>Structure-only report for troubleshooting mappings: names and counts of tables, columns and fields. Never includes document values.</summary>
    public static string Diagnostics(ISourceDb s, WorkspaceMap m, CancellationToken ct = default)
    {
        var sb = new System.Text.StringBuilder("eDiscovery Archive Explorer - structure report (names only; no document data)\r\n\r\n[Resolution log]\r\n"); foreach (var l in m.Log) sb.AppendLine(l);
        sb.AppendLine("\r\n[Fields: name | type | status | evidence]"); foreach (var f in m.Fields) sb.AppendLine($"{f.Name} | {f.TypeName} | {f.Status} | {f.Evidence}");
        var c = s.Columns(ct).ToLookup(x => x.Schema + "." + x.Table); sb.AppendLine("\r\n[Tables: rows: columns]"); foreach (var t in s.Tables(ct)) sb.AppendLine($"{t.Full}{(t.IsView ? " (view)" : "")}: {t.Rows}: {string.Join(", ", c[t.Full].Select(x => x.Name + " " + x.Type))}"); return sb.ToString();
    }
}
