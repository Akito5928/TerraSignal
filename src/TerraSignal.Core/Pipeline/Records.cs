using TerraSignal.Core.Archive;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Series;

namespace TerraSignal.Core.Pipeline;

public enum ParseStatus { Success, ParseFailed, ResourceLimitExceeded, BodyParseFailed }

/// <summary>One downloaded response, exactly as received (bytes may be gzip; they are archived untouched).</summary>
public sealed record IncomingDocument(string Url, string Feed, string EntryId, DateTimeOffset RetrievedAtUtc, int HttpStatus,
    string? ContentType, string? ContentEncoding, byte[] Bytes);

/// <summary>The parse/route/series result for one distinct byte sequence (identity = SHA-256).</summary>
public sealed record DocumentRecord(
    string Sha256, long ByteLength, DateTimeOffset FirstSeenUtc, string FirstUrl, string FirstFeed,
    ParseStatus ParseStatus, RoutingOutcome? RouteOutcome, string? FormatId, JmaHeader? Header,
    string? SeriesId, RuleConfidence? SeriesConfidence, SeriesState? SeriesState, IngestFlags Flags,
    bool LiveEligible, bool MayNotify, string? ParseError, long ArrivalSeq = 0,
    string? PayloadJson = null, IReadOnlyList<string>? PayloadDiagnostics = null)
{
    /// <summary>Normal-status messages only; everything else (訓練, 試験, unknown, unparsed) is hidden from default results.</summary>
    public bool IsNormalStatus => Header?.Status == "通常";
}

public sealed record DocumentCursor(DateTimeOffset FirstSeenUtc, string Sha256);
public sealed record DocumentQuery(DateTimeOffset? Since = null, DateTimeOffset? Until = null, string? Title = null, string? InfoKind = null,
    bool IncludeNonNormal = false, int Limit = 50, DocumentCursor? After = null);
public sealed record DocumentPage(IReadOnlyList<DocumentRecord> Items, DocumentCursor? Next);

public sealed record PollState(string Feed, string? ETag, string? LastModified, DateTimeOffset? LastAttemptUtc,
    DateTimeOffset? LastSuccessUtc, int? LastStatus, int ConsecutiveFailures, string? LastError);

public interface IDocumentStore
{
    DocumentRecord? Get(string sha256);
    /// <summary>Insert-only: an existing sha256 is never overwritten (originals and first results are immutable).</summary>
    DocumentRecord Save(DocumentRecord record);
    void AddObservation(Observation observation, long byteLength);
    bool UrlSeen(string url);
    DocumentPage Query(DocumentQuery query);
    /// <summary>All parsed documents in arrival order, for rebuilding in-memory series state after a restart.</summary>
    IReadOnlyList<DocumentRecord> ReplayOrder();
}

public interface IPollStateStore
{
    PollState? Get(string feed);
    void Save(PollState state);
    IReadOnlyList<PollState> All();
}

public interface IKillSwitch { bool IsEngaged(string name); }
public sealed class NeverEngaged : IKillSwitch { public bool IsEngaged(string name) => false; }
