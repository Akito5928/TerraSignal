using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TerraSignal.Api;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Config;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;
using TerraSignal.Core.Xml;
using TerraSignal.Ingest;

static class Drop2Tests
{
    sealed class Kill : IKillSwitch { public HashSet<string> On = []; public bool IsEngaged(string n) => On.Contains(n); }

    static string TmpDir() => Path.Combine(Path.GetTempPath(), "ts_" + Guid.NewGuid().ToString("N"));

    static (IngestPipeline p, InMemoryDocumentStore s, FileSystemRawArchive a, ProductCatalog c) NewPipeline(Func<ProductCatalog>? cat = null, XmlLimits? lim = null)
    {
        var c = cat?.Invoke() ?? new ProductCatalog();
        if (cat is null)
        {
            c.Add(new("w", "気象警報・注意報（Ｒ０６）（大雨）", "気象警報・注意報", "1.5_0", SeriesRuleId: SeriesEngine.RuleGeneric, Lifecycle: ProductLifecycle.Active)); c.Enable("w");
        }
        var s = new InMemoryDocumentStore(); var a = new FileSystemRawArchive(TmpDir());
        return (new IngestPipeline(a, null, s, c, new SeriesEngine(), lim), s, a, c);
    }
    static IncomingDocument Doc(byte[] b, string url = "http://x/1.xml", string feed = "regular", string? enc = null) =>
        new(url, feed, "e", DateTimeOffset.UtcNow, 200, "application/xml", enc, b);

