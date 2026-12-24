using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Bodies;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;

namespace TerraSignal.Api;

/// <summary>Limits and thresholds are PROVISIONAL owner/ops decisions (D-O4, U-09): configuration, not design.</summary>
public sealed record ApiOptions
{
    public int RateLimitPermits { get; init; } = 120;
    public TimeSpan RateLimitWindow { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan FreshWithin { get; init; } = TimeSpan.FromMinutes(10);
    public string[] HighFrequencyFeeds { get; init; } = ["regular", "extra", "eqvol", "other"];
    public string SourceAttribution { get; init; } = "出典：気象庁ホームページ（防災情報XML）を加工して作成";
    public string ProcessingNotice { get; init; } = "TerraSignal が加工したデータです。加工内容に関する責任は TerraSignal にあります。気象庁が発表した原本は raw エンドポイントで改変なしに取得できます。";
}

public sealed record ApiDependencies(IDocumentStore Documents, IRawArchive Archive, IPollStateStore Polls, ProductCatalog Catalog,
    IKillSwitch Kill, DownloadBudget? Budget = null, Func<DateTimeOffset>? Clock = null, BodyParserRegistry? Bodies = null);

public static class ApiHost
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static WebApplication Build(ApiDependencies d, ApiOptions? opt = null, string[]? args = null, Action<WebApplicationBuilder>? configure = null)
    {
        opt ??= new ApiOptions(); var clock = d.Clock ?? (() => DateTimeOffset.UtcNow);
        var b = WebApplication.CreateBuilder(args ?? []);
        configure?.Invoke(b);
        b.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.PropertyNamingPolicy = Json.PropertyNamingPolicy; o.SerializerOptions.DictionaryKeyPolicy = Json.DictionaryKeyPolicy;
            o.SerializerOptions.Encoder = Json.Encoder; o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        });
        b.Services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => RateLimitPartition.GetFixedWindowLimiter(
                ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = opt.RateLimitPermits, Window = opt.RateLimitWindow, QueueLimit = 0 }));
            o.OnRejected = async (c, ct) =>
            {
                c.HttpContext.Response.Headers.RetryAfter = ((int)opt.RateLimitWindow.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                await Problem(c.HttpContext, 429, "Too Many Requests", "rate limit exceeded; see Retry-After").ExecuteAsync(c.HttpContext);
            };
        });
        var app = b.Build();

        app.Use(async (ctx, next) =>
        {
            var rid = ctx.Request.Headers["X-Request-Id"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(rid) || rid.Length > 64 || rid.Any(c => !(char.IsLetterOrDigit(c) || c is '-' or '_'))) rid = Guid.NewGuid().ToString("N");
            ctx.Items["rid"] = rid; ctx.Response.Headers["X-Request-Id"] = rid;
            try { await next(); }
            catch (Exception) when (!ctx.Response.HasStarted) { await Problem(ctx, 500, "Internal Server Error", "unexpected error").ExecuteAsync(ctx); }
        });
        app.UseRateLimiter();
        app.Use(async (ctx, next) =>   // public-display kill switch: everything except health goes dark within one request
        {
            if (ctx.Request.Path.StartsWithSegments("/api/v1") && !ctx.Request.Path.StartsWithSegments("/api/v1/system/health") && d.Kill.IsEngaged("public-display"))
            { await Problem(ctx, 503, "Service Unavailable", "public display is temporarily disabled").ExecuteAsync(ctx); return; }
            await next();
        });

        var api = app.MapGroup("/api/v1");
        api.MapGet("/system/health", () => Results.Json(new { status = "ok" }, Json));

        api.MapGet("/system/status", (HttpContext ctx) =>
        {
            var now = clock();
            var feeds = d.Polls.All().Select(p => new { feed = p.Feed, last_success_utc = p.LastSuccessUtc, last_attempt_utc = p.LastAttemptUtc, last_status = p.LastStatus,
                consecutive_failures = p.ConsecutiveFailures, last_error = p.LastError }).ToList();
            return Results.Json(Envelope(ctx, opt, d, now, new
            {
                feeds,
                kill_switches = new { ingest = d.Kill.IsEngaged("ingest"), public_display = d.Kill.IsEngaged("public-display") },
                download_budget = d.Budget is null ? null : new { used_bytes = d.Budget.Used, cap_bytes = d.Budget.CapBytes },
            }, null), Json);
        });

        api.MapGet("/products", (HttpContext ctx) =>
            Results.Json(Envelope(ctx, opt, d, clock(), d.Catalog.Formats.Select(f => new
            {
                id = f.Id, title = f.Title, info_kind = f.InfoKind, info_kind_version = f.InfoKindVersion, body_namespace = f.BodyNamespace,
                data_type_code = f.DataTypeCode, series_rule = f.SeriesRuleId, lifecycle = f.Lifecycle, enabled = d.Catalog.IsEnabled(f.Id),
            }).ToList(), null), Json));

        api.MapGet("/documents", (HttpContext ctx) =>
        {
            var q = ctx.Request.Query;
            if (!TryTime(q["since"], out var since)) return Problem(ctx, 400, "Bad Request", "since must be ISO 8601 with offset");
            if (!TryTime(q["until"], out var until)) return Problem(ctx, 400, "Bad Request", "until must be ISO 8601 with offset");
            int limit = 50; if (q.ContainsKey("limit") && !int.TryParse(q["limit"], NumberStyles.None, CultureInfo.InvariantCulture, out limit)) return Problem(ctx, 400, "Bad Request", "limit must be an integer");
            bool inc = false; if (q.ContainsKey("include_non_normal") && !bool.TryParse(q["include_non_normal"], out inc)) return Problem(ctx, 400, "Bad Request", "include_non_normal must be true or false");
            DocumentCursor? after = null;
            if (q.ContainsKey("cursor") && !TryDecode(q["cursor"].ToString(), out after)) return Problem(ctx, 400, "Bad Request", "cursor is invalid");
            var page = d.Documents.Query(new DocumentQuery(since, until, NullIfEmpty(q["title"]), NullIfEmpty(q["info_kind"]), inc, limit, after));
            var meta = new Dictionary<string, object?> { ["next_cursor"] = page.Next is null ? null : Encode(page.Next), ["limit"] = Math.Clamp(limit, 1, 500), ["include_non_normal"] = inc };
            return Results.Json(Envelope(ctx, opt, d, clock(), page.Items.Select(i => Dto(i)).ToList(), meta), Json);
        });

        api.MapGet("/documents/{sha256}", (HttpContext ctx, string sha256) =>
        {
            if (!IsSha(sha256)) return Problem(ctx, 400, "Bad Request", "sha256 must be 64 hex characters");
            var r = d.Documents.Get(sha256.ToLowerInvariant());
            return r is null ? Problem(ctx, 404, "Not Found", "no such document") : Results.Json(Envelope(ctx, opt, d, clock(), DetailDto(r, d), null), Json);
        });

        api.MapGet("/documents/{sha256}/raw", (HttpContext ctx, string sha256) =>
        {
            if (!IsSha(sha256)) return Problem(ctx, 400, "Bad Request", "sha256 must be 64 hex characters");
            sha256 = sha256.ToLowerInvariant();
            var etag = $"\"{sha256}\"";
            if (ctx.Request.Headers.IfNoneMatch.Contains(etag)) { ctx.Response.Headers.ETag = etag; return Results.StatusCode(304); }
            var bytes = d.Archive.Get(sha256);
            if (bytes is null) return Problem(ctx, 404, "Not Found", "no such document");
            ctx.Response.Headers.ETag = etag; ctx.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            ctx.Response.Headers["X-TerraSignal-Unaltered"] = "true";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            var gz = bytes.Length > 1 && bytes[0] == 0x1f && bytes[1] == 0x8b;
            return Results.Bytes(bytes, gz ? "application/gzip" : "application/xml");
        });
        return app;
    }

    // ---------- helpers ----------
    private static bool IsSha(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);
    private static string? NullIfEmpty(Microsoft.Extensions.Primitives.StringValues v) => string.IsNullOrEmpty(v.ToString()) ? null : v.ToString();
    private static bool TryTime(Microsoft.Extensions.Primitives.StringValues v, out DateTimeOffset? t)
    {
        t = null; var s = v.ToString(); if (s.Length == 0) return true;
        if (Regex_HasOffset(s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var x)) { t = x; return true; }
        return false;
    }
    private static bool Regex_HasOffset(string s) => s.EndsWith('Z') || (s.Length > 6 && (s[^6] is '+' or '-') && s[^3] == ':');
    private static string Encode(DocumentCursor c) => Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.FirstSeenUtc.UtcTicks}|{c.Sha256}")).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    private static bool TryDecode(string s, out DocumentCursor? c)
    {
        c = null;
        try
        {
            var p = s.Replace('-', '+').Replace('_', '/'); p = p.PadRight(p.Length + (4 - p.Length % 4) % 4, '=');
            var parts = Encoding.UTF8.GetString(Convert.FromBase64String(p)).Split('|');
            if (parts.Length != 2 || !long.TryParse(parts[0], out var ticks) || !IsSha(parts[1])) return false;
            c = new DocumentCursor(new DateTimeOffset(ticks, TimeSpan.Zero), parts[1]); return true;
        }
        catch (FormatException) { return false; }
    }

    private static IResult Problem(HttpContext ctx, int status, string title, string detail) =>
        Results.Json(new { type = "about:blank", title, status, detail, instance = ctx.Request.Path.Value, request_id = ctx.Items["rid"] as string }, Json, "application/problem+json", status);

    private static object Envelope(HttpContext ctx, ApiOptions opt, ApiDependencies d, DateTimeOffset now, object data, IDictionary<string, object?>? extra)
    {
        var meta = new Dictionary<string, object?>
        {
            ["request_id"] = ctx.Items["rid"] as string, ["generated_at"] = now,
            ["source_freshness"] = Freshness(opt, d, now),
            ["attribution"] = new { source = opt.SourceAttribution, processing_notice = opt.ProcessingNotice, unaltered = false },
        };
        if (extra is not null) foreach (var kv in extra) meta[kv.Key] = kv.Value;
        return new { data, meta };
    }

    /// <summary>Never "all quiet" when the source is stale: freshness is always reported and derived only from successful polls.</summary>
    private static object Freshness(ApiOptions opt, ApiDependencies d, DateTimeOffset now)
    {
        var hf = opt.HighFrequencyFeeds.Select(f => d.Polls.Get(f)).ToList();
        string state;
        if (hf.All(p => p?.LastSuccessUtc is null)) state = "unknown";
        else if (hf.All(p => p?.LastSuccessUtc is { } t && now - t <= opt.FreshWithin)) state = "fresh";
        else state = "stale";
        var last = hf.Where(p => p?.LastSuccessUtc is not null).Select(p => p!.LastSuccessUtc).DefaultIfEmpty(null).Max();
        return new { state, last_success_utc = last, fresh_within_seconds = (int)opt.FreshWithin.TotalSeconds };
    }

    private static object? Time(SourceTime? t) => t is null ? null : new { raw = t.Raw, utc = t.Utc, precision = t.Precision };

    private static object DetailDto(DocumentRecord r, ApiDependencies d)
    {
        string? payloadJson = r.PayloadJson; var diags = r.PayloadDiagnostics ?? [];
        if (payloadJson is null && r.Flags.HasFlag(IngestFlags.PayloadOmitted))
        {
            var pid = d.Catalog.Formats.FirstOrDefault(f => f.Id == r.FormatId)?.BodyParserId; var raw = d.Archive.Get(r.Sha256);
            if (pid is not null && raw is not null)
            {
                var reg = d.Bodies ?? BodyParserRegistry.Default();
                if (reg.Has(pid)) { var br = reg.Parse(pid, TerraSignal.Core.Xml.SafeXml.ParseStored(raw)); payloadJson = br.PayloadJson; diags = br.Diagnostics; }
            }
        }
        var dict = System.Text.Json.JsonSerializer.SerializeToElement(Dto(r), Json);
        var o = new Dictionary<string, object?>();
        foreach (var p in dict.EnumerateObject()) o[p.Name] = p.Value;
        o["payload"] = payloadJson is null ? null : System.Text.Json.JsonDocument.Parse(payloadJson).RootElement.Clone();
        o["payload_diagnostics"] = diags; o["payload_regenerated_on_demand"] = r.PayloadJson is null && payloadJson is not null;
        return o;
    }

    private static object Dto(DocumentRecord r)
    {
        var h = r.Header;
        return new
        {
            sha256 = r.Sha256, byte_length = r.ByteLength, first_seen_utc = r.FirstSeenUtc, source_url = r.FirstUrl, feed = r.FirstFeed,
            parse_status = r.ParseStatus, parse_error = r.ParseError, route_outcome = r.RouteOutcome, format_id = r.FormatId,
            control_status = h?.Status, control_title = h?.ControlTitle, info_kind = h?.InfoKind, info_kind_version = h?.InfoKindVersion,
            info_type_source = h?.InfoType, info_type_normalized = h is null ? null : (InfoTypeNormalized?)SeriesEngine.Normalize(h.InfoType),
            serial = h?.SerialText, event_ids = h?.EventIds, editorial_office = h?.EditorialOffice, publishing_offices = h?.PublishingOffices,
            times = h is null ? null : new
            {
                control_datetime = Time(h.ControlDateTime), report_datetime = Time(h.ReportDateTime), target_datetime = Time(h.TargetDateTime),
                target_dt_dubious = h.TargetDtDubious, target_duration = h.TargetDuration, valid_datetime = Time(h.ValidDateTime),
            },
            series = r.SeriesId is null ? null : new { id = r.SeriesId, confidence = r.SeriesConfidence, state = r.SeriesState, derived = true },
            live = new { eligible = r.LiveEligible, may_notify = r.MayNotify }, has_payload = r.PayloadJson is not null || r.Flags.HasFlag(IngestFlags.PayloadOmitted),
            flags = r.Flags.ToString().Split(", ", StringSplitOptions.RemoveEmptyEntries).Where(f => f != "None").ToArray(),
        };
    }
}
