using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
namespace ArmExplorer.Core;

/// <summary>
/// Reads the .NET binary serialization format (MS-NRBF) as plain data. No types are loaded and nothing in the data is run,
/// which is why this is used instead of a deserializer.
/// </summary>
public sealed class Nrbf(byte[] b, int length)
{
    public sealed class Ref(int id) { public int Id => id; } public sealed class Obj { public string[] Names; public object[] Values; } public readonly struct Text(byte[] b, int at, int n) { public override string ToString() => b == null ? "" : Encoding.UTF8.GetString(b, at, n); }
    sealed class Meta { public string[] Names; public byte[] Kind, Prim; } readonly record struct Nulls(int Count);
    int p, depth; readonly Dictionary<int, object> objects = []; readonly Dictionary<int, Meta> metas = []; int root;
    static InvalidDataException Bad(string s) => new("Unexpected metadata record: " + s);
    byte U8() => p < length ? b[p++] : throw Bad("it ends early"); int I32() { if (p + 4 > length) throw Bad("it ends early"); int v = BitConverter.ToInt32(b, p); p += 4; return v; } long I64() { if (p + 8 > length) throw Bad("it ends early"); long v = BitConverter.ToInt64(b, p); p += 8; return v; }
    int Count() { int n = I32(); return n < 0 || n > length ? throw Bad("bad length") : n; } void Skip(int n) { if (p + n > length) throw Bad("it ends early"); p += n; }
    Text Str() { int n = 0; for (int s = 0; ; s += 7) { if (s > 28) throw Bad("bad text length"); byte c = U8(); n |= (c & 127) << s; if (c < 128) break; } if (n < 0 || p + n > length) throw Bad("bad text length"); var t = new Text(b, p, n); p += n; return t; }
    object Prim(byte t)
    {
        switch (t)
        {
            case 1: return U8() != 0; case 2: return U8(); case 3: { byte c = U8(); Skip(c < 0x80 ? 0 : c < 0xE0 ? 1 : c < 0xF0 ? 2 : 3); return null; } case 5: return Str().ToString(); case 6: return BitConverter.Int64BitsToDouble(I64()); case 7: Skip(2); return null; case 8: return I32(); case 9: return I64(); case 10: return (sbyte)U8(); case 11: Skip(4); return null; case 12: Skip(8); return null;
            // The top two bits say whether the time is UTC.
            case 13: { long v = I64(); long k = v & 0x3FFFFFFFFFFFFFFF; return k > DateTime.MaxValue.Ticks ? null : new DateTime(k, (v >>> 62) == 1 ? DateTimeKind.Utc : DateTimeKind.Unspecified); } case 14: Skip(2); return null; case 15: Skip(4); return null; case 16: Skip(8); return null; case 17: return null; case 18: return Str(); default: throw Bad($"primitive type {t}");
        }
    }
    void Extra(byte kind, ref byte prim) { switch (kind) { case 0 or 7: prim = U8(); break; case 3: Str(); break; case 4: Str(); I32(); break; case 1 or 2 or 5 or 6: break; default: throw Bad($"member type {kind}"); } }
    object Fill(int id, Meta m) { var o = new Obj { Names = m.Names, Values = new object[m.Names.Length] }; objects[id] = o; for (int i = 0; i < m.Names.Length; i++) o.Values[i] = Value(m.Kind[i], m.Prim[i]); return o; }
    object Value(byte kind, byte prim) { if (kind == 0) return Prim(prim); var v = Record(); return v is Nulls ? null : v; }
    object[] Items(int n, byte kind, byte prim) { var a = new object[n]; for (int i = 0; i < n;) { if (kind == 0) { a[i++] = Prim(prim); continue; } var v = Record(); if (v is Nulls z) { if (z.Count < 1) throw Bad("bad null count"); i += z.Count; } else a[i++] = v; } return a; }
    object Record()
    {
        if (++depth > 200) throw Bad("nested too deeply");
        try
        {
            byte t = U8(); while (t == 12) { I32(); Str(); t = U8(); }
            switch (t)
            {
                case 1: { int id = I32(), mid = I32(); return Fill(id, metas.TryGetValue(mid, out var m) ? m : throw Bad("missing class")); }
                case 4 or 5: { int id = I32(); Str(); int n = Count(); var m = new Meta { Names = new string[n], Kind = new byte[n], Prim = new byte[n] }; for (int i = 0; i < n; i++) m.Names[i] = Str().ToString(); for (int i = 0; i < n; i++) m.Kind[i] = U8(); for (int i = 0; i < n; i++) Extra(m.Kind[i], ref m.Prim[i]); if (t == 5) I32(); metas[id] = m; return Fill(id, m); }
                case 6: { int id = I32(); var s = Str(); objects[id] = s; return s; }
                case 7: { int id = I32(); byte at = U8(); int rank = I32(); if (rank is < 1 or > 32) throw Bad("bad array"); long n = 1; for (int i = 0; i < rank; i++) n *= Count(); if (n > length) throw Bad("bad length"); if (at >= 3) for (int i = 0; i < rank; i++) I32(); byte k = U8(), pr = 0; Extra(k, ref pr); var a = Items((int)n, k, pr); objects[id] = a; return a; }
                case 8: return Prim(U8()); case 9: return new Ref(I32()); case 10: return null; case 13: return new Nulls(U8()); case 14: return new Nulls(I32());
                case 15: { int id = I32(), n = Count(); byte pr = U8(); if (pr is 2 or 10) { Skip(n); objects[id] = null; return null; } var a = Items(n, 0, pr); objects[id] = a; return a; }
                case 16 or 17: { int id = I32(), n = Count(); var a = Items(n, 2, 0); objects[id] = a; return a; }
                case 11: return End; default: throw Bad($"record type {t}");
            }
        }
        finally { depth--; }
    }
    static readonly object End = new();
    public object Get(object v) { for (int i = 0; v is Ref r && i < 50; i++) v = objects.TryGetValue(r.Id, out var o) ? o : null; return v is Ref ? null : v; }
    /// Reads a dictionary of number to value, calling back with each entry. Values may be references; pass them to Get.
    public void Entries(Action<long, object> entry)
    {
        if (U8() != 0) throw Bad("no header"); root = I32(); I32(); I32(); I32(); while (p < length && Record() != End) { } if (!objects.TryGetValue(root, out var r) || r is not Obj d) throw Bad("not a dictionary"); int k = Array.IndexOf(d.Names, "KeyValuePairs"); if (k < 0) { if (Array.IndexOf(d.Names, "HashSize") >= 0) return; throw Bad("not a dictionary"); }
        if (Get(d.Values[k]) is not object[] a) return; foreach (var x in a) if (Get(x) is Obj { Values: [long key, var v] }) entry(key, v);
    }
}

