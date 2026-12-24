using System.Security.Cryptography;
using System.Text;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;

namespace TerraSignal.Core.Series;

public enum RuleConfidence { Documented, Provisional, Unresolved }
public enum InfoTypeNormalized { Issued, Corrected, Cancelled, Delayed, Unknown }
public enum SeriesState { Active, Corrected, Cancelled, DelayedUnresolved, Unresolved }
public enum LinkResolution { NotApplicable, Resolved, Unresolved }

[Flags]
public enum IngestFlags
{
    None = 0, OrderingAmbiguous = 1, NonNormalStatus = 2, UnknownStatus = 4, UnknownInfoType = 8,
    SeriesMerged = 16, EventIdListMultiple = 32, MissingControlDateTime = 64, OutOfOrderArrival = 128, PayloadOmitted = 256,
}

public sealed record IngestOutcome(string SeriesId, RuleConfidence Confidence, InfoTypeNormalized InfoType, SeriesState State,
    string? LinkedDocumentId, LinkResolution Link, IngestFlags Flags, IReadOnlyList<string> Notes);

/// <summary>
/// Series identity and lifecycle. Rules are per product format (SERIES_AND_LIFECYCLE_SPEC):
///  - "generic": Title+EditorialOffice+Status(+EventID)   (JMA FAQ; Documented only when the catalog says so)
///  - "quake-tsunami": Title+Status+EventID list, EditorialOffice excluded; overlapping EventID lists join one series
///  - anything else: Unresolved -> every document is its own series (nothing is merged on a guess).
/// Ordering is by Control/DateTime and the state is RECOMPUTED from the sorted history, so arrival order never matters.
/// Serial is never used. "Release" is deliberately not modelled here (U-06: needs per-product body mappings).
/// </summary>
public sealed class SeriesEngine
{
    private sealed record Entry(string DocumentId, DateTimeOffset? Utc, string Raw, InfoTypeNormalized Type, int Arrival);
    private sealed class Series { public string Id = ""; public List<Entry> Entries = []; public string? MergedInto; public List<string> MergedFrom = []; }

    private readonly Dictionary<string, Series> _series = new();
    private readonly Dictionary<string, string> _generic = new();                    // key -> series id
    private readonly Dictionary<(string scope, string eventId), string> _overlap = new();
    private readonly Dictionary<string, IngestOutcome> _done = new();
    private int _arrival, _next;

    public const string RuleGeneric = "generic", RuleGenericProvisional = "generic-provisional", RuleQuakeTsunami = "quake-tsunami",
        RuleGenericReportTime = "generic-reporttime";

    public static InfoTypeNormalized Normalize(string infoType) => infoType switch
    {
        "発表" => InfoTypeNormalized.Issued, "訂正" => InfoTypeNormalized.Corrected, "取消" => InfoTypeNormalized.Cancelled,
        "遅延" => InfoTypeNormalized.Delayed, _ => InfoTypeNormalized.Unknown,
    };

    /// <summary>Follows merge aliases so old series ids stay valid after a merge.</summary>
    public string Canonical(string seriesId) { while (_series.TryGetValue(seriesId, out var s) && s.MergedInto is not null) seriesId = s.MergedInto; return seriesId; }
    public IReadOnlyList<string> MergedFrom(string seriesId) => _series[Canonical(seriesId)].MergedFrom;
    public IReadOnlyList<string> DocumentIds(string seriesId) => _series[Canonical(seriesId)].Entries.Select(e => e.DocumentId).ToList();

