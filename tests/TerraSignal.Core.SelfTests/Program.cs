using System.Text;
using System.Xml;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Safety;
using TerraSignal.Core.Series;
using TerraSignal.Core.Xml;

// Dependency-free self-tests (exit code 1 on failure). They use synthetic messages: they prove the mechanics,
// not JMA's real data semantics. Real-corpus tests come from the Phase 0 sample inventory.
int failed = 0, passed = 0;
void Test(string name, Action a) { try { a(); passed++; Console.WriteLine("ok   " + name); } catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e.Message); } }
void True(bool c, string m = "assertion failed") { if (!c) throw new Exception(m); }
void Eq<T>(T a, T b, string m = "") { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{m} expected <{b}> got <{a}>"); }
void Throws<TEx>(Action a) where TEx : Exception { try { a(); } catch (TEx) { return; } throw new Exception($"expected {typeof(TEx).Name}"); }

byte[] Msg(string title, string status = "通常", string eid = "", string serial = "1", string itype = "発表", string kind = "津波警報・注意報・予報",
           string ver = "1.0_1", string dt = "2026-12-01T00:00:00Z", string office = "気象庁本庁")
{
    var e = eid.Length > 0 ? $"<EventID>{eid}</EventID>" : "";
    return Encoding.UTF8.GetBytes($"""
<?xml version="1.0" encoding="UTF-8"?><Report xmlns="http://xml.kishou.go.jp/jmaxml1/"><Control><Title>{title}</Title><DateTime>{dt}</DateTime><Status>{status}</Status><EditorialOffice>{office}</EditorialOffice><PublishingOffice>気象庁</PublishingOffice></Control>
<Head xmlns="http://xml.kishou.go.jp/jmaxml1/informationBasis1/"><Title>h</Title><ReportDateTime>2026-12-01T09:00+09:00</ReportDateTime>{e}<InfoType>{itype}</InfoType><Serial>{serial}</Serial><InfoKind>{kind}</InfoKind><InfoKindVersion>{ver}</InfoKindVersion></Head>
<Body xmlns="http://xml.kishou.go.jp/jmaxml1/body/seismology1/"/></Report>
""");
}
JmaHeader H(byte[] m) { var r = JmaHeaderParser.Parse(SafeXml.Parse(m)); return r.Header ?? throw new Exception(r.Error); }
JmaHeader HM(string title, string status = "通常", string eid = "", string itype = "発表", string dt = "2026-12-01T00:00:00Z", string office = "気象庁本庁", string serial = "1")
    => H(Msg(title, status, eid, serial, itype, dt: dt, office: office));

// ---- budget
Test("budget: cap must stay below 10 GB", () => Throws<ArgumentOutOfRangeException>(() => new DownloadBudget(new InMemoryBudgetStore(), 10_000_000_000)));
Test("budget: one counter across hosts and feeds, stops at cap", () =>
{
    var b = new DownloadBudget(new InMemoryBudgetStore(), 1000);
    b.Charge("xml.kishou.go.jp", 400); b.Charge("www.data.jma.go.jp", 400);
    Eq(b.Used, 800L); Throws<BudgetExceededException>(() => b.Check(300)); Throws<BudgetExceededException>(() => b.Charge("x", 300));
});
Test("budget: durable across restarts, day rollover resets", () =>
{
    var f = Path.Combine(Path.GetTempPath(), "tsbudget_" + Guid.NewGuid().ToString("N") + ".json");
    var day1 = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    new DownloadBudget(new JsonFileBudgetStore(f), 5000, () => day1).Charge("h", 123);
    Eq(new DownloadBudget(new JsonFileBudgetStore(f), 5000, () => day1).Used, 123L);
    Eq(new DownloadBudget(new JsonFileBudgetStore(f), 5000, () => day1.AddDays(1)).Used, 0L); File.Delete(f);
});

// ---- xml safety
Test("xml: DTD / entity bombs refused", () =>
{
    var bomb = Encoding.UTF8.GetBytes("""<?xml version="1.0"?><!DOCTYPE a [<!ENTITY x "aaaa">]><a>&x;</a>""");
    Throws<XmlException>(() => SafeXml.Parse(bomb));
});
Test("xml: size/depth/node limits", () =>
{
    Throws<XmlLimitException>(() => SafeXml.Parse(Msg("t"), new XmlLimits(MaxBytes: 50)));
    Throws<XmlLimitException>(() => SafeXml.Parse(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("<a>", 50)) + string.Concat(Enumerable.Repeat("</a>", 50))), new XmlLimits(MaxDepth: 10)));
    Throws<XmlLimitException>(() => SafeXml.Parse(Msg("t"), new XmlLimits(MaxNodes: 5)));
});

