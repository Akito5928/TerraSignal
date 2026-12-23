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

/// <summary>Tests on OFFICIAL JMA sample messages (tests/fixtures/warning_r06, unmodified) and on minimal edits of them.</summary>
static class R06Tests
{
    static string Dir => Path.Combine(AppContext.BaseDirectory, "fixtures", "warning_r06");
    static string Text(string name) => File.ReadAllText(Path.Combine(Dir, name), Encoding.UTF8);
    static ProductCatalog Cat() { var c = new ProductCatalog(); foreach (var f in WarningR06.KnownFormats()) { c.Add(f); c.Enable(f.Id); } return c; }
    static (IngestPipeline p, InMemoryDocumentStore s, FileSystemRawArchive a, ProductCatalog c) Pipe()
    {
        var c = Cat(); var s = new InMemoryDocumentStore(); var a = new FileSystemRawArchive(Path.Combine(Path.GetTempPath(), "ts_r06_" + Guid.NewGuid().ToString("N")));
        return (new IngestPipeline(a, null, s, c, new SeriesEngine()), s, a, c);
    }
    static IncomingDocument In(string xml, string url) => new(url, "regular", "e", DateTimeOffset.UtcNow, 200, "application/xml", null, Encoding.UTF8.GetBytes(xml));
    static void Eq<T>(T a, T b, string m = "") { if (!EqualityComparer<T>.Default.Equals(a, b)) throw new Exception($"{m} expected <{b}> got <{a}>"); }

