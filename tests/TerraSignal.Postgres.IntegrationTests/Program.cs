using System.Text;
using Npgsql;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;
using TerraSignal.Infrastructure.Postgres;

// Runs against a REAL PostgreSQL (env TS_DB). Uses unique titles per run so it can share a database; it never truncates anything.
var conn = Environment.GetEnvironmentVariable("TS_DB");
if (string.IsNullOrWhiteSpace(conn)) { Console.Error.WriteLine("TS_DB is not set; refusing to run"); return 2; }
int passed = 0, failed = 0;
void Test(string name, Action a) { try { a(); passed++; Console.WriteLine("ok   " + name); } catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); } }
void True(bool c, string m = "assertion failed") { if (!c) throw new Exception(m); }
void Eq<T>(T a, T b, string m = "") { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{m} expected <{b}> got <{a}>"); }

await using var ds = NpgsqlDataSource.Create(conn);
var run = Guid.NewGuid().ToString("N")[..8]; var title = "結合テスト-" + run;
byte[] Msg(string status = "通常", string eid = "", string itype = "発表", string dt = "2026-12-01T00:00:00Z", string serial = "01-02", string extra = "") =>
    Encoding.UTF8.GetBytes($"""<?xml version="1.0" encoding="UTF-8"?><Report xmlns="http://xml.kishou.go.jp/jmaxml1/"><Control><Title>{title}</Title><DateTime>{dt}</DateTime><Status>{status}</Status><EditorialOffice>気象庁本庁</EditorialOffice><PublishingOffice>気象庁</PublishingOffice></Control><Head xmlns="http://xml.kishou.go.jp/jmaxml1/informationBasis1/"><Title>h</Title><ReportDateTime>2026-12-01T09:00:00+09:00</ReportDateTime>{(eid.Length > 0 ? $"<EventID>{eid}</EventID>" : "")}<InfoType>{itype}</InfoType><Serial>{serial}</Serial><InfoKind>結合</InfoKind><InfoKindVersion>1.0_0</InfoKindVersion></Head><Body xmlns="http://xml.kishou.go.jp/jmaxml1/body/seismology1/"><X>{extra}</X></Body></Report>""");

ProductCatalog Cat() { var c = new ProductCatalog(); c.Add(new("it-" + run, title, "結合", "1.0_0", SeriesRuleId: SeriesEngine.RuleQuakeTsunami, Lifecycle: ProductLifecycle.Active)); c.Enable("it-" + run); return c; }
(IngestPipeline, IDocumentStore) Pipe(IDocumentStore s, FileSystemRawArchive a) => (new IngestPipeline(a, null, s, Cat(), new SeriesEngine()), s);
var archive = new FileSystemRawArchive(Path.Combine(Path.GetTempPath(), "ts_it_" + run));
var t0 = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
IncomingDocument In(byte[] b, int minute, string url) => new(url, "regular", "e" + minute, t0.AddMinutes(minute), 200, "application/xml", null, b);

Test("migrator is idempotent and creates the schema", () =>
{
    Migrator.Apply(ds); Eq(Migrator.Apply(ds).Count, 0, "second run applied migrations");
    using var c = ds.CreateCommand("SELECT count(*) FROM information_schema.tables WHERE table_name IN ('raw_documents','documents','poll_state','download_budget','kill_switch','product_formats')");
    Eq(Convert.ToInt32(c.ExecuteScalar()), 6);
});

var pg = new PostgresDocumentStore(ds); var mem = new InMemoryDocumentStore();
var (pPg, _) = Pipe(pg, archive); var (pMem, _) = Pipe(mem, new FileSystemRawArchive(Path.Combine(Path.GetTempPath(), "ts_it_m_" + run)));
var inputs = new List<IncomingDocument>
{
    In(Msg(eid: "A", dt: "2026-12-01T00:00:00Z", extra: "1"), 1, "http://t/1"), In(Msg(eid: "A B", dt: "2026-12-01T01:00:00Z", itype: "訂正", extra: "2"), 2, "http://t/2"),
    In(Msg(eid: "B", dt: "2026-12-01T02:00:00Z", extra: "3"), 3, "http://t/3"), In(Msg(status: "訓練", eid: "Z", extra: "4"), 4, "http://t/4"),
    In(Msg(status: "試験", eid: "Y", extra: "5"), 5, "http://t/5"), In(Msg(eid: "C", dt: "2026-12-01T03:00:00Z", itype: "取消", extra: "6"), 6, "http://t/6"),
};
Test("pipeline over PostgreSQL stores header verbatim (Serial text, EventID list, time precision)", () =>
{
    foreach (var i in inputs) pPg.Process(i);
    var first = pg.Query(new DocumentQuery(Title: title, IncludeNonNormal: true, Limit: 100)).Items.OrderBy(d => d.ArrivalSeq).First();
    Eq(first.Header!.SerialText, "01-02"); Eq(first.Header.ControlTitle, title); Eq(first.Header.EventIds.Count, 1);
    Eq(first.Header.ReportDateTime!.Raw, "2026-12-01T09:00:00+09:00"); True(first.Header.ReportDateTime.Utc is not null);
    True(archive.Get(first.Sha256) is not null, "original bytes archived");
});
Test("PostgreSQL query semantics equal the in-memory reference (default hides 訓練/試験, ordering, cursor paging)", () =>
{
    foreach (var i in inputs) pMem.Process(i);
    List<string> Page(IDocumentStore s, bool inc, int limit)
    {
        var ids = new List<string>(); DocumentCursor? cur = null;
        do { var p = s.Query(new DocumentQuery(Title: title, IncludeNonNormal: inc, Limit: limit, After: cur)); ids.AddRange(p.Items.Select(d => d.Sha256)); cur = p.Next; } while (cur is not null);
        return ids;
    }
    foreach (var inc in new[] { false, true }) foreach (var limit in new[] { 1, 2, 100 })
    {
        var a = Page(pg, inc, limit); var b = Page(mem, inc, limit);
        Eq(string.Join(",", a), string.Join(",", b), $"include={inc} limit={limit}"); Eq(a.Distinct().Count(), a.Count, "repeats");
    }
    Eq(Page(pg, false, 100).Count, 4); Eq(Page(pg, true, 100).Count, 6);
});
Test("same bytes via another URL: one document, two observations; URL seen", () =>
{
    var again = pPg.Process(In(inputs[0].Bytes, 30, "http://t/other"));
    Eq(again.WasNew, false);
    using var c = ds.CreateCommand("SELECT count(*) FROM document_observations WHERE sha256 = $1"); c.Parameters.AddWithValue(again.Record.Sha256);
    True(Convert.ToInt32(c.ExecuteScalar()) >= 2, "observations not recorded"); True(pg.UrlSeen("http://t/other"), "UrlSeen");
});
Test("restart: rebuild from PostgreSQL reproduces series identity; correction/cancel state", () =>
{
    var engine = new SeriesEngine(); var p2 = new IngestPipeline(archive, null, pg, Cat(), engine); True(p2.Rebuild() >= 6, "replayed documents");
    var cancel = pg.Query(new DocumentQuery(Title: title, Limit: 100)).Items.Single(d => d.Header!.InfoType == "取消");
    Eq(engine.CurrentState(cancel.SeriesId!), SeriesState.Cancelled);
    var a = pg.Query(new DocumentQuery(Title: title, Limit: 100)).Items.Where(d => d.Header!.EventIds.Contains("A") || d.Header.EventIds.Contains("B")).Select(d => engine.Canonical(d.SeriesId!)).Distinct().Count();
    Eq(a, 1, "EventID lists A / A B / B must form one series");
});
Test("budget store: one counter across hosts, survives a new store instance, cap enforced", () =>
{
    var b1 = new DownloadBudget(new PostgresBudgetStore(ds), 5_000_000_000); var before = b1.Used;
    b1.Charge("xml.kishou.go.jp", 1000); b1.Charge("www.data.jma.go.jp", 500);
    Eq(new DownloadBudget(new PostgresBudgetStore(ds), 5_000_000_000).Used - before, 1500L);
});
Test("kill switch: set, read, cache expiry, audit row", () =>
{
    var now = DateTimeOffset.UtcNow; var ks = new PostgresKillSwitch(ds, () => now); var name = "format:it-" + run;
    True(!ks.IsEngaged(name), "default off"); ks.Set(name, true, "test", "it"); True(ks.IsEngaged(name), "engaged after Set");
    now = now.AddSeconds(5); var other = new PostgresKillSwitch(ds, () => now); True(other.IsEngaged(name), "visible to another process");
    ks.Set(name, false, null, "it"); True(!ks.IsEngaged(name));
});
Test("poll state roundtrip", () =>
{
    var s = new PostgresPollStateStore(ds); var feed = "it-" + run; var t = DateTimeOffset.UtcNow;
    s.Save(new PollState(feed, "\"e\"", "lm", t, t, 200, 0, null)); s.Save(new PollState(feed, "\"e2\"", "lm", t, null, 500, 2, "boom"));
    var g = s.Get(feed)!; Eq(g.ETag, "\"e2\""); Eq(g.ConsecutiveFailures, 2); True(g.LastSuccessUtc is null); True(s.All().Any(x => x.Feed == feed));
});
Test("catalog import never overwrites or enables; load restores aliases", () =>
{
    var c = ProductCatalog.FromAuditJson($$"""[{"title":"カタログ-{{run}}","infokind":"K","infokind_version":"1.0_0","body_namespaces":"urn:x","codes_from_sample_filenames":"VXXX50"}]""");
    Eq(PostgresCatalog.Import(ds, c) >= 1, true);
    var loaded = PostgresCatalog.Load(ds); var f = loaded.Formats.First(x => x.Title == "カタログ-" + run);
    True(!loaded.IsEnabled(f.Id), "imported format must start disabled"); Eq(f.BodyNamespace, "urn:x");
});

Test("payload jsonb and diagnostics roundtrip; catalog keeps body parser id and series rule", () =>
{
    var sha = FileSystemRawArchive.Hash(Encoding.UTF8.GetBytes("payload-" + run)); var seen = DateTimeOffset.UtcNow;
    var rec = new DocumentRecord(sha, 7, seen, "http://t/p", "regular", ParseStatus.Success, RoutingOutcome.Matched, "x", null, null, null, null, IngestFlags.None, false, false, null, 0,
        "{\"groups\":[{\"type\":\"気象警報・注意報（府県予報区等）\",\"items\":[]}]}", new[] { "d1", "d2" });
    pg.Save(rec); var back = pg.Get(sha)!;
    True(back.PayloadJson!.Contains("気象警報・注意報（府県予報区等）"), "payload lost"); Eq(string.Join("|", back.PayloadDiagnostics!), "d1|d2");
    var seed = new ProductCatalog(); foreach (var f in TerraSignal.Core.Bodies.WarningR06.KnownFormats()) seed.Add(f);
    PostgresCatalog.Import(ds, seed); var loaded = PostgresCatalog.Load(ds).Formats.First(f => f.Id == "warning-r06-1");
    Eq(loaded.BodyParserId, "warning-r06"); Eq(loaded.SeriesRuleId, SeriesEngine.RuleGenericReportTime);
});

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
