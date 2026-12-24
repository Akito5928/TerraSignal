using System.IO.Compression;
using System.Xml;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Bodies;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Safety;
using TerraSignal.Core.Series;
using TerraSignal.Core.Xml;

namespace TerraSignal.Core.Pipeline;

public sealed record PipelineResult(DocumentRecord Record, DedupClass Dedup, bool WasNew);

/// <summary>
/// archive (original bytes, immutable) -> observe -> parse (safe) -> route (catalog) -> series -> eligibility -> store.
/// Never throws for bad input: failures become a stored record with a status, so ingestion is never blocked by a parser problem.
/// Single writer: calls are serialized.
/// </summary>
public sealed class IngestPipeline(IRawArchive archive, ObservationLog? log, IDocumentStore store, ProductCatalog catalog,
    SeriesEngine series, XmlLimits? limits = null, BodyParserRegistry? bodies = null, long maxStoredPayloadBytes = 1L << 20)
{
    private readonly object _gate = new();
    private readonly XmlLimits _limits = limits ?? XmlLimits.ProvisionalDefaults;
    private readonly DedupIndex _dedup = new();
    private readonly BodyParserRegistry _bodies = bodies ?? BodyParserRegistry.Default();

    /// <summary>Rebuild in-memory series state from stored documents (restart safety; deterministic replay).</summary>
    public int Rebuild()
    {
        lock (_gate)
        {
            int n = 0;
            foreach (var d in store.ReplayOrder())
            {
                var fmt = d.FormatId is null ? null : catalog.Formats.FirstOrDefault(f => f.Id == d.FormatId);
                series.Ingest(d.Sha256, d.Header!, fmt); n++;
            }
            return n;
        }
    }

    public PipelineResult Process(IncomingDocument doc)
    {
        lock (_gate)
        {
            var put = archive.Put(doc.Bytes);
            var cls = _dedup.Classify(doc.Url, put.Sha256);
            var obs = new Observation(doc.RetrievedAtUtc, doc.Feed, doc.EntryId, doc.Url, put.Sha256, doc.HttpStatus, doc.ContentType, doc.ContentEncoding);
            log?.Append(obs);
            store.AddObservation(obs, doc.Bytes.LongLength);
            var existing = store.Get(put.Sha256);
            if (existing is not null) return new(existing, cls == DedupClass.NewDocument ? DedupClass.SameBytesDifferentUrl : cls, false);
            var rec = Analyse(put.Sha256, doc);
            return new(store.Save(rec), cls, true);
        }
    }

    private DocumentRecord Analyse(string sha, IncomingDocument d)
    {
        DocumentRecord Fail(ParseStatus st, string why) => new(sha, d.Bytes.LongLength, d.RetrievedAtUtc, d.Url, d.Feed, st, null, null, null,
            null, null, null, IngestFlags.None, false, false, why);
        byte[] xml = d.Bytes;
        try
        {
            if (xml.Length > 1 && xml[0] == 0x1f && xml[1] == 0x8b) xml = Gunzip(xml, _limits.MaxBytes);
            var parsed = SafeXml.Parse(xml, _limits);
            var hr = JmaHeaderParser.Parse(parsed);
            if (hr.Header is null) return Fail(ParseStatus.ParseFailed, hr.Error ?? "header not found");
            var h = hr.Header;
            var route = catalog.Resolve(h);
            var outcome = series.Ingest(sha, h, route.Format);
            bool omitted = false; string? payload = null; IReadOnlyList<string>? pdiag = null; var status = ParseStatus.Success; string? perr = null;
            if (route.Format?.BodyParserId is { } pid && _bodies.Has(pid))
            {
                try
                {
                    var br = _bodies.Parse(pid, parsed); payload = br.PayloadJson; pdiag = br.Diagnostics;
                    // large payloads are not stored: the raw original is immutable and parsing is deterministic, so the API regenerates them on request
                    if (System.Text.Encoding.UTF8.GetByteCount(payload) > maxStoredPayloadBytes) { payload = null; omitted = true; }
                }
                catch (Exception e) when (e is FormatException or InvalidOperationException or NullReferenceException or ArgumentException)
                { status = ParseStatus.BodyParseFailed; perr = "body: " + e.Message; }
            }
            var elig = LiveEligibility.Evaluate(h, route, parseComplete: status == ParseStatus.Success, outcome.Confidence);
            return new(sha, d.Bytes.LongLength, d.RetrievedAtUtc, d.Url, d.Feed, status, route.Outcome, route.Format?.Id, h,
                outcome.SeriesId, outcome.Confidence, outcome.State, omitted ? outcome.Flags | IngestFlags.PayloadOmitted : outcome.Flags, elig.ShowLive, elig.MayNotify, perr, 0, payload, pdiag);
        }
        catch (XmlLimitException e) { return Fail(ParseStatus.ResourceLimitExceeded, e.Message); }
        catch (InvalidDataException e) { return Fail(ParseStatus.ParseFailed, "gzip: " + e.Message); }
        catch (XmlException e) { return Fail(ParseStatus.ParseFailed, e.Message); }
    }

    private static byte[] Gunzip(byte[] data, long max)
    {
        using var gz = new GZipStream(new MemoryStream(data), CompressionMode.Decompress);
        using var ms = new MemoryStream(); var buf = new byte[81920]; int n;
        while ((n = gz.Read(buf, 0, buf.Length)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > max) throw new XmlLimitException($"decompressed size exceeds {max}");
        }
        return ms.ToArray();
    }
}
