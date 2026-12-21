using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TerraSignal.Core.Jma;

public enum TimePrecision { Unknown, Day, Minute, Second }

/// <summary>A time exactly as written, plus a parsed UTC value when the lexical form carries an offset. Never substituted by other times.</summary>
public sealed record SourceTime(string Raw, DateTimeOffset? Utc, TimePrecision Precision)
{
    private static readonly Regex DayOnly = new(@"^\d{4}-\d{2}-\d{2}$", RegexOptions.Compiled);
    private static readonly Regex ToMinute = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(Z|[+-]\d{2}:\d{2})?$", RegexOptions.Compiled);
    public static SourceTime? From(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        raw = raw.Trim();
        var prec = DayOnly.IsMatch(raw) ? TimePrecision.Day : ToMinute.IsMatch(raw) ? TimePrecision.Minute
                 : raw.Contains('T') ? TimePrecision.Second : TimePrecision.Unknown;
        DateTimeOffset? utc = null;
        bool hasOffset = raw.EndsWith('Z') || Regex.IsMatch(raw, @"[+-]\d{2}:\d{2}$") && raw.Contains('T');
        if (hasOffset && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) utc = d.ToUniversalTime();
        return new SourceTime(raw, utc, prec);
    }
}

/// <summary>Control/Head fields common to every JMA message (spec XML_PARSER_SPEC). Values are kept verbatim.</summary>
public sealed record JmaHeader
{
    public string RootNamespace { get; init; } = "";
    public string HeadNamespace { get; init; } = "";
    public string BodyNamespace { get; init; } = "";
    public string ControlTitle { get; init; } = "";
    public SourceTime? ControlDateTime { get; init; }
    public string Status { get; init; } = "";
    public string EditorialOffice { get; init; } = "";
    public IReadOnlyList<string> PublishingOffices { get; init; } = [];
    public string HeadTitle { get; init; } = "";
    public SourceTime? ReportDateTime { get; init; }
    public SourceTime? TargetDateTime { get; init; }
    public string TargetDtDubious { get; init; } = "";
    public string TargetDuration { get; init; } = "";
    public SourceTime? ValidDateTime { get; init; }
    public IReadOnlyList<string> EventIds { get; init; } = [];
    public string InfoType { get; init; } = "";
    /// <summary>Text, never an integer: typhoon products use an empty tag or the "\d\d-\d\d" form.</summary>
    public string SerialText { get; init; } = "";
    public string InfoKind { get; init; } = "";
    public string InfoKindVersion { get; init; } = "";
}

public sealed record HeaderParseResult(JmaHeader? Header, string? Error);

public static class JmaHeaderParser
{
    public static readonly IReadOnlySet<string> KnownStatus = new HashSet<string> { "通常", "訓練", "試験" };
    public static readonly IReadOnlySet<string> KnownInfoType = new HashSet<string> { "発表", "訂正", "取消", "遅延" };

    private static XElement? Child(XElement? p, string local) => p?.Elements().FirstOrDefault(e => e.Name.LocalName == local);
    private static string Text(XElement? p, string local) => Child(p, local)?.Value.Trim() ?? "";

    public static HeaderParseResult Parse(XDocument doc)
    {
        var root = doc.Root;
        if (root is null || root.Name.LocalName != "Report") return new(null, "root element is not Report");
        var control = Child(root, "Control"); var head = Child(root, "Head"); var body = Child(root, "Body");
        if (control is null) return new(null, "Control element missing");
        if (head is null) return new(null, "Head element missing");
        var pub = Child(control, "PublishingOffice");
        var pubNames = pub is null ? new List<string>() : pub.Elements().Any(e => e.Name.LocalName == "Name")
            ? pub.Elements().Where(e => e.Name.LocalName == "Name").Select(e => e.Value.Trim()).ToList() : [pub.Value.Trim()];
        var h = new JmaHeader
        {
            RootNamespace = root.Name.NamespaceName, HeadNamespace = head.Name.NamespaceName, BodyNamespace = body?.Name.NamespaceName ?? "",
            ControlTitle = Text(control, "Title"), ControlDateTime = SourceTime.From(Text(control, "DateTime")),
            Status = Text(control, "Status"), EditorialOffice = Text(control, "EditorialOffice"), PublishingOffices = pubNames,
            HeadTitle = Text(head, "Title"), ReportDateTime = SourceTime.From(Text(head, "ReportDateTime")),
            TargetDateTime = SourceTime.From(Text(head, "TargetDateTime")), TargetDtDubious = Text(head, "TargetDTDubious"),
            TargetDuration = Text(head, "TargetDuration"), ValidDateTime = SourceTime.From(Text(head, "ValidDateTime")),
            EventIds = Text(head, "EventID").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries),
            InfoType = Text(head, "InfoType"), SerialText = Text(head, "Serial"),
            InfoKind = Text(head, "InfoKind"), InfoKindVersion = Text(head, "InfoKindVersion"),
        };
        return new(h, null);
    }
}

public sealed record AtomLink(string Rel, string Href, string Type);
public sealed record AtomEntry(string Id, string Title, string Updated, string Author, IReadOnlyList<AtomLink> Links)
{
    /// <summary>The XML message link: first link whose href ends with .xml or whose type mentions xml.</summary>
    public string? XmlHref => Links.FirstOrDefault(l => l.Href.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
        || l.Type.Contains("xml", StringComparison.OrdinalIgnoreCase))?.Href ?? Links.FirstOrDefault()?.Href;
}
public sealed record AtomFeed(string Id, string Updated, IReadOnlyList<AtomEntry> Entries);

public static class AtomFeedParser
{
    private static readonly XNamespace A = "http://www.w3.org/2005/Atom";
    public static AtomFeed Parse(XDocument doc)
    {
        var f = doc.Root ?? throw new FormatException("empty feed");
        if (f.Name != A + "feed") throw new FormatException("not an Atom feed");
        var entries = f.Elements(A + "entry").Select(e => new AtomEntry(
            (string?)e.Element(A + "id") ?? "", (string?)e.Element(A + "title") ?? "", (string?)e.Element(A + "updated") ?? "",
            (string?)e.Element(A + "author")?.Element(A + "name") ?? "",
            e.Elements(A + "link").Select(l => new AtomLink((string?)l.Attribute("rel") ?? "", (string?)l.Attribute("href") ?? "", (string?)l.Attribute("type") ?? "")).ToList())).ToList();
        return new((string?)f.Element(A + "id") ?? "", (string?)f.Element(A + "updated") ?? "", entries);
    }
}
