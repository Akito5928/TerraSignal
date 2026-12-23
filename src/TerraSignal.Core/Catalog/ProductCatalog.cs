using System.Text.Json;
using TerraSignal.Core.Jma;

namespace TerraSignal.Core.Catalog;

public enum ProductLifecycle { Unclassified, Planned, Active, Transitional, Deprecated, Retired }

/// <summary>
/// One product FORMAT. The data type code is metadata only and may be a pattern (e.g. VPTWii); it is never the routing key
/// (proved by VFVO53-55 / VXSE56 collisions). Routing = byte-exact Title + InfoKind + InfoKindVersion (+ body namespace).
/// </summary>
public sealed record ProductFormat(
    string Id, string Title, string InfoKind, string InfoKindVersion, string? BodyNamespace = null,
    string? DataTypeCode = null, string SeriesRuleId = "generic-provisional",
    ProductLifecycle Lifecycle = ProductLifecycle.Unclassified, IReadOnlySet<string>? AllowedInfoTypes = null, string? BodyParserId = null);

public enum RoutingOutcome { Matched, UnsupportedProduct, AwaitingCatalogMapping, FormatNotEnabled, Ambiguous }
public sealed record RouteResult(RoutingOutcome Outcome, ProductFormat? Format, string Reason);

public sealed class ProductCatalog
{
    private readonly List<ProductFormat> _formats = [];
    private readonly Dictionary<string, string> _aliases = new(StringComparer.Ordinal);   // alias title -> canonical title
    private readonly HashSet<string> _enabled = [];

    public IReadOnlyList<ProductFormat> Formats => _formats;
    public void Add(ProductFormat f)
    {
        if (_formats.Any(x => x.Id == f.Id)) throw new InvalidOperationException($"duplicate format id {f.Id}");
        _formats.Add(f);
    }
    /// <summary>Explicit, evidence-backed Title variant (e.g. width/typography). Titles are NEVER normalized automatically.</summary>
    public void AddAlias(string variantTitle, string canonicalTitle) => _aliases[variantTitle] = canonicalTitle;
    public void Enable(string formatId) => _enabled.Add(formatId);
    public bool IsEnabled(string formatId) => _enabled.Contains(formatId);

    public RouteResult Resolve(JmaHeader h)
    {
        var title = _aliases.TryGetValue(h.ControlTitle, out var canon) ? canon : h.ControlTitle;
        var hits = _formats.Where(f => string.Equals(f.Title, title, StringComparison.Ordinal)
            && string.Equals(f.InfoKind, h.InfoKind, StringComparison.Ordinal)
            && string.Equals(f.InfoKindVersion, h.InfoKindVersion, StringComparison.Ordinal)
            && (f.BodyNamespace is null || f.BodyNamespace == h.BodyNamespace)).ToList();
        if (hits.Count == 0)
        {
            var sameTitle = _formats.Any(f => f.Title == title);
            return new(sameTitle ? RoutingOutcome.AwaitingCatalogMapping : RoutingOutcome.UnsupportedProduct, null,
                sameTitle ? "Title known but InfoKind/InfoKindVersion/namespace combination is not catalogued" : "Title not in catalog");
        }
        if (hits.Count > 1) return new(RoutingOutcome.Ambiguous, null, "several formats match: " + string.Join(", ", hits.Select(x => x.Id)));
        var f = hits[0];
        if (f.Lifecycle == ProductLifecycle.Planned || !IsEnabled(f.Id))
            return new(RoutingOutcome.FormatNotEnabled, f, f.Lifecycle == ProductLifecycle.Planned ? "planned product (not live)" : "format not enabled");
        return new(RoutingOutcome.Matched, f, "");
    }

    /// <summary>Loads the audit tool's catalog.json (Title, InfoKind, InfoKindVersion, codes). Loaded formats start DISABLED and Unclassified.</summary>
    public static ProductCatalog FromAuditJson(string json)
    {
        var cat = new ProductCatalog();
        using var d = JsonDocument.Parse(json);
        int n = 0;
        foreach (var r in d.RootElement.EnumerateArray())
        {
            string S(string k) => r.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
            var title = S("title"); if (title.Length == 0) continue;
            var ns = S("body_namespaces"); var codes = S("codes_from_sample_filenames");
            cat.Add(new ProductFormat($"fmt-{++n:D4}", title, S("infokind"), S("infokind_version"),
                ns.Length > 0 && !ns.Contains(';') ? ns : null, codes.Length > 0 ? codes : null));
        }
        return cat;
    }
}
