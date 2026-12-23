using System.Reflection;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;

namespace TerraSignal.Infrastructure.Postgres;

/// <summary>Applies embedded db/migrations/*.sql in name order, once each, each in its own transaction.</summary>
public static class Migrator
{
    public static IReadOnlyList<string> Apply(NpgsqlDataSource ds)
    {
        using (var c = ds.CreateCommand("CREATE TABLE IF NOT EXISTS schema_migrations (name text PRIMARY KEY, applied_at timestamptz NOT NULL DEFAULT now())"))
            c.ExecuteNonQuery();
        var asm = typeof(Migrator).Assembly;
        var applied = new List<string>();
        foreach (var res in asm.GetManifestResourceNames().Where(n => n.StartsWith("migrations/", StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            var name = res["migrations/".Length..];
            using (var chk = ds.CreateCommand("SELECT 1 FROM schema_migrations WHERE name = $1"))
            {
                chk.Parameters.AddWithValue(name);
                if (chk.ExecuteScalar() is not null) continue;
            }
            string sql;
            using (var s = asm.GetManifestResourceStream(res)!) using (var r = new StreamReader(s)) sql = r.ReadToEnd();
            using var conn = ds.OpenConnection(); using var tx = conn.BeginTransaction();
            using (var cmd = new NpgsqlCommand(sql, conn, tx)) cmd.ExecuteNonQuery();
            using (var rec = new NpgsqlCommand("INSERT INTO schema_migrations (name) VALUES ($1)", conn, tx)) { rec.Parameters.AddWithValue(name); rec.ExecuteNonQuery(); }
            tx.Commit(); applied.Add(name);
        }
        return applied;
    }
}

public sealed class PostgresDocumentStore(NpgsqlDataSource ds) : IDocumentStore
{
    private static readonly JsonSerializerOptions J = new() { PropertyNameCaseInsensitive = true };
    private const string Cols = @"sha256, doc.parse_status, doc.route_outcome, doc.format_id, doc.header, doc.series_id, doc.series_confidence, doc.series_state, doc.ingest_flags,
        doc.live_eligible, doc.may_notify, doc.parse_error, doc.first_seen_utc, doc.arrival_seq, d.byte_length, d.first_url, d.first_feed, doc.payload, doc.payload_diagnostics";
    private const string From = "documents doc JOIN raw_documents d USING (sha256)";

    private static DocumentRecord Read(NpgsqlDataReader r)
    {
        T? Enm<T>(int i) where T : struct, Enum => r.IsDBNull(i) ? null : Enum.Parse<T>(r.GetString(i));
        var header = r.IsDBNull(4) ? null : JsonSerializer.Deserialize<JmaHeader>(r.GetString(4), J);
        return new DocumentRecord(r.GetString(0).Trim(), r.GetInt64(14), r.GetFieldValue<DateTimeOffset>(12), r.GetString(15), r.GetString(16),
            Enum.Parse<ParseStatus>(r.GetString(1)), Enm<RoutingOutcome>(2), r.IsDBNull(3) ? null : r.GetString(3), header,
            r.IsDBNull(5) ? null : r.GetString(5), Enm<RuleConfidence>(6), Enm<SeriesState>(7), (IngestFlags)r.GetInt32(8),
            r.GetBoolean(9), r.GetBoolean(10), r.IsDBNull(11) ? null : r.GetString(11), r.GetInt64(13),
            r.IsDBNull(17) ? null : r.GetString(17), r.GetFieldValue<string[]>(18));
    }

    public DocumentRecord? Get(string sha256)
    {
        using var c = ds.CreateCommand($"SELECT {Cols} FROM {From} WHERE sha256 = $1");
        c.Parameters.AddWithValue(sha256);
        using var r = c.ExecuteReader();
        return r.Read() ? Read(r) : null;
    }

    public DocumentRecord Save(DocumentRecord rec)
    {
        var h = rec.Header;
        using var conn = ds.OpenConnection(); using var tx = conn.BeginTransaction();
        using (var raw = new NpgsqlCommand("INSERT INTO raw_documents (sha256, byte_length, first_seen_utc, first_url, first_feed) VALUES ($1,$2,$3,$4,$5) ON CONFLICT (sha256) DO NOTHING", conn, tx))
        {
            raw.Parameters.AddWithValue(rec.Sha256); raw.Parameters.AddWithValue(rec.ByteLength); raw.Parameters.AddWithValue(rec.FirstSeenUtc.ToUniversalTime());
            raw.Parameters.AddWithValue(rec.FirstUrl); raw.Parameters.AddWithValue(rec.FirstFeed); raw.ExecuteNonQuery();
        }
        using (var ins = new NpgsqlCommand(@"INSERT INTO documents (sha256, parse_status, route_outcome, format_id, control_status, control_title, info_kind, info_kind_version,
                info_type_source, serial_text, event_ids, editorial_office, control_datetime_raw, control_datetime_utc, report_datetime_raw, report_datetime_utc, header,
                series_id, series_confidence, series_state, ingest_flags, live_eligible, may_notify, parse_error, first_seen_utc, payload, payload_diagnostics)
              VALUES ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12,$13,$14,$15,$16,$17,$18,$19,$20,$21,$22,$23,$24,$25,$26,$27) ON CONFLICT (sha256) DO NOTHING", conn, tx))
        {
            object N(object? v) => v ?? DBNull.Value;
            ins.Parameters.AddWithValue(rec.Sha256); ins.Parameters.AddWithValue(rec.ParseStatus.ToString());
            ins.Parameters.AddWithValue(N(rec.RouteOutcome?.ToString())); ins.Parameters.AddWithValue(N(rec.FormatId));
            ins.Parameters.AddWithValue(N(h?.Status)); ins.Parameters.AddWithValue(N(h?.ControlTitle)); ins.Parameters.AddWithValue(N(h?.InfoKind)); ins.Parameters.AddWithValue(N(h?.InfoKindVersion));
            ins.Parameters.AddWithValue(N(h?.InfoType)); ins.Parameters.AddWithValue(N(h?.SerialText)); ins.Parameters.AddWithValue((h?.EventIds ?? []).ToArray());
            ins.Parameters.AddWithValue(N(h?.EditorialOffice)); ins.Parameters.AddWithValue(N(h?.ControlDateTime?.Raw));
            ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = N(h?.ControlDateTime?.Utc?.ToUniversalTime()) });
            ins.Parameters.AddWithValue(N(h?.ReportDateTime?.Raw));
            ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.TimestampTz, Value = N(h?.ReportDateTime?.Utc?.ToUniversalTime()) });
            ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = h is null ? DBNull.Value : JsonSerializer.Serialize(h) });
            ins.Parameters.AddWithValue(N(rec.SeriesId)); ins.Parameters.AddWithValue(N(rec.SeriesConfidence?.ToString())); ins.Parameters.AddWithValue(N(rec.SeriesState?.ToString()));
            ins.Parameters.AddWithValue((int)rec.Flags); ins.Parameters.AddWithValue(rec.LiveEligible); ins.Parameters.AddWithValue(rec.MayNotify);
            ins.Parameters.AddWithValue(N(rec.ParseError)); ins.Parameters.AddWithValue(rec.FirstSeenUtc.ToUniversalTime());
            ins.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = rec.PayloadJson is null ? DBNull.Value : rec.PayloadJson });
            ins.Parameters.AddWithValue((rec.PayloadDiagnostics ?? []).ToArray());
            ins.ExecuteNonQuery();
        }
        tx.Commit();
        return Get(rec.Sha256)!;                                       // first writer wins; later calls return the stored original
    }

    public void AddObservation(Observation o, long byteLength)
    {
        using var conn = ds.OpenConnection(); using var tx = conn.BeginTransaction();
        using (var raw = new NpgsqlCommand("INSERT INTO raw_documents (sha256, byte_length, first_seen_utc, first_url, first_feed) VALUES ($1,$2,$3,$4,$5) ON CONFLICT (sha256) DO NOTHING", conn, tx))
        {
            raw.Parameters.AddWithValue(o.Sha256); raw.Parameters.AddWithValue(byteLength); raw.Parameters.AddWithValue(o.ObservedAtUtc.ToUniversalTime());
            raw.Parameters.AddWithValue(o.Url); raw.Parameters.AddWithValue(o.Feed); raw.ExecuteNonQuery();
        }
        using (var ins = new NpgsqlCommand("INSERT INTO document_observations (sha256, observed_at_utc, feed, entry_id, url, http_status, content_type, content_encoding) VALUES ($1,$2,$3,$4,$5,$6,$7,$8)", conn, tx))
        {
            ins.Parameters.AddWithValue(o.Sha256); ins.Parameters.AddWithValue(o.ObservedAtUtc.ToUniversalTime()); ins.Parameters.AddWithValue(o.Feed);
            ins.Parameters.AddWithValue(o.EntryId ?? ""); ins.Parameters.AddWithValue(o.Url); ins.Parameters.AddWithValue(o.HttpStatus);
            ins.Parameters.AddWithValue((object?)o.ContentType ?? DBNull.Value); ins.Parameters.AddWithValue((object?)o.ContentEncoding ?? DBNull.Value); ins.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public bool UrlSeen(string url)
    {
        using var c = ds.CreateCommand("SELECT 1 FROM document_observations WHERE url = $1 LIMIT 1");
        c.Parameters.AddWithValue(url); return c.ExecuteScalar() is not null;
    }

    public IReadOnlyList<DocumentRecord> ReplayOrder()
    {
        using var c = ds.CreateCommand($"SELECT {Cols} FROM {From} WHERE doc.header IS NOT NULL ORDER BY doc.arrival_seq");
        using var r = c.ExecuteReader(); var list = new List<DocumentRecord>();
        while (r.Read()) list.Add(Read(r));
        return list;
    }

    public DocumentPage Query(DocumentQuery q)
    {
        var where = new List<string>(); var cmd = ds.CreateCommand(""); int n = 0;
        string P(object v) { cmd.Parameters.AddWithValue(v); return "$" + (++n); }
        if (!q.IncludeNonNormal) where.Add("doc.control_status = '通常'");
        if (q.Since is { } s) where.Add($"doc.first_seen_utc >= {P(s.ToUniversalTime())}");
        if (q.Until is { } u) where.Add($"doc.first_seen_utc < {P(u.ToUniversalTime())}");
        if (q.Title is { } t) where.Add($"doc.control_title = {P(t)}");
        if (q.InfoKind is { } k) where.Add($"doc.info_kind = {P(k)}");
        if (q.After is { } a)
        {
            var ts = P(a.FirstSeenUtc.ToUniversalTime()); var sh = P(a.Sha256);
            where.Add($"(doc.first_seen_utc < {ts} OR (doc.first_seen_utc = {ts} AND doc.sha256 > {sh}))");
        }
        var limit = Math.Clamp(q.Limit, 1, 500);
        cmd.CommandText = $"SELECT {Cols} FROM {From} {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")} ORDER BY doc.first_seen_utc DESC, doc.sha256 ASC LIMIT {limit + 1}";
        using (cmd)
        {
            using var r = cmd.ExecuteReader(); var items = new List<DocumentRecord>();
            while (r.Read()) items.Add(Read(r));
            var next = items.Count > limit ? new DocumentCursor(items[limit - 1].FirstSeenUtc, items[limit - 1].Sha256) : null;
            return new(items.Take(limit).ToList(), next);
        }
    }
}

