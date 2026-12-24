using System.Xml.Linq;

namespace TerraSignal.Core.Bodies;

public sealed record BodyParseResult(string PayloadJson, IReadOnlyList<string> Diagnostics);

/// <summary>Product-body parsers by id. A format without a registered parser is archived, routed and shown from its header only.</summary>
public sealed class BodyParserRegistry
{
    private readonly Dictionary<string, Func<XDocument, BodyParseResult>> _p = new();
    public BodyParserRegistry Register(string id, Func<XDocument, BodyParseResult> parser) { _p[id] = parser; return this; }
    public bool Has(string id) => _p.ContainsKey(id);
    public BodyParseResult Parse(string id, XDocument doc) => _p[id](doc);

    public static BodyParserRegistry Default() => new BodyParserRegistry()
        .Register(WarningR06.ParserId, d => { var b = WarningR06.Parse(d); return new BodyParseResult(WarningR06.ToJson(b), b.Diagnostics); })
        .Register(TimeSeries.ParserId, d => { var b = TimeSeries.Parse(d); return new BodyParseResult(TimeSeries.ToJson(b), b.Diagnostics); });
}