// ---- header / atom
Test("header: fields kept verbatim; Serial is text; EventID list; time precision", () =>
{
    var h = HM("津波警報・注意報・予報a", eid: "20111111111111 20222222222222", serial: "01-02");
    Eq(h.SerialText, "01-02"); Eq(h.EventIds.Count, 2); Eq(h.Status, "通常"); Eq(h.InfoKind, "津波警報・注意報・予報");
    Eq(h.ReportDateTime!.Precision, TimePrecision.Minute); True(h.ReportDateTime.Utc is not null);
    Eq(SourceTime.From("2026-12-01")!.Precision, TimePrecision.Day); True(SourceTime.From("2026-12-01T09:00:00")!.Utc is null, "no offset: not guessed");
});
Test("header: missing Control reported", () => True(JmaHeaderParser.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes("<Report xmlns='x'><Head/></Report>"))).Error is not null));
Test("atom: entries and xml link", () =>
{
    var x = """<feed xmlns="http://www.w3.org/2005/Atom"><id>f</id><updated>2026-12-20T00:00:00Z</updated><entry><id>e1</id><title>t</title><updated>u</updated><author><name>JMA</name></author><link type="application/xml" href="http://h/a.xml"/></entry></feed>""";
    var f = AtomFeedParser.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(x)));
    Eq(f.Entries.Count, 1); Eq(f.Entries[0].XmlHref, "http://h/a.xml");
});

// ---- catalog routing
ProductCatalog Cat()
{
    var c = new ProductCatalog();
    c.Add(new("a", "降灰予報（定時）", "降灰予報", "1.1_0", DataTypeCode: "VFVO53", Lifecycle: ProductLifecycle.Active));
    c.Add(new("b", "火山灰予報（定時）", "火山灰予報", "1.1_1", DataTypeCode: "VFVO53", Lifecycle: ProductLifecycle.Planned));
    c.Add(new("t", "津波警報・注意報・予報a", "津波警報・注意報・予報", "1.0_1", SeriesRuleId: SeriesEngine.RuleQuakeTsunami, Lifecycle: ProductLifecycle.Active));
    c.Add(new("w", "気象警報・注意報（Ｒ０６）（大雨）", "気象警報・注意報", "1.5_0", Lifecycle: ProductLifecycle.Active));
    foreach (var id in new[] { "a", "t", "w" }) c.Enable(id);
    return c;
}
Test("catalog: same data type code, different Titles route separately (code is not a key)", () =>
{
    var c = Cat();
    Eq(c.Resolve(HM("降灰予報（定時）")).Outcome, RoutingOutcome.AwaitingCatalogMapping);       // known Title, but InfoKind/version differ: never routed on Title or code alone
    var a = H(Msg("降灰予報（定時）", kind: "降灰予報", ver: "1.1_0")); var b = H(Msg("火山灰予報（定時）", kind: "火山灰予報", ver: "1.1_1"));
    Eq(c.Resolve(a).Format!.Id, "a"); Eq(c.Resolve(b).Outcome, RoutingOutcome.FormatNotEnabled); Eq(c.Resolve(b).Format!.Id, "b");
});
Test("catalog: no auto-normalization; explicit alias only; version mismatch awaits mapping", () =>
{
    var c = Cat(); var fw = H(Msg("気象警報・注意報(R06)(大雨)", kind: "気象警報・注意報", ver: "1.5_0"));
    Eq(c.Resolve(fw).Outcome, RoutingOutcome.UnsupportedProduct);
    c.AddAlias("気象警報・注意報(R06)(大雨)", "気象警報・注意報（Ｒ０６）（大雨）"); Eq(c.Resolve(fw).Outcome, RoutingOutcome.Matched);
    Eq(c.Resolve(H(Msg("気象警報・注意報（Ｒ０６）（大雨）", kind: "気象警報・注意報", ver: "9.9_9"))).Outcome, RoutingOutcome.AwaitingCatalogMapping);
});
Test("catalog: ambiguity is reported, audit catalog loads disabled", () =>
{
    var c = new ProductCatalog(); c.Add(new("1", "T", "K", "1.0_0")); c.Add(new("2", "T", "K", "1.0_0")); c.Enable("1"); c.Enable("2");
    Eq(c.Resolve(H(Msg("T", kind: "K", ver: "1.0_0"))).Outcome, RoutingOutcome.Ambiguous);
    var loaded = ProductCatalog.FromAuditJson("""[{"title":"X","infokind":"Y","infokind_version":"1.0_0","body_namespaces":"urn:b","codes_from_sample_filenames":"VXXX50"}]""");
    Eq(loaded.Formats.Count, 1); True(!loaded.IsEnabled(loaded.Formats[0].Id));
});