public sealed class PostgresPollStateStore(NpgsqlDataSource ds) : IPollStateStore
{
    private const string Sel = "SELECT feed, etag, last_modified, last_attempt_utc, last_success_utc, last_status, consecutive_failures, last_error FROM poll_state";
    private static PollState Read(NpgsqlDataReader r) => new(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
        r.IsDBNull(3) ? null : r.GetFieldValue<DateTimeOffset>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateTimeOffset>(4),
        r.IsDBNull(5) ? null : r.GetInt32(5), r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7));
    public PollState? Get(string feed)
    {
        using var c = ds.CreateCommand(Sel + " WHERE feed = $1"); c.Parameters.AddWithValue(feed);
        using var r = c.ExecuteReader(); return r.Read() ? Read(r) : null;
    }
    public IReadOnlyList<PollState> All()
    {
        using var c = ds.CreateCommand(Sel + " ORDER BY feed"); using var r = c.ExecuteReader(); var l = new List<PollState>();
        while (r.Read()) l.Add(Read(r)); return l;
    }
    public void Save(PollState s)
    {
        using var c = ds.CreateCommand(@"INSERT INTO poll_state (feed, etag, last_modified, last_attempt_utc, last_success_utc, last_status, consecutive_failures, last_error)
            VALUES ($1,$2,$3,$4,$5,$6,$7,$8) ON CONFLICT (feed) DO UPDATE SET etag = EXCLUDED.etag, last_modified = EXCLUDED.last_modified,
            last_attempt_utc = EXCLUDED.last_attempt_utc, last_success_utc = EXCLUDED.last_success_utc, last_status = EXCLUDED.last_status,
            consecutive_failures = EXCLUDED.consecutive_failures, last_error = EXCLUDED.last_error");
        object N(object? v) => v ?? DBNull.Value;
        c.Parameters.AddWithValue(s.Feed); c.Parameters.AddWithValue(N(s.ETag)); c.Parameters.AddWithValue(N(s.LastModified));
        c.Parameters.AddWithValue(N(s.LastAttemptUtc?.ToUniversalTime())); c.Parameters.AddWithValue(N(s.LastSuccessUtc?.ToUniversalTime()));
        c.Parameters.AddWithValue(N(s.LastStatus)); c.Parameters.AddWithValue(s.ConsecutiveFailures); c.Parameters.AddWithValue(N(s.LastError));
        c.ExecuteNonQuery();
    }
}