    public IngestOutcome Ingest(string documentId, JmaHeader h, ProductFormat? format)
    {
        if (_done.TryGetValue(documentId, out var prior)) return prior;                // idempotent
        var notes = new List<string>(); var flags = IngestFlags.None;
        if (!JmaHeaderParser.KnownStatus.Contains(h.Status)) flags |= IngestFlags.UnknownStatus;
        else if (h.Status != "通常") flags |= IngestFlags.NonNormalStatus;
        var type = Normalize(h.InfoType);
        if (type == InfoTypeNormalized.Unknown) flags |= IngestFlags.UnknownInfoType;
        if (h.EventIds.Count > 1) flags |= IngestFlags.EventIdListMultiple;
        var rule = format?.SeriesRuleId ?? RuleGenericProvisional;
        // Order by Head/ReportDateTime where the product documentation defines the "previous message" that way (R06 warnings), else Control/DateTime.
        var orderTime = rule == RuleGenericReportTime ? (h.ReportDateTime ?? h.ControlDateTime) : h.ControlDateTime;
        if (orderTime?.Utc is null) flags |= IngestFlags.MissingControlDateTime;
        string seriesId; RuleConfidence conf;
        switch (rule)
        {
            case RuleGeneric: case RuleGenericProvisional: case RuleGenericReportTime:
            {
                conf = rule == RuleGenericProvisional ? RuleConfidence.Provisional : RuleConfidence.Documented;
                // R06 warnings: previous message = same Title + Status + EditorialOffice (EventID is not part of the key)
                var key = rule == RuleGenericReportTime ? $"{h.ControlTitle}|{h.EditorialOffice}|{h.Status}" : $"{h.ControlTitle}|{h.EditorialOffice}|{h.Status}|{string.Join(' ', h.EventIds)}";
                if (!_generic.TryGetValue(key, out seriesId!)) _generic[key] = seriesId = NewSeries();
                break;
            }
            case RuleQuakeTsunami:
            {
                conf = RuleConfidence.Provisional;                                     // list handling unverified (U-10/U-13)
                var scope = h.ControlTitle + "|" + h.Status;
                (seriesId, var merged) = JoinOverlap(scope, h.EventIds);
                if (merged) { flags |= IngestFlags.SeriesMerged; notes.Add("EventID list bridged previously separate series; they were merged (aliases kept)"); }
                break;
            }
            default:
                conf = RuleConfidence.Unresolved; seriesId = NewSeries(); notes.Add($"series rule '{rule}' is not defined; document kept as its own series");
                break;
        }
        var s = _series[Canonical(seriesId)];
        s.Entries.Add(new Entry(documentId, orderTime?.Utc, orderTime?.Raw ?? "", type, ++_arrival));
        var (state, link, linked, ordFlags, ordNotes) = Recompute(s, documentId);
        flags |= ordFlags; notes.AddRange(ordNotes);
        var outcome = new IngestOutcome(s.Id, conf, type, state, linked, link, flags, notes);
        _done[documentId] = outcome;
        return outcome;
    }

    public SeriesState CurrentState(string seriesId) => Recompute(_series[Canonical(seriesId)], null).state;

    private string NewSeries() { var id = $"S-{++_next:D6}"; _series[id] = new Series { Id = id }; return id; }

    private (string id, bool merged) JoinOverlap(string scope, IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return (NewSeries(), false);                               // no EventID: cannot join anything
        var hit = ids.Select(i => _overlap.TryGetValue((scope, i), out var sid) ? Canonical(sid) : null).Where(x => x is not null).Distinct().Cast<string>().OrderBy(x => x).ToList();
        string survivor; bool merged = false;
        if (hit.Count == 0) survivor = NewSeries();
        else
        {
            survivor = hit[0];
            foreach (var other in hit.Skip(1))
            {
                var o = _series[other]; var sv = _series[survivor];
                sv.Entries.AddRange(o.Entries); o.Entries = []; o.MergedInto = survivor; sv.MergedFrom.Add(other); merged = true;
            }
        }
        foreach (var i in ids) _overlap[(scope, i)] = survivor;
        // every id of previously merged series now points at the survivor through Canonical()
        return (survivor, merged);
    }

    private static (SeriesState state, LinkResolution link, string? linked, IngestFlags flags, List<string> notes) Recompute(Series s, string? forDoc)
    {
        var sorted = s.Entries.OrderBy(e => e.Utc ?? DateTimeOffset.MaxValue).ThenBy(e => e.Arrival).ToList();
        var state = SeriesState.Unresolved; var notes = new List<string>(); var flags = IngestFlags.None;
        LinkResolution link = LinkResolution.NotApplicable; string? linked = null;
        for (int i = 0; i < sorted.Count; i++)
        {
            var e = sorted[i];
            bool amb = e.Utc is null || sorted.Where(x => x != e).Any(x => x.Utc is not null && x.Utc == e.Utc);
            if (forDoc == e.DocumentId && amb) { flags |= IngestFlags.OrderingAmbiguous; notes.Add("equal or missing Control/DateTime: order within the series is ambiguous"); }
            state = e.Type switch
            {
                InfoTypeNormalized.Issued => state == SeriesState.Cancelled ? SeriesState.Unresolved : SeriesState.Active,
                InfoTypeNormalized.Corrected => state == SeriesState.Cancelled ? SeriesState.Unresolved : SeriesState.Corrected,
                InfoTypeNormalized.Cancelled => SeriesState.Cancelled,                 // cancels the whole series (JMA FAQ)
                InfoTypeNormalized.Delayed => SeriesState.DelayedUnresolved,           // semantics undocumented (U-05)
                _ => SeriesState.Unresolved,
            };
            if (forDoc == e.DocumentId && e.Type == InfoTypeNormalized.Corrected)
            {
                // a correction corrects the last message of the series that precedes it
                if (i > 0 && !amb) { link = LinkResolution.Resolved; linked = sorted[i - 1].DocumentId; }
                else { link = LinkResolution.Unresolved; notes.Add("correction has no earlier message in the archive (or ambiguous order); link left unresolved"); }
            }
            if (forDoc == e.DocumentId && e.Arrival == sorted.Max(x => x.Arrival) && !ReferenceEquals(sorted[^1], e)) flags |= IngestFlags.OutOfOrderArrival;
        }
        return (state, link, linked, flags, notes);
    }
}