    public static void Run(Action<string, Action> Test, Action<bool, string> True)
    {
        var files = Directory.GetFiles(Dir, "*.xml").Select(Path.GetFileName).Cast<string>().OrderBy(x => x).ToList();

        Test("R06 body: every official fixture parses with zero diagnostics", () =>
        {
            True(files.Count >= 7, "fixtures missing");
            foreach (var f in files) { var b = WarningR06.Parse(SafeXml.Parse(File.ReadAllBytes(Path.Combine(Dir, f)))); True(b.Diagnostics.Count == 0, f + ": " + string.Join("; ", b.Diagnostics)); True(b.Groups.Count >= 4, f + " groups"); }
        });
        Test("R06 body: typed values equal the official document (VPWW55 JPDA)", () =>
        {
            var b = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(Text("VPWW55_JPDA_20251027120000.xml"))));
            var g = b.Groups[0]; Eq(g.Type, "気象警報・注意報（府県予報区等）"); var it = g.Items[0]; Eq(it.AreaName, "青森県"); Eq(it.AreaCode, "020000");
            var k = it.Kinds[0]; Eq(k.Name, "レベル４大雨危険警報"); Eq(k.Code, "43"); Eq(k.Status, "発表"); Eq(it.ChangeStatus, "警報・注意報種別に変化有"); Eq(it.FullStatus, "全域"); Eq(it.EditingMark, "1");
            Eq(k.IsRelease, false); True(b.Headline().Contains("青森県"), "headline");
            True(b.Groups.SelectMany(x => x.Items).SelectMany(x => x.Kinds).SelectMany(x => x.Properties).SelectMany(x => x.Significancies).Any(s => s.Name == "警戒レベル４相当" && s.Code == "41"), "warning level (Significancy) missing");
        });
        Test("R06 body: 'no warning' Kind has no Name/Code and no ChangeStatus/FullStatus/EditingMark", () =>
        {
            var b = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(Text("VPWW56_JPWB_20251027120000.xml"))));
            var none = b.Groups.SelectMany(x => x.Items).Where(i => i.Kinds.Any(k => k.IsNoWarning)).ToList(); True(none.Count > 0, "no 'none' item in fixture");
            foreach (var i in none) { Eq(i.Kinds.Count, 1); Eq(i.Kinds[0].Name, (string?)null); Eq(i.ChangeStatus, (string?)null); Eq(i.FullStatus, (string?)null); Eq(i.EditingMark, (string?)null); }
        });
        Test("R06 body: comments, offices and addition notes are typed; storm-surge section type is accepted", () =>
        {
            var b = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(Text("VPWW56_JPDA_20251027120000.xml")))); True(b.Comments.Count > 0 && b.Offices.Count > 0, "comment/office");
            Eq(b.Offices.Any(o => o.Type == "気象関係"), true);
            var w = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(Text("VPWW59_JPGA_20251028100000.xml")))); True(w.Groups.SelectMany(g => g.Items).SelectMany(i => i.Kinds).Any(k => k.AdditionNotes.Count > 0), "addition notes");
        });
        Test("R06 body: documented release (解除) is recognised; unknown values are kept and reported, never guessed", () =>
        {
            var xml = Text("VPWW55_JPDA_20251027120000.xml");
            var rel = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(new Regex("<Status>発表</Status>").Replace(xml, "<Status>解除</Status>", 1))));
            Eq(rel.Groups[0].Items[0].Kinds[0].IsRelease, true); Eq(rel.Diagnostics.Count, 0);
            var odd = WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(new Regex("<Status>発表</Status>").Replace(xml, "<Status>謎の状態</Status>", 1))));
            True(odd.Diagnostics.Any(d => d.Contains("謎の状態")), "unknown status must be reported"); Eq(odd.Groups[0].Items[0].Kinds[0].Status, "謎の状態");
            foreach (var s in new[] { "継続", "特別警報から危険警報", "特別警報から警報", "特別警報から注意報", "危険警報から警報", "危険警報から注意報", "警報から注意報" })
                Eq(WarningR06.Parse(SafeXml.Parse(Encoding.UTF8.GetBytes(new Regex("<Status>発表</Status>").Replace(xml, $"<Status>{s}</Status>", 1)))).Diagnostics.Count, 0, s);
        });
        Test("R06 pipeline: all fixtures route to the known formats, live, Documented, payload stored; others unsupported", () =>
        {
            var (p, s, a, c) = Pipe();
            foreach (var f in files) { var r = p.Process(In(Text(f), "file://" + f)).Record; Eq(r.RouteOutcome, RoutingOutcome.Matched, f); Eq(r.LiveEligible, true, f); Eq(r.SeriesConfidence, RuleConfidence.Documented, f); True(r.PayloadJson is not null && r.PayloadDiagnostics!.Count == 0, f); Eq(r.MayNotify, true, f); }
            var other = Text("VPWW55_JPDA_20251027120000.xml").Replace("（Ｒ０６）（大雨）", "（Ｒ０６）（未知）"); Eq(p.Process(In(other, "file://x")).Record.RouteOutcome, RoutingOutcome.UnsupportedProduct);
        });
        Test("R06 pipeline: broken Body -> BodyParseFailed, archived, never live", () =>
        {
            var (p, s, a, c) = Pipe(); var xml = Regex.Replace(Text("VPWW55_JPDA_20251027120000.xml"), "<Body[\\s\\S]*</Body>", "");
            var r = p.Process(In(xml, "file://nobody")).Record; Eq(r.ParseStatus, ParseStatus.BodyParseFailed); Eq(r.LiveEligible, false); True(a.Exists(r.Sha256), "must still be archived");
        });
        Test("R06 series: previous message = same Title+Status+EditorialOffice, ordered by ReportDateTime (documented), EventID ignored", () =>
        {
            var (p, s, a, c) = Pipe(); var xml = Text("VPWW55_JPDA_20251027120000.xml");
            string With(string report, string control, string itype, string office = "") =>
                Regex.Replace(Regex.Replace(Regex.Replace(xml, "<ReportDateTime>.*?</ReportDateTime>", $"<ReportDateTime>{report}</ReportDateTime>"), "<DateTime>.*?</DateTime>", $"<DateTime>{control}</DateTime>"), "<InfoType>.*?</InfoType>", $"<InfoType>{itype}</InfoType>");
            var first = p.Process(In(With("2025-10-27T12:00:00+09:00", "2025-10-27T03:00:00Z", "発表"), "u1")).Record;
            // later ReportDateTime but EARLIER Control/DateTime: only ReportDateTime ordering resolves the correction link
            var corr = p.Process(In(With("2025-10-27T13:00:00+09:00", "2025-10-27T02:00:00Z", "訂正"), "u2")).Record;
            Eq(corr.SeriesId, first.SeriesId); Eq(corr.SeriesState, SeriesState.Corrected); True(!corr.Flags.HasFlag(IngestFlags.OrderingAmbiguous), "ordering flag");
            var other = p.Process(In(With("2025-10-27T12:00:00+09:00", "2025-10-27T03:00:00Z", "発表").Replace("<EditorialOffice>青森地方気象台</EditorialOffice>", "<EditorialOffice>別の官署</EditorialOffice>"), "u3")).Record;
            True(other.SeriesId != first.SeriesId || !xml.Contains("<EditorialOffice>青森地方気象台</EditorialOffice>"), "different office must be a different series");
        });
        Test("R06 api: detail returns the typed payload, list stays light", () => Task.Run(async () =>
        {
            var (p, s, a, c) = Pipe(); var polls = new InMemoryPollStateStore();
            var rec = p.Process(In(Text("VPWW55_JPDA_20251027120000.xml"), "u1")).Record;
            var app = ApiHost.Build(new ApiDependencies(s, a, polls, c, new NeverEngaged()), new ApiOptions(), null, b => { b.WebHost.UseUrls("http://127.0.0.1:0"); b.Logging.ClearProviders(); });
            await app.StartAsync(); var url = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            var detail = JsonDocument.Parse(await http.GetStringAsync($"/api/v1/documents/{rec.Sha256}")).RootElement.GetProperty("data");
            Eq(detail.GetProperty("payload").GetProperty("groups")[0].GetProperty("items")[0].GetProperty("kinds")[0].GetProperty("code").GetString(), "43");
            Eq(detail.GetProperty("payload_diagnostics").GetArrayLength(), 0);
            var list = JsonDocument.Parse(await http.GetStringAsync("/api/v1/documents")).RootElement.GetProperty("data")[0];
            Eq(list.TryGetProperty("payload", out _), false); Eq(list.GetProperty("has_payload").GetBoolean(), true);
            await app.StopAsync();
        }).GetAwaiter().GetResult());
    }

    static string Headline(this WarningR06Body b) => b.HeadlineText;
}