// ---- series
Test("series: issue -> correction links to previous -> cancellation cancels the series", () =>
{
    var e = new SeriesEngine(); var f = Cat().Formats.First(x => x.Id == "w");
    var o1 = e.Ingest("d1", HM("T", dt: "2026-12-01T00:00:00Z"), null);
    var o2 = e.Ingest("d2", HM("T", itype: "訂正", dt: "2026-12-01T01:00:00Z"), null);
    Eq(o2.SeriesId, o1.SeriesId); Eq(o2.Link, LinkResolution.Resolved); Eq(o2.LinkedDocumentId, "d1"); Eq(o2.State, SeriesState.Corrected);
    var o3 = e.Ingest("d3", HM("T", itype: "取消", dt: "2026-12-01T02:00:00Z"), null); Eq(o3.State, SeriesState.Cancelled);
    Eq(e.DocumentIds(o1.SeriesId).Count, 3);
});
Test("series: arrival order does not change the outcome; out-of-order flagged", () =>
{
    var e = new SeriesEngine();
    e.Ingest("late", HM("T", itype: "取消", dt: "2026-12-01T02:00:00Z"), null);
    var o = e.Ingest("early", HM("T", dt: "2026-12-01T00:00:00Z"), null);
    Eq(e.CurrentState(o.SeriesId), SeriesState.Cancelled); True(o.Flags.HasFlag(IngestFlags.OutOfOrderArrival));
});
Test("series: correction with nothing earlier stays unresolved; equal timestamps flagged; Serial never used", () =>
{
    var e = new SeriesEngine();
    var o = e.Ingest("c", HM("T", itype: "訂正"), null); Eq(o.Link, LinkResolution.Unresolved);
    var p = e.Ingest("x", HM("U", dt: "2026-12-02T00:00:00Z", serial: "5"), null); var q = e.Ingest("y", HM("U", dt: "2026-12-02T00:00:00Z", serial: "9"), null);
    True(q.Flags.HasFlag(IngestFlags.OrderingAmbiguous));
});
Test("series: Status separates series; non-normal flagged; unknown Status flagged", () =>
{
    var e = new SeriesEngine();
    var n = e.Ingest("n", HM("T"), null); var t = e.Ingest("t", HM("T", status: "訓練"), null); var u = e.Ingest("u", HM("T", status: "不明"), null);
    True(n.SeriesId != t.SeriesId); True(t.Flags.HasFlag(IngestFlags.NonNormalStatus)); True(u.Flags.HasFlag(IngestFlags.UnknownStatus));
});
Test("series: EditorialOffice splits generic series but not quake-tsunami series", () =>
{
    var g = new SeriesEngine(); var qf = new ProductFormat("q", "T", "K", "1", SeriesRuleId: SeriesEngine.RuleQuakeTsunami);
    True(g.Ingest("a", HM("T", office: "A", eid: "1"), null).SeriesId != g.Ingest("b", HM("T", office: "B", eid: "1"), null).SeriesId);
    var q = new SeriesEngine();
    Eq(q.Ingest("a", HM("T", office: "A", eid: "1"), qf).SeriesId, q.Ingest("b", HM("T", office: "B", eid: "1"), qf).SeriesId);
});
Test("series: quake-tsunami EventID lists do not fragment, bridging merges with aliases kept", () =>
{
    var q = new SeriesEngine(); var qf = new ProductFormat("q", "T", "K", "1", SeriesRuleId: SeriesEngine.RuleQuakeTsunami);
    var a = q.Ingest("1", HM("T", eid: "A"), qf); var ab = q.Ingest("2", HM("T", eid: "A B", dt: "2026-12-01T01:00:00Z"), qf); var b = q.Ingest("3", HM("T", eid: "B", dt: "2026-12-01T02:00:00Z"), qf);
    Eq(ab.SeriesId, a.SeriesId); Eq(b.SeriesId, a.SeriesId); True(ab.Flags.HasFlag(IngestFlags.EventIdListMultiple));
    var q2 = new SeriesEngine();
    var s1 = q2.Ingest("1", HM("T", eid: "X"), qf); var s2 = q2.Ingest("2", HM("T", eid: "Y"), qf); True(s1.SeriesId != s2.SeriesId);
    var br = q2.Ingest("3", HM("T", eid: "X Y"), qf); True(br.Flags.HasFlag(IngestFlags.SeriesMerged));
    Eq(q2.Canonical(s1.SeriesId), q2.Canonical(s2.SeriesId)); Eq(q2.DocumentIds(s1.SeriesId).Count, 3); True(q2.MergedFrom(s1.SeriesId).Count == 1);
    Eq(q.Ingest("4", HM("T", eid: "A", status: "試験"), qf).SeriesId == a.SeriesId, false);   // Status is part of the scope
});
Test("series: delay stored as unresolved; unknown rule never merges; ingestion is idempotent", () =>
{
    var e = new SeriesEngine(); Eq(e.Ingest("d", HM("T", itype: "遅延"), null).State, SeriesState.DelayedUnresolved);
    var u = new ProductFormat("u", "T", "K", "1", SeriesRuleId: "mystery");
    var a = e.Ingest("m1", HM("T"), u); var b = e.Ingest("m2", HM("T"), u); True(a.SeriesId != b.SeriesId); Eq(a.Confidence, RuleConfidence.Unresolved);
    Eq(e.Ingest("m1", HM("T"), u), a);
});

