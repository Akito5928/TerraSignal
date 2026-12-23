using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using TerraSignal.Core.Catalog;

namespace TerraSignal.Core.Bodies;

/// <summary>
/// Typed body of 気象警報・注意報（Ｒ０６）（大雨/土砂/高潮/暴風/波浪/大雪/その他注意報）, InfoKindVersion 1.5_0.
/// Source of every value domain below: JMA explanatory document "気象警報・注意報（Ｒ０６）_解説資料" (Phase 0 audit, L2) and the
/// 784 official sample messages of 2025-12-17. Unknown values are kept verbatim and reported in Diagnostics; nothing is guessed.
/// </summary>
public sealed record Significancy(string Type, string Name, string Code);
public sealed record KindProperty(string Type, IReadOnlyList<Significancy> Significancies, string RawXml);
public sealed record LastKindRef(string Name, string Code);
public sealed record WarningKind(string? Name, string? Code, string Status, string? Condition, IReadOnlyList<LastKindRef> LastKinds,
    IReadOnlyList<string> AdditionNotes, IReadOnlyList<KindProperty> Properties)
{
    /// <summary>Kind/Status "解除": a kind issued in the previous message is no longer issued anywhere in the area (explanatory doc 3-2-1-1-1).</summary>
    public bool IsRelease => Status == WarningR06.StatusRelease;
    public bool IsNoWarning => Status == WarningR06.StatusNone;
}
public sealed record WarningItem(string AreaName, string AreaCode, IReadOnlyList<WarningKind> Kinds, string? ChangeStatus, string? FullStatus, string? EditingMark);
public sealed record WarningGroup(string Type, IReadOnlyList<WarningItem> Items);
public sealed record InfoRef(string Type, string Text);
public sealed record WarningR06Body(IReadOnlyList<WarningGroup> Groups, string HeadlineText, IReadOnlyList<InfoRef> Comments,
    IReadOnlyList<InfoRef> Offices, IReadOnlyList<string> Diagnostics);

public static class WarningR06
{
    public const string StatusRelease = "解除", StatusNone = "発表警報・注意報はなし";
    // Kind/Status domain: explanatory doc, "発表形態（Status）".
    public static readonly IReadOnlySet<string> KindStatus = new HashSet<string>
    {
        "発表", "継続", "特別警報から危険警報", "特別警報から警報", "特別警報から注意報", "危険警報から警報", "危険警報から注意報", "警報から注意報", StatusRelease, StatusNone,
    };
    public static readonly IReadOnlySet<string> ChangeStatus = new HashSet<string> { "警報・注意報種別に変化有", "警報・注意報種別に変化無、量的予想事項等に変化有", "変化無" };
    public static readonly IReadOnlySet<string> FullStatus = new HashSet<string> { "全域", "一部" };
    public static readonly IReadOnlySet<string> EditingMark = new HashSet<string> { "0", "1" };
    public static readonly IReadOnlySet<string> WarningTypes = new HashSet<string>
    {
        "気象警報・注意報（府県予報区等）", "気象警報・注意報（一次細分区域等）", "気象警報・注意報（市町村等をまとめた地域等）", "気象警報・注意報（市町村等）", "気象警報・注意報（高潮予報区間）",
    };
    public const string ParserId = "warning-r06";
    public static readonly string[] Titles =
    [
        "気象警報・注意報（Ｒ０６）（大雨）", "気象警報・注意報（Ｒ０６）（土砂）", "気象警報・注意報（Ｒ０６）（高潮）", "気象警報・注意報（Ｒ０６）（暴風）",
        "気象警報・注意報（Ｒ０６）（波浪）", "気象警報・注意報（Ｒ０６）（大雪）", "気象警報・注意報（Ｒ０６）（その他注意報）",
    ];

    /// <summary>The seven formats observed in the official 2025-12-17 samples (operational since 2026-05-29). Series rule: JMA defines the
    /// "previous message" as same Control/Title + Control/Status + Control/EditorialOffice, ordered by Head/ReportDateTime.</summary>
    public static IEnumerable<ProductFormat> KnownFormats() => Titles.Select((t, i) => new ProductFormat(
        $"warning-r06-{i + 1}", t, "気象警報・注意報", "1.5_0", SeriesRuleId: Series.SeriesEngine.RuleGenericReportTime,
        Lifecycle: ProductLifecycle.Active, BodyParserId: ParserId));

    private static string? Opt(XElement? e) => e is null ? null : e.Value.Trim();
    private static XElement? C(XElement e, string n) => e.Elements().FirstOrDefault(x => x.Name.LocalName == n);
    private static IEnumerable<XElement> Cs(XElement e, string n) => e.Elements().Where(x => x.Name.LocalName == n);

