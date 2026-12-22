using TerraSignal.Core.Budget;

namespace TerraSignal.Core.Config;

public sealed class ConfigException(IReadOnlyList<string> problems) : Exception("invalid configuration: " + string.Join("; ", problems))
{
    public IReadOnlyList<string> Problems { get; } = problems;
}

/// <summary>Process configuration from environment variables. All problems are reported at once; secrets are never printed.</summary>
public sealed record RuntimeConfig(string ConnectionString, string ArchiveDir, long DailyCapBytes, string Contact, string? FeedBase)
{
    public const long DefaultCapBytes = 5L * 1024 * 1024 * 1024;

    public static RuntimeConfig FromEnvironment(Func<string, string?> get, bool requireContact)
    {
        var problems = new List<string>();
        string Need(string k) { var v = get(k); if (string.IsNullOrWhiteSpace(v)) problems.Add($"{k} is required"); return v ?? ""; }
        var db = Need("TS_DB"); var dir = Need("TS_ARCHIVE_DIR");
        var contact = get("TS_CONTACT") ?? "";
        if (requireContact && string.IsNullOrWhiteSpace(contact)) problems.Add("TS_CONTACT is required (it goes into the User-Agent so JMA can reach the operator)");
        long cap = DefaultCapBytes; var capText = get("TS_DAILY_CAP_BYTES");
        if (!string.IsNullOrWhiteSpace(capText) && !long.TryParse(capText, out cap)) problems.Add("TS_DAILY_CAP_BYTES must be an integer");
        else if (cap <= 0 || cap >= DownloadBudget.JmaThresholdBytes) problems.Add($"TS_DAILY_CAP_BYTES must be between 1 and {DownloadBudget.JmaThresholdBytes - 1} (JMA blocks at 10 GB/day per IP)");
        var feed = get("TS_FEED_BASE");
        if (!string.IsNullOrWhiteSpace(feed) && !Uri.TryCreate(feed, UriKind.Absolute, out _)) problems.Add("TS_FEED_BASE must be an absolute URL");
        if (problems.Count > 0) throw new ConfigException(problems);
        return new(db, dir, cap, contact.Trim(), string.IsNullOrWhiteSpace(feed) ? null : feed);
    }
}