/// <summary>ONE row-sum per UTC day across every host: the IP-level counter survives restarts and is shared by every process using the database.</summary>
public sealed class PostgresBudgetStore(NpgsqlDataSource ds) : IBudgetStore
{
    public long Used(DateOnly day)
    {
        using var c = ds.CreateCommand("SELECT COALESCE(SUM(bytes), 0) FROM download_budget WHERE day = $1");
        c.Parameters.AddWithValue(day); return Convert.ToInt64(c.ExecuteScalar());
    }
    public void Add(DateOnly day, string host, long bytes)
    {
        using var c = ds.CreateCommand("INSERT INTO download_budget (day, host, bytes) VALUES ($1,$2,$3) ON CONFLICT (day, host) DO UPDATE SET bytes = download_budget.bytes + EXCLUDED.bytes");
        c.Parameters.AddWithValue(day); c.Parameters.AddWithValue(host); c.Parameters.AddWithValue(bytes); c.ExecuteNonQuery();
    }
}

/// <summary>Reads kill_switch rows (cached 2 s so per-request checks stay cheap). Unknown switch names count as not engaged.</summary>
public sealed class PostgresKillSwitch(NpgsqlDataSource ds, Func<DateTimeOffset>? clock = null) : IKillSwitch
{
    private readonly Func<DateTimeOffset> _now = clock ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, (bool on, DateTimeOffset at)> _cache = new(); private readonly object _l = new();
    public bool IsEngaged(string name)
    {
        lock (_l)
        {
            if (_cache.TryGetValue(name, out var c) && _now() - c.at < TimeSpan.FromSeconds(2)) return c.on;
            using var cmd = ds.CreateCommand("SELECT enabled FROM kill_switch WHERE name = $1"); cmd.Parameters.AddWithValue(name);
            var on = cmd.ExecuteScalar() is true; _cache[name] = (on, _now()); return on;
        }
    }
    public void Set(string name, bool enabled, string? reason, string actor)
    {
        using var c = ds.CreateCommand("INSERT INTO kill_switch (name, enabled, reason, updated_utc) VALUES ($1,$2,$3,now()) ON CONFLICT (name) DO UPDATE SET enabled = EXCLUDED.enabled, reason = EXCLUDED.reason, updated_utc = now()");
        c.Parameters.AddWithValue(name); c.Parameters.AddWithValue(enabled); c.Parameters.AddWithValue((object?)reason ?? DBNull.Value); c.ExecuteNonQuery();
        using var a = ds.CreateCommand("INSERT INTO audit_log (actor, action, detail) VALUES ($1,$2,$3)");
        a.Parameters.AddWithValue(actor); a.Parameters.AddWithValue("kill_switch"); a.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = JsonSerializer.Serialize(new { name, enabled, reason }) });
        a.ExecuteNonQuery(); lock (_l) _cache.Remove(name);
    }
}

