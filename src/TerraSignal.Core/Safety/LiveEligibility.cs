using TerraSignal.Core.Catalog;
using TerraSignal.Core.Jma;
using TerraSignal.Core.Series;

namespace TerraSignal.Core.Safety;

public sealed record Eligibility(bool ShowLive, bool MayNotify, IReadOnlyList<string> Reasons);

/// <summary>
/// Safety gate (spec: SERIES_AND_LIFECYCLE_SPEC §5, WEB_UI_SPEC). Training/test/unknown-status messages, unsupported or not-enabled
/// formats and incomplete parses never reach live views; notifications additionally need a Documented series rule.
/// </summary>
public static class LiveEligibility
{
    public static Eligibility Evaluate(JmaHeader h, RouteResult route, bool parseComplete, RuleConfidence confidence)
    {
        var why = new List<string>();
        if (h.Status != "通常") why.Add(JmaHeaderParser.KnownStatus.Contains(h.Status) ? $"Status {h.Status} is not live" : $"unknown Status '{h.Status}'");
        if (route.Outcome != RoutingOutcome.Matched) why.Add($"routing: {route.Outcome} ({route.Reason})");
        if (!parseComplete) why.Add("parse incomplete");
        bool live = why.Count == 0;
        if (live && confidence != RuleConfidence.Documented) why.Add($"series rule confidence {confidence}: notifications off");
        return new(live, live && confidence == RuleConfidence.Documented, why);
    }
}
