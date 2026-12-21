using System.Text.Json;

namespace TerraSignal.Core.Budget;

/// <summary>Raised when the machine-wide daily download budget would be exceeded.</summary>
public sealed class BudgetExceededException(string message) : Exception(message);

public interface IBudgetStore
{
    /// <summary>Bytes recorded for the UTC day, total across ALL hosts/feeds.</summary>
    long Used(DateOnly utcDay);
    void Add(DateOnly utcDay, string host, long bytes);
}

/// <summary>
/// ONE counter for the whole source IP (JMA blocks per IP at 10 GB/day), never per feed or per source.
/// The internal cap must stay below JMA's threshold; construction fails otherwise.
/// </summary>
public sealed class DownloadBudget
{
    public const long JmaThresholdBytes = 10L * 1000 * 1000 * 1000;
    private readonly IBudgetStore _store;
    private readonly Func<DateTimeOffset> _clock;
    public long CapBytes { get; }

    public DownloadBudget(IBudgetStore store, long capBytes, Func<DateTimeOffset>? clock = null)
    {
        if (capBytes <= 0 || capBytes >= JmaThresholdBytes)
            throw new ArgumentOutOfRangeException(nameof(capBytes), "cap must be > 0 and below JMA's 10 GB/day threshold");
        _store = store; CapBytes = capBytes; _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    private DateOnly Today => DateOnly.FromDateTime(_clock().UtcDateTime);
    public long Used => _store.Used(Today);
    public long Remaining => CapBytes - Used;

    /// <summary>Throws if <paramref name="need"/> more bytes would reach the cap.</summary>
    public void Check(long need = 0)
    {
        if (Remaining - need <= 0)
            throw new BudgetExceededException($"daily cap {CapBytes} reached (used {Used}, need {need})");
    }

    /// <summary>Charge bytes as they arrive (per chunk). Throws once the cap is reached so the transfer can abort.</summary>
    public void Charge(string host, long bytes)
    {
        _store.Add(Today, host, bytes);
        if (Remaining <= 0) throw new BudgetExceededException("daily cap reached mid-transfer");
    }
}

public sealed class InMemoryBudgetStore : IBudgetStore
{
    private readonly Dictionary<DateOnly, long> _d = new();
    private readonly object _l = new();
    public long Used(DateOnly day) { lock (_l) return _d.GetValueOrDefault(day); }
    public void Add(DateOnly day, string host, long bytes) { lock (_l) _d[day] = _d.GetValueOrDefault(day) + bytes; }
}

/// <summary>Durable store (JSON file, atomic replace) so restarts cannot reset the daily count.</summary>
public sealed class JsonFileBudgetStore : IBudgetStore
{
    private sealed class Day { public long Bytes { get; set; } public Dictionary<string, long> ByHost { get; set; } = new(); }
    private readonly string _path; private readonly object _l = new();
    private Dictionary<string, Day> _data;
    public JsonFileBudgetStore(string path)
    {
        _path = path;
        _data = File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, Day>>(File.ReadAllText(path)) ?? new() : new();
    }
    public long Used(DateOnly day) { lock (_l) return _data.TryGetValue(day.ToString("yyyy-MM-dd"), out var d) ? d.Bytes : 0; }
    public void Add(DateOnly day, string host, long bytes)
    {
        lock (_l)
        {
            var k = day.ToString("yyyy-MM-dd");
            if (!_data.TryGetValue(k, out var d)) _data[k] = d = new Day();
            d.Bytes += bytes; d.ByHost[host] = d.ByHost.GetValueOrDefault(host) + bytes;
            foreach (var old in _data.Keys.OrderBy(x => x).SkipLast(14).ToList()) _data.Remove(old);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp"; File.WriteAllText(tmp, JsonSerializer.Serialize(_data)); File.Move(tmp, _path, true);
        }
    }
}