// ---- eligibility
Test("eligibility: training/test/unknown/unsupported never live; provisional never notifies", () =>
{
    var c = Cat(); var w = H(Msg("気象警報・注意報（Ｒ０６）（大雨）", kind: "気象警報・注意報", ver: "1.5_0")); var r = c.Resolve(w);
    Eq(LiveEligibility.Evaluate(w, r, true, RuleConfidence.Documented).MayNotify, true);
    var live = LiveEligibility.Evaluate(w, r, true, RuleConfidence.Provisional); Eq(live.ShowLive, true); Eq(live.MayNotify, false);
    var tr = H(Msg("気象警報・注意報（Ｒ０６）（大雨）", status: "訓練", kind: "気象警報・注意報", ver: "1.5_0")); Eq(LiveEligibility.Evaluate(tr, c.Resolve(tr), true, RuleConfidence.Documented).ShowLive, false);
    Eq(LiveEligibility.Evaluate(H(Msg("x", status: "???")), c.Resolve(HM("x")), true, RuleConfidence.Documented).ShowLive, false);
    Eq(LiveEligibility.Evaluate(w, r, false, RuleConfidence.Documented).ShowLive, false);
});

// ---- archive + dedup
Test("archive: write-once, hash-addressed, corruption detected, bytes untouched", () =>
{
    var root = Path.Combine(Path.GetTempPath(), "tsarch_" + Guid.NewGuid().ToString("N")); var a = new FileSystemRawArchive(root);
    var bytes = Msg("T"); var r1 = a.Put(bytes); var r2 = a.Put(bytes);
    True(!r1.AlreadyExisted && r2.AlreadyExisted); Eq(r1.Sha256, FileSystemRawArchive.Hash(bytes)); True(a.Get(r1.Sha256)!.SequenceEqual(bytes));
    File.SetAttributes(r1.Path, FileAttributes.Normal); File.WriteAllText(r1.Path, "tampered");
    Throws<ArchiveCorruptException>(() => a.Put(bytes)); Directory.Delete(root, true);
});
Test("dedup: url seen / same bytes other url / new", () =>
{
    var d = new DedupIndex(); Eq(d.Classify("u1", "s1"), DedupClass.NewDocument); Eq(d.Classify("u1", "s1"), DedupClass.UrlAlreadySeen);
    Eq(d.Classify("u2", "s1"), DedupClass.SameBytesDifferentUrl); True(d.UrlSeen("u2"));
});

Drop2Tests.Run(Test, (c, m) => True(c, m), (t, st, e, se, it, k, v, d, o) => Msg(t, st, e, se, it, k, v, d, o));

R06Tests.Run(Test, (c, m) => True(c, m));
TimeSeriesTests.Run(Test, (c, m) => True(c, m));

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