    public static WarningR06Body Parse(XDocument doc)
    {
        var diag = new List<string>();
        var root = doc.Root ?? throw new FormatException("empty document");
        var body = C(root, "Body") ?? throw new FormatException("Body element missing");
        var head = C(root, "Head");
        var groups = new List<WarningGroup>();
        foreach (var w in Cs(body, "Warning"))
        {
            var type = (string?)w.Attribute("type") ?? "";
            if (!WarningTypes.Contains(type)) diag.Add($"unknown Warning type '{type}'");
            var items = new List<WarningItem>();
            foreach (var it in Cs(w, "Item"))
            {
                var area = C(it, "Area");
                if (area is null) diag.Add($"Item without Area in '{type}'");
                var kinds = Cs(it, "Kind").Select(k => ParseKind(k, type, diag)).ToList();
                if (kinds.Count == 0) diag.Add($"Item without Kind in '{type}'");
                var cs = Opt(C(it, "ChangeStatus")); var fs = Opt(C(it, "FullStatus")); var em = Opt(C(it, "EditingMark"));
                if (cs is not null && !ChangeStatus.Contains(cs)) diag.Add($"unknown ChangeStatus '{cs}'");
                if (fs is not null && !FullStatus.Contains(fs)) diag.Add($"unknown FullStatus '{fs}'");
                if (em is not null && !EditingMark.Contains(em)) diag.Add($"unknown EditingMark '{em}'");
                if (kinds.Any(k => k.IsNoWarning) && (cs is not null || fs is not null || em is not null))
                    diag.Add("ChangeStatus/FullStatus/EditingMark present although Status is '発表警報・注意報はなし' (documented as omitted)");
                items.Add(new WarningItem(Opt(area is null ? null : C(area, "Name")) ?? "", Opt(area is null ? null : C(area, "Code")) ?? "", kinds, cs, fs, em));
            }
            groups.Add(new WarningGroup(type, items));
        }
        if (groups.Count == 0) diag.Add("Body has no Warning element");
        InfoRef Ref(XElement e, string textName) => new((string?)e.Attribute("type") ?? "", string.Concat(e.Elements().Where(x => x.Name.LocalName == textName).Select(x => x.Value.Trim())).Trim());
        var comments = C(body, "Comment")?.Elements().Where(x => x.Name.LocalName == "Text").Select(t => new InfoRef((string?)t.Attribute("type") ?? "", t.Value.Trim())).ToList() ?? [];
        var offices = C(body, "OfficeInfo")?.Elements().Where(x => x.Name.LocalName == "Office").Select(o => Ref(o, "Name")).ToList() ?? [];
        var headline = Opt(C(C(head ?? root, "Headline") ?? root, "Text")) ?? "";
        return new WarningR06Body(groups, headline, comments, offices, diag);
    }

    private static WarningKind ParseKind(XElement k, string groupType, List<string> diag)
    {
        var status = Opt(C(k, "Status")) ?? "";
        if (!KindStatus.Contains(status)) diag.Add($"unknown Kind/Status '{status}' in '{groupType}'");
        var name = Opt(C(k, "Name")); var code = Opt(C(k, "Code"));
        if (status != StatusNone && (name is null || code is null)) diag.Add($"Kind with Status '{status}' lacks Name or Code");
        if (status == StatusNone && (name is not null || code is not null)) diag.Add("Kind 'no warning' carries Name/Code (documented as omitted)");
        var last = Cs(k, "LastKind").Select(l => new LastKindRef(Opt(C(l, "Name")) ?? "", Opt(C(l, "Code")) ?? "")).ToList();
        var notes = Cs(k, "Addition").SelectMany(a => Cs(a, "Note")).Select(n => n.Value.Trim()).ToList();
        var props = Cs(k, "Property").Select(p => new KindProperty(Opt(C(p, "Type")) ?? "",
            p.Descendants().Where(d => d.Name.LocalName == "Significancy").Select(s => new Significancy((string?)s.Attribute("type") ?? "", Opt(C(s, "Name")) ?? "", Opt(C(s, "Code")) ?? "")).ToList(),
            p.ToString(SaveOptions.DisableFormatting))).ToList();
        return new WarningKind(name, code, status, Opt(C(k, "Condition")), last, notes, props);
    }

    private static readonly JsonSerializerOptions J = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };
    public static string ToJson(WarningR06Body b) => JsonSerializer.Serialize(b, J);
}