public static class PostgresCatalog
{
    public static ProductCatalog Load(NpgsqlDataSource ds)
    {
        var cat = new ProductCatalog();
        using (var c = ds.CreateCommand("SELECT id, title, info_kind, info_kind_version, body_namespace, data_type_code, series_rule_id, lifecycle, enabled, body_parser_id FROM product_formats ORDER BY id"))
        using (var r = c.ExecuteReader())
            while (r.Read())
            {
                cat.Add(new ProductFormat(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetString(5), r.GetString(6), Enum.Parse<ProductLifecycle>(r.GetString(7)), null, r.IsDBNull(9) ? null : r.GetString(9)));
                if (r.GetBoolean(8)) cat.Enable(r.GetString(0));
            }
        using (var c = ds.CreateCommand("SELECT variant_title, canonical_title FROM product_format_aliases"))
        using (var r = c.ExecuteReader())
            while (r.Read()) cat.AddAlias(r.GetString(0), r.GetString(1));
        return cat;
    }

    /// <summary>Inserts formats that do not exist yet (never overwrites, never enables). Returns the number inserted.</summary>
    public static int Import(NpgsqlDataSource ds, ProductCatalog cat)
    {
        int n = 0;
        foreach (var f in cat.Formats)
        {
            using var c = ds.CreateCommand(@"INSERT INTO product_formats (id, title, info_kind, info_kind_version, body_namespace, data_type_code, series_rule_id, lifecycle, enabled, body_parser_id)
                VALUES ($1,$2,$3,$4,$5,$6,$7,$8,false,$9) ON CONFLICT DO NOTHING");
            c.Parameters.AddWithValue(f.Id); c.Parameters.AddWithValue(f.Title); c.Parameters.AddWithValue(f.InfoKind); c.Parameters.AddWithValue(f.InfoKindVersion);
            c.Parameters.AddWithValue((object?)f.BodyNamespace ?? DBNull.Value); c.Parameters.AddWithValue((object?)f.DataTypeCode ?? DBNull.Value);
            c.Parameters.AddWithValue(f.SeriesRuleId); c.Parameters.AddWithValue(f.Lifecycle.ToString()); c.Parameters.AddWithValue((object?)f.BodyParserId ?? DBNull.Value); n += c.ExecuteNonQuery();
        }
        return n;
    }
}
