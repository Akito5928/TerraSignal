using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Xml;

namespace TerraSignal.Ingest;

/// <summary>Intervals are PROVISIONAL (set after the Phase 0 live probe, spec U-02/U-03/U-09).</summary>
public sealed record FeedPollerOptions
{
    public string BaseUrl { get; init; } = "https://www.data.jma.go.jp/developer/xml/feed/";
    public string[] HighFrequency { get; init; } = ["regular", "extra", "eqvol", "other"];
    public string[] Long { get; init; } = ["regular_l", "extra_l", "eqvol_l", "other_l"];
    public TimeSpan HighInterval { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan LongInterval { get; init; } = TimeSpan.FromHours(1);
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromMinutes(15);
    public int MaxNewMessagesPerPoll { get; init; } = 300;
    public int MaxAttemptsPerMessageUrl { get; init; } = 3;
    /// <summary>Share of the daily cap that feed-list polling may consume (the rest is for message files).</summary>
    public double FeedListBudgetShare { get; init; } = 0.5;
    public long MaxResponseBytes { get; init; } = 64L << 20;
    public IEnumerable<string> AllFeeds => HighFrequency.Concat(Long);
}

public enum PollResult { Updated, NotModified, SkippedKillSwitch, BudgetStop, HttpError, ParseError, NetworkError }
public sealed record PollOutcome(string Feed, PollResult Result, int NewDocuments, int SkippedKnown, int MessageFailures, long Bytes, string? Detail = null);

/// <summary>
/// Polls one Atom feed politely: conditional requests, one sequential connection, every byte charged to the IP-level budget,
/// message files fetched only once per URL, kill switch honoured before every request. Failures never throw out of PollAsync
/// (except cancellation).
/// </summary>
public sealed class FeedPoller(HttpClient http, DownloadBudget budget, IngestPipeline pipeline, IDocumentStore store, IPollStateStore polls,
    IKillSwitch kill, FeedPollerOptions options, ILogger<FeedPoller> log, Func<DateTimeOffset>? clock = null)
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, int> _urlFailures = new();
    private readonly Dictionary<string, double> _emaBytes = new();

    private sealed record Fetched(HttpStatusCode Status, HttpResponseHeaders Headers, HttpContentHeaders? ContentHeaders, byte[] Body);

