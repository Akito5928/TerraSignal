using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using TerraSignal.Core.Catalog;

namespace TerraSignal.Core.Bodies;

/// <summary>
/// Generic typed body for JMA "MeteorologicalInfos / TimeSeriesInfo (TimeDefines + Item[Kind/Property/*Part, Area])" products:
/// 気象警報・注意報時系列情報（Ｒ０６）(VPWP50) and 早期注意情報（明後日まで）(VPFD61). Lossless for values: every element carrying a refID is kept with
/// all its attributes (type, unit, description, condition) and text, tied to its TimeDefine through RefId. Nothing is interpreted beyond what the
/// explanatory documents define; unknown shapes are reported in Diagnostics instead of being guessed.
/// </summary>
public sealed record TsTimeDefine(string Id, string DateTimeRaw, DateTimeOffset? DateTimeUtc, string Duration, string Name);
public sealed record TsValue(string Part, string? Section, string? LocalArea, string Element, string? RefId, IReadOnlyDictionary<string, string> Attributes, string Text);
public sealed record TsProperty(string Type, string? Text, IReadOnlyList<TsValue> Values);
public sealed record TsDateTime(string Type, string Raw);
public sealed record TsKind(string? Status, IReadOnlyList<TsDateTime> DateTimes, IReadOnlyList<TsProperty> Properties);
public sealed record TsItem(string AreaName, string AreaCode, IReadOnlyList<TsKind> Kinds);
public sealed record TsSeries(IReadOnlyList<TsTimeDefine> TimeDefines, IReadOnlyList<TsItem> Items);
public sealed record TsBlock(string Type, IReadOnlyList<TsSeries> Series);
public sealed record TimeSeriesBody(IReadOnlyList<TsBlock> Blocks, IReadOnlyList<string> Diagnostics);

public static class TimeSeries
{
    public const string ParserId = "meteo-timeseries";
    public static readonly IReadOnlySet<string> BlockTypes = new HashSet<string> { "量的予想時系列（市町村等）", "区域予報" };
    // Part element names seen in the official samples (8 in VPWP50 + 1 in VPFD61). Unknown parts are kept and reported.
    public static readonly IReadOnlySet<string> Parts = new HashSet<string>
    {
        "SignificancyPart", "PrecipitationPart", "SnowfallDepthPart", "WindDirectionPart", "WindSpeedPart", "HumidityPart", "TidalLevelPart", "WaveHeightPart", "PossibilityRankOfWarningPart",
    };

    public const string TitleWarningTimeSeries = "気象警報・注意報時系列情報（Ｒ０６）", TitleEarlyCaution = "早期注意情報（明後日まで）";

    /// <summary>Verified formats. Series rule: VPWP50 documentation defines the previous message as same Title+Status+EditorialOffice ordered by ReportDateTime;
    /// for VPFD61 the documentation gives no definition, so the general JMA FAQ rule applies. The legacy 警報級の可能性（明日まで）1.2_0 is named in the official
    /// documentation (value provision ended, kept for compatibility until its planned retirement) and is catalogued disabled/deprecated without a parser.</summary>
    public static IEnumerable<ProductFormat> KnownFormats()
    {
        yield return new("timeseries-warning-r06", TitleWarningTimeSeries, "気象警報・注意報時系列", "1.5_0", SeriesRuleId: Series.SeriesEngine.RuleGenericReportTime,
            Lifecycle: ProductLifecycle.Active, BodyParserId: ParserId);
        yield return new("early-caution-d2", TitleEarlyCaution, "警報級の可能性（明日まで）", "1.5_0", SeriesRuleId: Series.SeriesEngine.RuleGeneric,
            Lifecycle: ProductLifecycle.Active, BodyParserId: ParserId);
        yield return new("possibility-d1-legacy", "警報級の可能性（明日まで）", "警報級の可能性（明日まで）", "1.2_0", SeriesRuleId: Series.SeriesEngine.RuleGeneric,
            Lifecycle: ProductLifecycle.Deprecated);
    }

    private static string? Opt(XElement? e) => e?.Value.Trim();
    private static XElement? C(XElement e, string n) => e.Elements().FirstOrDefault(x => x.Name.LocalName == n);
    private static IEnumerable<XElement> Cs(XElement e, string n) => e.Elements().Where(x => x.Name.LocalName == n);

