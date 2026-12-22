using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TerraSignal.Core.Pipeline;

namespace TerraSignal.Ingest;

/// <summary>Hosted loop around <see cref="FeedPoller"/>. Never crashes on poll errors; pauses (not exits) when the daily budget is reached.</summary>
public sealed class FeedPollerService(FeedPoller poller, IngestPipeline pipeline, FeedPollerOptions options, ILogger<FeedPollerService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        log.LogInformation("rebuilt series state from {N} stored documents", pipeline.Rebuild());
        var due = options.AllFeeds.ToDictionary(f => f, _ => DateTimeOffset.MinValue);
        while (!ct.IsCancellationRequested)
        {
            var now = DateTimeOffset.UtcNow;
            var next = options.AllFeeds.Where(f => due[f] <= now).OrderBy(f => options.HighFrequency.Contains(f) ? 0 : 1).FirstOrDefault();
            if (next is null) { await SafeDelay(TimeSpan.FromSeconds(1), ct); continue; }
            try
            {
                var o = await poller.PollAsync(next, ct);
                log.LogInformation("{Feed}: {Result} new={New} known={Known} fail={Fail} bytes={Bytes} {Detail}", o.Feed, o.Result, o.NewDocuments, o.SkippedKnown, o.MessageFailures, o.Bytes, o.Detail);
                if (o.Result == PollResult.BudgetStop)
                {
                    var tomorrow = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
                    log.LogWarning("daily download budget reached; pausing all polling until {Until:o}", tomorrow);
                    foreach (var f in options.AllFeeds) due[f] = tomorrow;
                    continue;
                }
                due[next] = DateTimeOffset.UtcNow + poller.NextInterval(next);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception e) { log.LogError(e, "unexpected error polling {Feed}", next); due[next] = DateTimeOffset.UtcNow + options.MaxBackoff; }
        }
    }
    private static async Task SafeDelay(TimeSpan t, CancellationToken ct) { try { await Task.Delay(t, ct); } catch (OperationCanceledException) { } }
}