public sealed class MailRow { /* A-fields hold every recorded form of the people (name, address, SMTP address) in lower case, for searching. */ public string AFrom, ATo, ACc, ABcc; public string From, To, Cc, Bcc, Subject; public DateTime? Sent; public bool Any => AFrom != null || ATo != null || ACc != null || ABcc != null || From != null || To != null || Cc != null || Bcc != null || Subject != null || Sent != null; }

/// <summary>Email fields recorded during processing. They come from the database only; no native file is opened.</summary>
public static class Mail
{
    public const long BCC = 22, CC = 24, From = 25, Subject = 26, To = 27, SentOn = 20, BccSmtp = 31, CcSmtp = 32, FromSmtp = 33, ToSmtp = 34;
    static readonly (long Id, string Name)[] Wanted = [(SentOn, "EmailSentOn"), (BCC, "EmailBCC"), (CC, "EmailCC"), (From, "EmailFrom"), (Subject, "EmailSubject"), (To, "EmailTo"), (BccSmtp, "EmailBCCSmtp"), (CcSmtp, "EmailCCSmtp"), (FromSmtp, "EmailSenderSmtp"), (ToSmtp, "EmailToSmtp"), (0, "EmailSenderName"), (0, "EmailToName"), (0, "EmailCCName"), (0, "EmailBCCName")];
    static string T(ISourceDb s, string n) => s.Tables().Where(t => t.Name.Equals(n, StringComparison.OrdinalIgnoreCase)).Select(t => t.Sql).FirstOrDefault();
    public static MailRow Decode(byte[] packed, Dictionary<string, long> ids)
    {
        var data = MetadataProbe.Unpack(packed).Data; var n = new Nrbf(data, data.Length); var v = new Dictionary<long, object>(); n.Entries((k, x) => v[k] = x);
        object G(string name) => ids.TryGetValue(name, out var id) && v.TryGetValue(id, out var x) ? n.Get(x) : null; static string C(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Replace("\0", "");
        string S(string name) => G(name) switch { null => null, Nrbf.Text t => C(t.ToString()), object[] a => C(string.Join("; ", a.Select(n.Get).OfType<Nrbf.Text>().Select(t => C(t.ToString())).Where(t => t != null))), var o => throw new InvalidDataException($"Unexpected metadata record: {name} holds {o.GetType().Name}") };
        var sent = G("EmailSentOn"); if (sent is not (null or DateTime)) throw new InvalidDataException("Unexpected metadata record: EmailSentOn is not a date");
        string A(params string[] f) => C(string.Join("\n", f.Select(S).Where(x => x != null).Distinct()).ToLowerInvariant());
        return new() { AFrom = A("EmailFrom", "EmailSenderSmtp", "EmailSenderName"), ATo = A("EmailTo", "EmailToSmtp", "EmailToName"), ACc = A("EmailCC", "EmailCCSmtp", "EmailCCName"), ABcc = A("EmailBCC", "EmailBCCSmtp", "EmailBCCName"), From = S("EmailFrom") ?? S("EmailSenderSmtp"), To = S("EmailTo") ?? S("EmailToSmtp"), Cc = S("EmailCC") ?? S("EmailCCSmtp"), Bcc = S("EmailBCC") ?? S("EmailBCCSmtp"), Subject = S("EmailSubject"), Sent = sent as DateTime? };
    }
    /// The database's own list of field numbers is used, so another database with different numbers is still read correctly.
    public static Dictionary<string, long> Ids(ISourceDb s, CancellationToken ct) { var d = new Dictionary<string, long>(); foreach (var r in s.Query($"SELECT \"TypeId\", \"Name\" FROM {T(s, "MigratedMetadataTypes")} WHERE \"Name\" IN ({string.Join(", ", Wanted.Select(w => Q.Str(w.Name)))})", ct)) { var k = (string)r[1]; long id = Convert.ToInt64(r[0]); if (!d.TryGetValue(k, out var o) || id < o) d[k] = id; } return d; }
    public static bool Supports(ISourceDb s) => MetadataProbe.Supports(s);

    public static void Build(ISourceDb s, string target, string temp, int memoryMb, IProgress<ImportProgress> p, CancellationToken ct)
    {
        var ids = Ids(s, ct); if (!ids.ContainsKey("EmailFrom") || !ids.ContainsKey("EmailSubject")) throw new InvalidDataException("This database has no list of email fields, so they cannot be read."); var tab = s.Tables(ct).First(t => t.Name.Equals("Metadata", StringComparison.OrdinalIgnoreCase)); long total = Math.Max(1, tab.Rows), n = 0, bad = 0, mails = 0, utc = 0; var tmp = target + ".new"; File.Delete(tmp); File.Delete(tmp + ".wal"); bool ok = false; var clock = Stopwatch.StartNew();
        try
        {
            using (var d = new DuckDb(tmp, false, memoryMb, temp)) using (var c = d.Connect())
            {
                c.Exec("CREATE TABLE mail(storage_id BIGINT, email_from VARCHAR, email_to VARCHAR, cc VARCHAR, bcc VARCHAR, subject VARCHAR, sent TIMESTAMP, utc BOOLEAN, a_from VARCHAR, a_to VARCHAR, a_cc VARCHAR, a_bcc VARCHAR)"); c.Exec("CREATE TABLE unread(storage_id BIGINT, reason VARCHAR)");
                using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct); using var q = new BlockingCollection<List<(long Id, byte[] Data)>>(4);
                var read = Task.Run(() => { try { var l = new List<(long, byte[])>(); long size = 0; foreach (var r in s.Query($"SELECT \"StorageId\", \"LongBinaryValue\" FROM {tab.Sql} WHERE \"LongBinaryValue\" IS NOT NULL", stop.Token)) { var x = MetadataProbe.Bytes(r[1]); l.Add((Convert.ToInt64(r[0]), x)); size += x.Length; if (l.Count == 4000 || size > 32 << 20) { q.Add(l, stop.Token); l = []; size = 0; } } if (l.Count > 0) q.Add(l, stop.Token); } finally { q.CompleteAdding(); } });
                try
                {
                    using var a = c.Appender("mail"); using var u = c.Appender("unread"); foreach (var l in q.GetConsumingEnumerable(ct))
                    {
                        var res = new (MailRow Row, string Error)[l.Count]; Parallel.For(0, l.Count, new ParallelOptions { CancellationToken = ct }, i => { try { res[i] = (Decode(l[i].Data, ids), null); } catch (InvalidDataException e) { res[i] = (null, e.Message); } });
                        for (int i = 0; i < l.Count; i++) { n++; var (m, e) = res[i]; if (e != null) { bad++; u.Add(l[i].Id); u.Add(e); u.EndRow(); continue; } if (!m.Any) continue; mails++; a.Add(l[i].Id); a.Add(m.From); a.Add(m.To); a.Add(m.Cc); a.Add(m.Bcc); a.Add(m.Subject); a.Add(m.Sent is { } t ? DateTime.SpecifyKind(t, DateTimeKind.Unspecified) : null); a.Add(m.Sent == null ? null : m.Sent.Value.Kind == DateTimeKind.Utc); a.Add(m.AFrom); a.Add(m.ATo); a.Add(m.ACc); a.Add(m.ABcc); a.EndRow(); if (m.Sent?.Kind == DateTimeKind.Utc) utc++; }
                        if (n >= 2000 && bad > n / 2) throw new InvalidDataException($"Most records could not be read ({bad:N0} of the first {n:N0}), so the email fields were not saved. First reason: {res.Select(r => r.Error).FirstOrDefault(e => e != null)}"); var left = TimeSpan.FromSeconds(clock.Elapsed.TotalSeconds * Math.Max(0, total - n) / n); p?.Report(new("Reading email fields", Math.Min(.98, (double)n / total), $"{n:N0} of {total:N0}, about {Math.Ceiling(left.TotalMinutes):N0} min left"));
                    }
                    a.Close(); u.Close();
                }
                finally { stop.Cancel(); try { read.Wait(); } catch when (ct.IsCancellationRequested || q.IsAddingCompleted) { } }
                if (read.IsFaulted && read.Exception.GetBaseException() is not OperationCanceledException) throw new IOException("The email fields could not be read completely: " + read.Exception.GetBaseException().Message, read.Exception);
                ct.ThrowIfCancellationRequested(); if (n > 0 && bad == n) throw new InvalidDataException("None of the records could be read, so the email fields were not saved."); if (c.Count("SELECT count(*) - count(DISTINCT storage_id) FROM mail") != 0) throw new InvalidDataException("A stored file has more than one metadata record. The email fields were not saved.");
                c.Exec($"CREATE TABLE info AS SELECT {n}::BIGINT AS records, {mails}::BIGINT AS mails, {bad}::BIGINT AS unread, {utc}::BIGINT AS utc, (SELECT count(sent) FROM mail) AS sent"); c.Exec("CHECKPOINT"); ok = true;
            }
            File.Move(tmp, target, true); p?.Report(new("Done", 1, ""));
        }
        finally { if (!ok) try { File.Delete(tmp); File.Delete(tmp + ".wal"); } catch { } }
    }
}