    sealed class Jma : IAsyncDisposable
    {
        public WebApplication App = null!; public string Base = "";
        public Dictionary<string, byte[]> Files = new(); public Dictionary<string, int> Hits = new(); public HashSet<string> Gone = [];
        public static async Task<Jma> Start()
        {
            var j = new Jma(); var b = WebApplication.CreateBuilder(); b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders();
            j.App = b.Build();
            j.App.Run(async ctx =>
            {
                var path = ctx.Request.Path.Value!; lock (j.Hits) j.Hits[path] = j.Hits.GetValueOrDefault(path) + 1;
                if (j.Gone.Contains(path) || !j.Files.TryGetValue(path, out var body)) { ctx.Response.StatusCode = 404; return; }
                var etag = "\"" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(body))[..16] + "\"";
                if (ctx.Request.Headers.IfNoneMatch == etag) { ctx.Response.StatusCode = 304; return; }
                ctx.Response.Headers.ETag = etag; ctx.Response.ContentType = "application/xml"; await ctx.Response.Body.WriteAsync(body);
            });
            await j.App.StartAsync();
            j.Base = j.App.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/feed/";
            return j;
        }
        public string Origin => Base[..^"feed/".Length];
        public void SetFeed(string name, params string[] msgs)
        {
            var entries = string.Concat(msgs.Select(m => $"<entry><id>urn:{m}</id><title>t</title><updated>2026-12-20T00:00:00Z</updated><link type=\"application/xml\" href=\"{Origin}msg/{m}.xml\"/></entry>"));
            Files[$"/feed/{name}.xml"] = Encoding.UTF8.GetBytes($"<feed xmlns=\"http://www.w3.org/2005/Atom\"><id>f</id><updated>2026-12-20T00:00:00Z</updated>{entries}</feed>");
        }
        public int HitsOf(string p) { lock (Hits) return Hits.GetValueOrDefault(p); }
        public async ValueTask DisposeAsync() { await App.StopAsync(); await App.DisposeAsync(); }
    }

    public static void Run(Action<string, Action> Test, Action<bool, string> True, Func<string, string, string, string, string, string, string, string, string, byte[]> Msg)
    {
        byte[] M(string title, string status = "通常", string eid = "", string serial = "1", string itype = "発表", string kind = "気象警報・注意報", string ver = "1.5_0", string dt = "2026-12-01T00:00:00Z")
            => Msg(title, status, eid, serial, itype, kind, ver, dt, "気象庁本庁");
        void EqT<T>(T a, T b, string m = "") { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{m} expected <{b}> got <{a}>"); }
        const string W = "気象警報・注意報（Ｒ０６）（大雨）";

        Test("config: all problems reported at once; cap must stay below 10 GB; contact required for the worker", () =>
        {
            var env = new Dictionary<string, string?> { ["TS_DB"] = "Host=x", ["TS_ARCHIVE_DIR"] = "/a", ["TS_CONTACT"] = "me@example.com" };
            var ok = RuntimeConfig.FromEnvironment(k => env.GetValueOrDefault(k), true); EqT(ok.DailyCapBytes, RuntimeConfig.DefaultCapBytes);
            var bad = new Dictionary<string, string?> { ["TS_DAILY_CAP_BYTES"] = "10000000000", ["TS_FEED_BASE"] = "not a url" };
            try { RuntimeConfig.FromEnvironment(k => bad.GetValueOrDefault(k), true); throw new Exception("should have failed"); }
            catch (ConfigException e) { EqT(e.Problems.Count, 5, string.Join("|", e.Problems)); }
            EqT(RuntimeConfig.FromEnvironment(k => new Dictionary<string, string?> { ["TS_DB"] = "d", ["TS_ARCHIVE_DIR"] = "a" }.GetValueOrDefault(k), false).Contact, "");
        });
        Test("pipeline: normal message -> stored, routed, live; original bytes archived untouched", () =>
        {
            var (p, s, a, _) = NewPipeline(); var bytes = M(W); var r = p.Process(Doc(bytes));
            EqT(r.WasNew, true); EqT(r.Record.ParseStatus, ParseStatus.Success); EqT(r.Record.RouteOutcome, RoutingOutcome.Matched);
            EqT(r.Record.LiveEligible, true); EqT(r.Record.MayNotify, true); True(a.Get(r.Record.Sha256)!.SequenceEqual(bytes), "bytes differ");
        });
        Test("pipeline: same bytes via another URL = new observation, no second document", () =>
        {
            var (p, s, _, _) = NewPipeline(); var b = M(W); p.Process(Doc(b, "http://x/1.xml")); var r2 = p.Process(Doc(b, "http://y/2.xml", "extra"));
            EqT(r2.WasNew, false); EqT(r2.Dedup, DedupClass.SameBytesDifferentUrl); EqT(s.ObservationCount, 2);
        });
        Test("pipeline: training/test never live; unsupported product stored but not live", () =>
        {
            var (p, _, _, _) = NewPipeline();
            var t = p.Process(Doc(M(W, status: "訓練"), "u1")).Record; EqT(t.LiveEligible, false); True(t.Flags.HasFlag(IngestFlags.NonNormalStatus), "flag");
            var u = p.Process(Doc(M("謎の電文", kind: "謎", ver: "9.9_9"), "u2")).Record; EqT(u.RouteOutcome, RoutingOutcome.UnsupportedProduct); EqT(u.LiveEligible, false); EqT(u.ParseStatus, ParseStatus.Success);
        });
        Test("pipeline: malformed, DTD, oversize and gzip inputs never throw", () =>
        {
            var (p, s, a, _) = NewPipeline(lim: new XmlLimits(MaxBytes: 5000));
            EqT(p.Process(Doc(Encoding.UTF8.GetBytes("<Report><Control>"), "u1")).Record.ParseStatus, ParseStatus.ParseFailed);
            EqT(p.Process(Doc(Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><!DOCTYPE a [<!ENTITY x \"y\">]><a>&x;</a>"), "u2")).Record.ParseStatus, ParseStatus.ParseFailed);
            EqT(p.Process(Doc(new byte[6000], "u3")).Record.ParseStatus, ParseStatus.ResourceLimitExceeded);
            EqT(p.Process(Doc(Encoding.UTF8.GetBytes("<a/>"), "u4")).Record.ParseStatus, ParseStatus.ParseFailed);
            var raw = M(W); using var ms = new MemoryStream(); using (var gz = new GZipStream(ms, CompressionLevel.Optimal, true)) gz.Write(raw);
            var gzBytes = ms.ToArray(); var g = p.Process(Doc(gzBytes, "u5")).Record;
            EqT(g.ParseStatus, ParseStatus.Success); True(a.Get(g.Sha256)!.SequenceEqual(gzBytes), "gzip original must be archived as received");
            using var bomb = new MemoryStream(); using (var gz = new GZipStream(bomb, CompressionLevel.Optimal, true)) gz.Write(new byte[2_000_000]);
            EqT(p.Process(Doc(bomb.ToArray(), "u6")).Record.ParseStatus, ParseStatus.ResourceLimitExceeded);
        });
        Test("pipeline: restart rebuild keeps series identity; correction links to stored original", () =>
        {
            var c = NewPipeline().c; var store = new InMemoryDocumentStore(); var arch = new FileSystemRawArchive(TmpDir());
            var p1 = new IngestPipeline(arch, null, store, c, new SeriesEngine());
            var r1 = p1.Process(Doc(M(W, dt: "2026-12-01T00:00:00Z"), "u1")).Record;
            var p2 = new IngestPipeline(arch, null, store, c, new SeriesEngine()); EqT(p2.Rebuild(), 1);
            var r2 = p2.Process(Doc(M(W, itype: "訂正", dt: "2026-12-01T01:00:00Z"), "u2")).Record;
            EqT(r2.SeriesId, r1.SeriesId); EqT(r2.SeriesState, SeriesState.Corrected);
        });

        Test("poller: conditional GET, new-only downloads, retries capped, kill switch, budget stop", () => Task.Run(async () =>
        {
            await using var j = await Jma.Start();
            j.Files["/msg/a.xml"] = M(W, dt: "2026-12-01T00:00:00Z"); j.Files["/msg/b.xml"] = M(W, itype: "訂正", dt: "2026-12-01T01:00:00Z"); j.SetFeed("regular", "b", "a");
            var (p, store, _, cat) = NewPipeline(); var polls = new InMemoryPollStateStore(); var kill = new Kill();
            var budget = new DownloadBudget(new InMemoryBudgetStore(), 5_000_000);
            var o = new FeedPollerOptions { BaseUrl = j.Base };
            var fp = new FeedPoller(new HttpClient(), budget, p, store, polls, kill, o, NullLogger<FeedPoller>.Instance);
            var r1 = await fp.PollAsync("regular", default); EqT(r1.Result, PollResult.Updated); EqT(r1.NewDocuments, 2);
            var r2 = await fp.PollAsync("regular", default); EqT(r2.Result, PollResult.NotModified); EqT(j.HitsOf("/msg/a.xml"), 1, "message downloaded twice");
            j.Files["/msg/c.xml"] = M(W, dt: "2026-12-01T02:00:00Z"); j.SetFeed("regular", "c", "b", "a");
            var r3 = await fp.PollAsync("regular", default); EqT(r3.NewDocuments, 1); EqT(r3.SkippedKnown, 2); EqT(j.HitsOf("/msg/a.xml"), 1, "known message re-downloaded");
            j.SetFeed("regular", "missing", "c", "b", "a");
            for (int i = 0; i < 5; i++) { j.Files["/feed/regular.xml"] = j.Files["/feed/regular.xml"].Concat(Encoding.UTF8.GetBytes($"<!--{i}-->")).ToArray(); await fp.PollAsync("regular", default); }
            True(j.HitsOf("/msg/missing.xml") <= 3, $"404 retried {j.HitsOf("/msg/missing.xml")} times");
            var st = polls.Get("regular")!; True(st.LastSuccessUtc is not null && st.ETag is not null, "poll state not saved");
            int before = j.HitsOf("/feed/regular.xml"); kill.On.Add("ingest"); var rk = await fp.PollAsync("regular", default);
            EqT(rk.Result, PollResult.SkippedKillSwitch); EqT(j.HitsOf("/feed/regular.xml"), before, "request made while kill switch engaged"); kill.On.Clear();
            True(budget.Used > 0 && budget.Used < 100_000, "budget not charged sensibly");
            var tiny = new FeedPoller(new HttpClient(), new DownloadBudget(new InMemoryBudgetStore(), 50), p, store, new InMemoryPollStateStore(), kill, o, NullLogger<FeedPoller>.Instance);
            EqT((await tiny.PollAsync("regular", default)).Result, PollResult.BudgetStop);
            True(fp.NextInterval("regular") >= o.HighInterval, "interval below configured minimum");
            var starving = new FeedPoller(new HttpClient(), new DownloadBudget(new InMemoryBudgetStore(), 50_000), p, store, new InMemoryPollStateStore(), kill, o, NullLogger<FeedPoller>.Instance);
            await starving.PollAsync("regular", default);
            True(starving.NextInterval("regular") > TimeSpan.FromHours(1), "interval not stretched under a tiny budget");
        }).GetAwaiter().GetResult());

        Test("api: envelope, filters, pagination, raw bytes, caching, errors, kill switch, rate limit, freshness", () => Task.Run(async () =>
        {
            var (p, store, arch, cat) = NewPipeline(); var polls = new InMemoryPollStateStore(); var kill = new Kill();
            var normalBytes = new List<byte[]>();
            for (int i = 0; i < 5; i++) { var b = M(W, dt: $"2026-12-01T0{i}:00:00Z", serial: i.ToString()); normalBytes.Add(b); p.Process(new IncomingDocument($"http://x/{i}.xml", "regular", "e", new DateTimeOffset(2026, 12, 1, i, 0, 0, TimeSpan.Zero), 200, null, null, b)); }
            var train = p.Process(Doc(M(W, status: "訓練", dt: "2026-12-02T00:00:00Z"), "http://x/t.xml")).Record;
            var now = new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero); var clock = () => now;
            var app = ApiHost.Build(new ApiDependencies(store, arch, polls, cat, kill, null, clock), new ApiOptions { RateLimitPermits = 40 }, null, b => { b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders(); });
            await app.StartAsync();
            var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            async Task<JsonElement> J(string path) { var r = await http.GetAsync(path); var t = await r.Content.ReadAsStringAsync(); return JsonDocument.Parse(t).RootElement; }

            var all = await J("/api/v1/documents?limit=100"); EqT(all.GetProperty("data").GetArrayLength(), 5, "default hides training");
            var withT = await J("/api/v1/documents?include_non_normal=true&limit=100"); EqT(withT.GetProperty("data").GetArrayLength(), 6);
            var d0 = all.GetProperty("data")[0]; EqT(d0.GetProperty("control_status").GetString(), "通常"); EqT(d0.GetProperty("serial").ValueKind, JsonValueKind.String);
            True(all.GetProperty("meta").GetProperty("attribution").GetProperty("source").GetString()!.Contains("気象庁"), "attribution missing");
            EqT(all.GetProperty("meta").GetProperty("attribution").GetProperty("unaltered").GetBoolean(), false);
            using (var resp = await http.GetAsync("/api/v1/documents?limit=100")) True((await resp.Content.ReadAsStringAsync()).Contains("通常"), "Japanese must not be \\u-escaped");
            var seen = new List<string>(); string? cur = null;
            do { var pg = await J("/api/v1/documents?limit=2" + (cur is null ? "" : "&cursor=" + cur)); foreach (var x in pg.GetProperty("data").EnumerateArray()) seen.Add(x.GetProperty("sha256").GetString()!);
                 var nc = pg.GetProperty("meta").GetProperty("next_cursor"); cur = nc.ValueKind == JsonValueKind.Null ? null : nc.GetString(); } while (cur is not null);
            EqT(seen.Count, 5); EqT(seen.Distinct().Count(), 5, "pagination repeated or skipped documents");
            var sha = all.GetProperty("data")[2].GetProperty("sha256").GetString()!;
            var raw = await http.GetAsync($"/api/v1/documents/{sha}/raw"); var rb = await raw.Content.ReadAsByteArrayAsync();
            True(rb.SequenceEqual(arch.Get(sha)!), "raw differs from archive"); EqT(raw.Headers.GetValues("X-TerraSignal-Unaltered").First(), "true");
            var cond = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/documents/{sha}/raw"); cond.Headers.TryAddWithoutValidation("If-None-Match", $"\"{sha}\"");
            EqT((await http.SendAsync(cond)).StatusCode, HttpStatusCode.NotModified);
            EqT((await http.GetAsync("/api/v1/documents/zzz")).StatusCode, HttpStatusCode.BadRequest);
            EqT((await http.GetAsync("/api/v1/documents/" + new string('0', 64))).StatusCode, HttpStatusCode.NotFound);
            var bad = await http.GetAsync("/api/v1/documents?since=yesterday"); EqT(bad.StatusCode, HttpStatusCode.BadRequest); EqT(bad.Content.Headers.ContentType!.MediaType, "application/problem+json");
            EqT((await http.GetAsync("/api/v1/documents?cursor=%25%25")).StatusCode, HttpStatusCode.BadRequest);
            var rid = await http.GetAsync("/api/v1/system/health"); True(rid.Headers.Contains("X-Request-Id"), "request id header");
            var f0 = await J("/api/v1/system/status"); EqT(f0.GetProperty("meta").GetProperty("source_freshness").GetProperty("state").GetString(), "unknown");
            foreach (var f in new[] { "regular", "extra", "eqvol", "other" }) polls.Save(new PollState(f, null, null, now, now.AddMinutes(-1), 200, 0, null));
            EqT((await J("/api/v1/system/status")).GetProperty("meta").GetProperty("source_freshness").GetProperty("state").GetString(), "fresh");
            now = now.AddHours(1); EqT((await J("/api/v1/system/status")).GetProperty("meta").GetProperty("source_freshness").GetProperty("state").GetString(), "stale");
            kill.On.Add("public-display"); EqT((await http.GetAsync("/api/v1/documents")).StatusCode, HttpStatusCode.ServiceUnavailable); EqT((await http.GetAsync("/api/v1/system/health")).StatusCode, HttpStatusCode.OK); kill.On.Clear();
            EqT((await J("/api/v1/products")).GetProperty("data").GetArrayLength(), 1);
            int limited = 0; string? retry = null;
            for (int i = 0; i < 60; i++) { var r = await http.GetAsync("/api/v1/system/health"); if (r.StatusCode == HttpStatusCode.TooManyRequests) { limited++; retry = r.Headers.RetryAfter?.Delta?.TotalSeconds.ToString(); } }
            True(limited > 0 && retry is not null, "rate limit never triggered / no Retry-After");
            await app.StopAsync();
        }).GetAwaiter().GetResult());
    }
}