    private async Task<Fetched> FetchAsync(string url, Action<HttpRequestMessage>? prep, CancellationToken ct)
    {
        budget.Check();
        using var req = new HttpRequestMessage(HttpMethod.Get, url); prep?.Invoke(req);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var host = new Uri(url).Host;
        if (resp.Content.Headers.ContentLength is long cl) budget.Check(cl);
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var ms = new MemoryStream(); var buf = new byte[81920]; int n;
        while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            budget.Charge(host, n);                                    // throws BudgetExceededException at the cap
            if (ms.Length + n > options.MaxResponseBytes) throw new XmlLimitException($"response larger than {options.MaxResponseBytes} bytes");
            ms.Write(buf, 0, n);
        }
        return new(resp.StatusCode, resp.Headers, resp.Content.Headers, ms.ToArray());
    }

    public async Task<PollOutcome> PollAsync(string feed, CancellationToken ct)
    {
        var st = polls.Get(feed) ?? new PollState(feed, null, null, null, null, null, 0, null);
        PollOutcome Done(PollResult r, int added = 0, int known = 0, int fails = 0, long bytes = 0, string? detail = null, PollState? update = null)
        { if (update is not null) polls.Save(update); return new(feed, r, added, known, fails, bytes, detail); }
        if (kill.IsEngaged("ingest")) return Done(PollResult.SkippedKillSwitch, detail: "kill switch 'ingest' engaged");
        var now = _now(); long bytes = 0;
        try
        {
            var url = options.BaseUrl.TrimEnd('/') + "/" + feed + ".xml";
            var f = await FetchAsync(url, r =>
            {
                if (!string.IsNullOrEmpty(st.ETag)) r.Headers.TryAddWithoutValidation("If-None-Match", st.ETag);
                if (!string.IsNullOrEmpty(st.LastModified)) r.Headers.TryAddWithoutValidation("If-Modified-Since", st.LastModified);
            }, ct).ConfigureAwait(false);
            bytes = f.Body.LongLength; Track(feed, bytes);
            if (f.Status == HttpStatusCode.NotModified)
                return Done(PollResult.NotModified, bytes: bytes, update: st with { LastAttemptUtc = now, LastSuccessUtc = now, LastStatus = 304, ConsecutiveFailures = 0, LastError = null });
            if (f.Status != HttpStatusCode.OK)
                return Done(PollResult.HttpError, bytes: bytes, detail: $"HTTP {(int)f.Status}", update: st with { LastAttemptUtc = now, LastStatus = (int)f.Status, ConsecutiveFailures = st.ConsecutiveFailures + 1, LastError = $"HTTP {(int)f.Status}" });
            AtomFeed atom;
            try { atom = AtomFeedParser.Parse(SafeXml.Parse(f.Body)); }
            catch (Exception e) when (e is System.Xml.XmlException or FormatException or XmlLimitException)
            { return Done(PollResult.ParseError, bytes: bytes, detail: e.Message, update: st with { LastAttemptUtc = now, LastStatus = 200, ConsecutiveFailures = st.ConsecutiveFailures + 1, LastError = "feed parse: " + e.Message }); }

            int added = 0, known = 0, fails = 0;
            var entries = atom.Entries.Reverse().ToList();              // feeds list newest first; ingest oldest first
            foreach (var e in entries)
            {
                ct.ThrowIfCancellationRequested();
                var href = e.XmlHref;
                if (string.IsNullOrWhiteSpace(href)) continue;
                if (store.UrlSeen(href)) { known++; continue; }
                if (_urlFailures.GetValueOrDefault(href) >= options.MaxAttemptsPerMessageUrl) continue;
                if (added >= options.MaxNewMessagesPerPoll) break;
                if (kill.IsEngaged("ingest")) break;
                try
                {
                    var m = await FetchAsync(href, null, ct).ConfigureAwait(false);
                    bytes += m.Body.LongLength;
                    if (m.Status != HttpStatusCode.OK) { _urlFailures[href] = _urlFailures.GetValueOrDefault(href) + 1; fails++; continue; }
                    pipeline.Process(new IncomingDocument(href, feed, e.Id, _now(), 200, m.ContentHeaders?.ContentType?.ToString(),
                        m.ContentHeaders?.ContentEncoding.FirstOrDefault(), m.Body));
                    added++;
                }
                catch (XmlLimitException ex) { _urlFailures[href] = options.MaxAttemptsPerMessageUrl; fails++; log.LogWarning("message {Url} refused: {Msg}", href, ex.Message); }
                catch (HttpRequestException ex) { _urlFailures[href] = _urlFailures.GetValueOrDefault(href) + 1; fails++; log.LogWarning("message {Url} failed: {Msg}", href, ex.Message); }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { _urlFailures[href] = _urlFailures.GetValueOrDefault(href) + 1; fails++; }
            }
            var etag = f.Headers.ETag?.ToString() ?? f.ContentHeaders?.GetValues("ETag").FirstOrDefault();
            var lm = f.ContentHeaders?.LastModified?.ToString("R");
            return Done(PollResult.Updated, added, known, fails, bytes, update: st with { ETag = etag ?? st.ETag, LastModified = lm ?? st.LastModified,
                LastAttemptUtc = now, LastSuccessUtc = now, LastStatus = 200, ConsecutiveFailures = 0, LastError = null });
        }
        catch (BudgetExceededException e) { return Done(PollResult.BudgetStop, bytes: bytes, detail: e.Message, update: st with { LastAttemptUtc = now, LastError = e.Message }); }
        catch (XmlLimitException e) { return Done(PollResult.ParseError, bytes: bytes, detail: e.Message, update: st with { LastAttemptUtc = now, ConsecutiveFailures = st.ConsecutiveFailures + 1, LastError = e.Message }); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        { return Done(PollResult.NetworkError, bytes: bytes, detail: e.Message, update: st with { LastAttemptUtc = now, ConsecutiveFailures = st.ConsecutiveFailures + 1, LastError = e.Message }); }
    }

    private void Track(string feed, long bytes) => _emaBytes[feed] = _emaBytes.TryGetValue(feed, out var v) ? 0.7 * v + 0.3 * bytes : bytes;

    /// <summary>Base interval, stretched so this feed's list downloads cannot exceed its share of the daily cap, with exponential backoff on failures.</summary>
    public TimeSpan NextInterval(string feed)
    {
        var baseI = options.HighFrequency.Contains(feed) ? options.HighInterval : options.LongInterval;
        var perFeedDaily = options.FeedListBudgetShare * budget.CapBytes / options.AllFeeds.Count();
        var needed = _emaBytes.TryGetValue(feed, out var ema) ? TimeSpan.FromSeconds(86400.0 * ema / perFeedDaily) : TimeSpan.Zero;
        var interval = needed > baseI ? needed : baseI;
        var fails = polls.Get(feed)?.ConsecutiveFailures ?? 0;
        if (fails > 0) interval = TimeSpan.FromTicks(Math.Min(options.MaxBackoff.Ticks, interval.Ticks * (long)Math.Pow(2, Math.Min(fails, 10))));
        return interval;
    }
}
