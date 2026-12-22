namespace TerraSignal.Core.Pipeline;

/// <summary>Reference implementation of the store contracts (tests, local runs). Production uses PostgreSQL.</summary>
public sealed class InMemoryDocumentStore : IDocumentStore
{
    private readonly object _l = new();
    private readonly Dictionary<string, DocumentRecord> _docs = new();
    private readonly HashSet<string> _urls = [];
    private readonly List<(Archive.Observation o, long len)> _obs = [];
    private long _seq;

    public DocumentRecord? Get(string sha256) { lock (_l) return _docs.GetValueOrDefault(sha256); }
    public DocumentRecord Save(DocumentRecord r)
    {
        lock (_l)
        {
            if (_docs.TryGetValue(r.Sha256, out var existing)) return existing;
            var saved = r with { ArrivalSeq = ++_seq };
            _docs[r.Sha256] = saved; return saved;
        }
    }
    public void AddObservation(Archive.Observation o, long len) { lock (_l) { _obs.Add((o, len)); _urls.Add(o.Url); } }
    public bool UrlSeen(string url) { lock (_l) return _urls.Contains(url); }
    public IReadOnlyList<DocumentRecord> ReplayOrder() { lock (_l) return _docs.Values.Where(d => d.Header is not null).OrderBy(d => d.ArrivalSeq).ToList(); }
    public int ObservationCount { get { lock (_l) return _obs.Count; } }

    public DocumentPage Query(DocumentQuery q)
    {
        lock (_l)
        {
            var items = _docs.Values.AsEnumerable();
            if (!q.IncludeNonNormal) items = items.Where(d => d.IsNormalStatus);
            if (q.Since is { } s) items = items.Where(d => d.FirstSeenUtc >= s);
            if (q.Until is { } u) items = items.Where(d => d.FirstSeenUtc < u);
            if (q.Title is { } t) items = items.Where(d => d.Header?.ControlTitle == t);
            if (q.InfoKind is { } k) items = items.Where(d => d.Header?.InfoKind == k);
            var ordered = items.OrderByDescending(d => d.FirstSeenUtc).ThenBy(d => d.Sha256, StringComparer.Ordinal);
            if (q.After is { } a) ordered = ordered.Where(d => d.FirstSeenUtc < a.FirstSeenUtc || (d.FirstSeenUtc == a.FirstSeenUtc && string.CompareOrdinal(d.Sha256, a.Sha256) > 0))
                .OrderByDescending(d => d.FirstSeenUtc).ThenBy(d => d.Sha256, StringComparer.Ordinal);
            var limit = Math.Clamp(q.Limit, 1, 500);
            var page = ordered.Take(limit + 1).ToList();
            var next = page.Count > limit ? new DocumentCursor(page[limit - 1].FirstSeenUtc, page[limit - 1].Sha256) : null;
            return new(page.Take(limit).ToList(), next);
        }
    }
}

public sealed class InMemoryPollStateStore : IPollStateStore
{
    private readonly Dictionary<string, PollState> _d = new(); private readonly object _l = new();
    public PollState? Get(string feed) { lock (_l) return _d.GetValueOrDefault(feed); }
    public void Save(PollState s) { lock (_l) _d[s.Feed] = s; }
    public IReadOnlyList<PollState> All() { lock (_l) return _d.Values.OrderBy(x => x.Feed).ToList(); }
}
