using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TerraSignal.Api;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Bodies;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;
using TerraSignal.Core.Xml;

/// <summary>Official time-series / early-caution samples (tests/fixtures/timeseries, unmodified) and minimal edits of them.</summary>
static class TimeSeriesTests
{
    static string Dir => Path.Combine(AppContext.BaseDirectory, "fixtures", "timeseries");
    static string[] Files(string prefix) => Directory.GetFiles(Dir, prefix + "*.xml").Select(Path.GetFileName).Cast<string>().OrderBy(x => x).ToArray();
    static string Text(string f) => File.ReadAllText(Path.Combine(Dir, f), Encoding.UTF8);
    static TimeSeriesBody P(string xml) => TimeSeries.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(xml)));
    static ProductCatalog Cat() { var c = new ProductCatalog(); foreach (var f in KnownFormats.All()) { c.Add(f); if (f.Lifecycle == ProductLifecycle.Active) c.Enable(f.Id); } return c; }
    static (IngestPipeline p, InMemoryDocumentStore s, FileSystemRawArchive a, ProductCatalog c) Pipe(long maxPayload = 1L << 20)
    {
        var c = Cat(); var s = new InMemoryDocumentStore(); var a = new FileSystemRawArchive(Path.Combine(Path.GetTempPath(), "ts_ts_" + Guid.NewGuid().ToString("N")));
        return (new IngestPipeline(a, null, s, c, new SeriesEngine(), null, null, maxPayload), s, a, c);
    }
    static IncomingDocument In(string xml, string url) => new(url, "regular", "e", DateTimeOffset.UtcNow, 200, "application/xml", null, Encoding.UTF8.GetBytes(xml));
    static void Eq<T>(T a, T b, string m = "") { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{m} expected <{b}> got <{a}>"); }

    public static void Run(Action<string, Action> Test, Action<bool, string> True)
    {
        var wp = Files("VPWP50"); var fd = Files("VPFD61");
        Test("timeseries body: official fixtures parse with zero diagnostics; every refID resolves to a TimeDefine", () =>
        {
            True(wp.Length == 1 && fd.Length == 2, "fixtures");
            foreach (var f in wp.Concat(fd)) { var b = P(Text(f)); True(b.Diagnostics.Count == 0, f + ": " + string.Join("; ", b.Diagnostics)); True(b.Blocks[0].Series.Count >= 1, f); }
        });
        Test("timeseries body: VPWP50 values keep type/unit/description and link to their TimeDefine; levels come with name and code", () =>
        {
            var b = P(Text(wp[0])); True(b.Blocks[0].Type == "量的予想時系列（市町村等）", "block type");
            var s = b.Blocks[0].Series[0]; True(s.TimeDefines.Count >= 2 && s.TimeDefines[0].DateTimeUtc is not null, "time defines"); Eq(s.TimeDefines[0].Duration, "PT3H");
            var vals = s.Items.SelectMany(i => i.Kinds).SelectMany(k => k.Properties).SelectMany(p => p.Values).ToList(); True(vals.Count > 100, "values");
            var rain = vals.First(v => v.Element == "Precipitation"); Eq(rain.Attributes["unit"], "mm"); True(rain.Attributes.ContainsKey("description") && rain.Text.Length > 0, "rain value"); True(s.TimeDefines.Any(t => t.Id == rain.RefId), "refId");
            var sig = vals.First(v => v.Element == "Significancy"); True(sig.Attributes["child:Name"].Contains("警戒レベル") || sig.Attributes["child:Name"].Contains("級"), "level name"); True(sig.Attributes["child:Code"].Length > 0, "level code");
            True(s.Items.All(i => i.AreaCode.Length == 7 && i.Kinds.All(k => k.Status == "発表" && k.DateTimes.Any(d => d.Type == "発表時刻"))), "area/kind shape");
        });
        Test("timeseries body: VPFD61 keeps ranks verbatim (高/中/なし, or empty with condition 値なし) and the sentence", () =>
        {
            var withRank = P(Text(fd.First(f => Text(f).Contains(">高<") || Text(f).Contains(">中<")))); var v = withRank.Blocks[0].Series.SelectMany(s => s.Items).SelectMany(i => i.Kinds).SelectMany(k => k.Properties).SelectMany(p => p.Values).ToList();
            True(v.All(x => x.Element == "PossibilityRankOfWarning" && x.Attributes.ContainsKey("type")), "elements"); True(v.Any(x => x.Text is "高" or "中"), "ranks"); Eq(withRank.Blocks[0].Type, "区域予報");
            var none = P(Text(fd.First(f => !Text(f).Contains(">高<") && !Text(f).Contains(">中<")))).Blocks[0].Series.SelectMany(s => s.Items).SelectMany(i => i.Kinds).SelectMany(k => k.Properties).SelectMany(p => p.Values);
            True(none.Any(x => x.Text == "" && x.Attributes.GetValueOrDefault("condition") == "値なし"), "condition 値なし must be kept");
        });
        Test("timeseries body: unknown Part and dangling refID are reported, values still kept", () =>
        {
            var xml = Text(fd[0]);
            var odd = P(xml.Replace("PossibilityRankOfWarningPart", "謎Part")); True(odd.Diagnostics.Any(d => d.Contains("unknown Part")), "unknown part");
            var dangling = P(Regex.Replace(xml, "refID=\"1\"", "refID=\"99\"", RegexOptions.None)); True(dangling.Diagnostics.Any(d => d.Contains("refID '99'")), "dangling refID");
            True(dangling.Blocks[0].Series[0].Items.Count > 0, "still parsed");
        });
        Test("timeseries pipeline: both formats Matched/live/Documented; legacy 1.2_0 is recognised but not live; 遅延 is handled", () =>
        {
            var (p, s, a, c) = Pipe();
            var w = p.Process(In(Text(wp[0]), "u1")).Record; Eq(w.RouteOutcome, RoutingOutcome.Matched); Eq(w.LiveEligible, true); Eq(w.SeriesConfidence, RuleConfidence.Documented);
            var e = p.Process(In(Text(fd[0]), "u2")).Record; Eq(e.RouteOutcome, RoutingOutcome.Matched); Eq(e.LiveEligible, true); Eq(e.SeriesConfidence, RuleConfidence.Documented);
            var legacy = Text(fd[0]).Replace("<Title>早期注意情報（明後日まで）</Title>", "<Title>警報級の可能性（明日まで）</Title>").Replace("<InfoKindVersion>1.5_0</InfoKindVersion>", "<InfoKindVersion>1.2_0</InfoKindVersion>");
            var l = p.Process(In(legacy, "u3")).Record; Eq(l.RouteOutcome, RoutingOutcome.FormatNotEnabled); Eq(l.LiveEligible, false);
            var delayed = p.Process(In(Text(fd[0]).Replace("<InfoType>発表</InfoType>", "<InfoType>遅延</InfoType>"), "u4")).Record; Eq(delayed.SeriesState, SeriesState.DelayedUnresolved);
        });
        Test("timeseries series: a 修正発表 (InfoType 発表 with newer ReportDateTime) stays in the same series and is not mistaken for a correction", () =>
        {
            var (p, _, _, _) = Pipe(); var xml = Text(wp[0]);
            string At(string t) => Regex.Replace(xml, "<ReportDateTime>.*?</ReportDateTime>", $"<ReportDateTime>{t}</ReportDateTime>");
            var a1 = p.Process(In(At("2025-10-28T11:00:00+09:00"), "u1")).Record; var a2 = p.Process(In(At("2025-10-28T11:20:00+09:00"), "u2")).Record;
            Eq(a2.SeriesId, a1.SeriesId); Eq(a2.SeriesState, SeriesState.Active); Eq(a2.LiveEligible, true);
        });
        Test("payload size policy: oversized payloads are not stored, flagged, and regenerated identically by the API on request", () => Task.Run(async () =>
        {
            var (pSmall, sSmall, aS, c) = Pipe(maxPayload: 1000); var big = pSmall.Process(In(Text(wp[0]), "u1")).Record;
            True(big.PayloadJson is null && big.Flags.HasFlag(IngestFlags.PayloadOmitted), "payload must be omitted and flagged"); Eq(big.LiveEligible, true);
            var (pFull, sFull, aF, c2) = Pipe(); var full = pFull.Process(In(Text(wp[0]), "u1")).Record; True(full.PayloadJson is not null, "stored when small enough");
            var app = ApiHost.Build(new ApiDependencies(sSmall, aS, new InMemoryPollStateStore(), c, new NeverEngaged()), new ApiOptions(), null, b => { b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders(); });
            await app.StartAsync(); var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(url) }; var json = await http.GetStringAsync($"/api/v1/documents/{big.Sha256}");
            var data = JsonDocument.Parse(json).RootElement.GetProperty("data"); Eq(data.GetProperty("payload_regenerated_on_demand").GetBoolean(), true);
            Eq(data.GetProperty("payload").GetProperty("blocks")[0].GetProperty("series")[0].GetProperty("items").GetArrayLength(), JsonDocument.Parse(full.PayloadJson!).RootElement.GetProperty("blocks")[0].GetProperty("series")[0].GetProperty("items").GetArrayLength());
            var list = JsonDocument.Parse(await http.GetStringAsync("/api/v1/documents")).RootElement.GetProperty("data")[0]; Eq(list.GetProperty("has_payload").GetBoolean(), true);
            await app.StopAsync();
        }).GetAwaiter().GetResult());
    }
}