    public static TimeSeriesBody Parse(XDocument doc)
    {
        var diag = new List<string>();
        var body = C(doc.Root ?? throw new FormatException("empty document"), "Body") ?? throw new FormatException("Body element missing");
        var blocks = new List<TsBlock>();
        foreach (var mi in Cs(body, "MeteorologicalInfos"))
        {
            var type = (string?)mi.Attribute("type") ?? "";
            if (!BlockTypes.Contains(type)) diag.Add($"unknown MeteorologicalInfos type '{type}'");
            var series = new List<TsSeries>();
            foreach (var tsi in Cs(mi, "TimeSeriesInfo"))
            {
                var defs = (C(tsi, "TimeDefines") is { } tds ? Cs(tds, "TimeDefine") : []).Select(td =>
                {
                    var raw = Opt(C(td, "DateTime")) ?? "";
                    DateTimeOffset? utc = DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) && raw.Length > 19 ? d.ToUniversalTime() : null;
                    return new TsTimeDefine((string?)td.Attribute("timeId") ?? "", raw, utc, Opt(C(td, "Duration")) ?? "", Opt(C(td, "Name")) ?? "");
                }).ToList();
                if (defs.Count == 0) diag.Add("TimeSeriesInfo without TimeDefines");
                var ids = defs.Select(d => d.Id).ToHashSet();
                var items = new List<TsItem>();
                foreach (var it in Cs(tsi, "Item"))
                {
                    var area = C(it, "Area"); if (area is null) diag.Add("Item without Area");
                    var kinds = Cs(it, "Kind").Select(k => ParseKind(k, ids, diag)).ToList();
                    items.Add(new TsItem(Opt(area is null ? null : C(area, "Name")) ?? "", Opt(area is null ? null : C(area, "Code")) ?? "", kinds));
                }
                series.Add(new TsSeries(defs, items));
            }
            if (series.Count == 0) diag.Add("MeteorologicalInfos without TimeSeriesInfo");
            blocks.Add(new TsBlock(type, series));
        }
        if (blocks.Count == 0) diag.Add("Body has no MeteorologicalInfos");
        return new TimeSeriesBody(blocks, Dedupe(diag));
    }

    // identical diagnostics (one per value) would explode on large messages: keep each distinct text once with a count
    private static List<string> Dedupe(List<string> d) => d.GroupBy(x => x).Select(g => g.Count() == 1 ? g.Key : $"{g.Key} (x{g.Count()})").ToList();

    private static TsKind ParseKind(XElement k, HashSet<string> ids, List<string> diag)
    {
        var dts = Cs(k, "DateTime").Select(x => new TsDateTime((string?)x.Attribute("type") ?? "", x.Value.Trim())).ToList();
        var props = new List<TsProperty>();
        foreach (var p in Cs(k, "Property"))
        {
            var values = new List<TsValue>();
            foreach (var part in p.Elements().Where(e => e.Name.LocalName.EndsWith("Part", StringComparison.Ordinal)))
            {
                var partName = part.Name.LocalName;
                if (!Parts.Contains(partName)) diag.Add($"unknown Part '{partName}'");
                foreach (var v in part.Descendants().Where(e => e.Attribute("refID") is not null))
                {
                    var section = v.Ancestors().TakeWhile(a => a != part).LastOrDefault(); // direct child of the Part (e.g. Base)
                    var local = v.Ancestors().FirstOrDefault(a => a.Name.LocalName == "Local");
                    var attrs = v.Attributes().Where(a => !a.IsNamespaceDeclaration && a.Name.LocalName != "refID").ToDictionary(a => a.Name.LocalName, a => a.Value);
                    foreach (var child in v.Elements()) attrs["child:" + child.Name.LocalName] = child.Value.Trim();
                    var refId = (string?)v.Attribute("refID");
                    if (refId is not null && ids.Count > 0 && !ids.Contains(refId)) diag.Add($"refID '{refId}' has no TimeDefine");
                    values.Add(new TsValue(partName, section is null || section == v ? null : section.Name.LocalName, local is null ? null : Opt(C(local, "AreaName")),
                        v.Name.LocalName, refId, attrs, v.HasElements ? "" : v.Value.Trim()));
                }
            }
            props.Add(new TsProperty(Opt(C(p, "Type")) ?? "", Opt(C(p, "Text")), values));
        }
        return new TsKind(Opt(C(k, "Status")), dts, props);
    }

    private static readonly JsonSerializerOptions J = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    public static string ToJson(TimeSeriesBody b) => JsonSerializer.Serialize(b, J);
}

/// <summary>Every format verified against real samples and official documentation.</summary>
public static class KnownFormats
{
    public static IEnumerable<ProductFormat> All() => WarningR06.KnownFormats().Concat(TimeSeries.KnownFormats());
}
