using System.Security.Cryptography;
using System.Text.Json;

namespace TerraSignal.Core.Archive;

public sealed class ArchiveCorruptException(string message) : Exception(message);
public sealed record ArchiveResult(string Sha256, string Path, bool AlreadyExisted);

/// <summary>Immutable, write-once, content-addressed store for ORIGINAL bytes (no decode/re-encode before hashing).</summary>
public interface IRawArchive
{
    ArchiveResult Put(ReadOnlySpan<byte> bytes);
    bool Exists(string sha256);
    byte[]? Get(string sha256);
}

public sealed class FileSystemRawArchive(string root) : IRawArchive
{
    public static string Hash(ReadOnlySpan<byte> b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();
    private string PathFor(string sha) => System.IO.Path.Combine(root, sha[..2], sha[2..4], sha);

    public ArchiveResult Put(ReadOnlySpan<byte> bytes)
    {
        var sha = Hash(bytes); var path = PathFor(sha);
        if (File.Exists(path))
        {
            if (Hash(File.ReadAllBytes(path)) != sha) throw new ArchiveCorruptException($"archived file {sha} does not match its hash");
            return new(sha, path, true);                                              // never overwritten
        }
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllBytes(tmp, bytes.ToArray());
        try { File.Move(tmp, path, overwrite: false); }
        catch (IOException) { File.Delete(tmp); if (!File.Exists(path)) throw; }      // lost a race: identical content already there
        File.SetAttributes(path, FileAttributes.ReadOnly);
        return new(sha, path, false);
    }
    public bool Exists(string sha256) => File.Exists(PathFor(sha256));
    public byte[]? Get(string sha256) => Exists(sha256) ? File.ReadAllBytes(PathFor(sha256)) : null;
}

/// <summary>One row per feed observation, even when the bytes were already archived.</summary>
public sealed record Observation(DateTimeOffset ObservedAtUtc, string Feed, string EntryId, string Url, string Sha256, int HttpStatus,
    string? ContentType, string? ContentEncoding);

public sealed class ObservationLog(string path)
{
    private readonly object _l = new();
    public void Append(Observation o)
    {
        lock (_l)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
            File.AppendAllText(path, JsonSerializer.Serialize(o) + "\n");
        }
    }
}

public enum DedupClass { NewDocument, UrlAlreadySeen, SameBytesDifferentUrl }

/// <summary>Distinguishes rediscovery (same URL), same bytes via another feed/URL, and genuinely new documents.</summary>
public sealed class DedupIndex
{
    private readonly Dictionary<string, string> _urlToSha = new(); private readonly HashSet<string> _sha = [];
    public bool UrlSeen(string url) => _urlToSha.ContainsKey(url);              // check BEFORE downloading (saves the 10 GB/day budget)
    public DedupClass Classify(string url, string sha256)
    {
        if (_urlToSha.TryGetValue(url, out _)) return DedupClass.UrlAlreadySeen;
        var cls = _sha.Contains(sha256) ? DedupClass.SameBytesDifferentUrl : DedupClass.NewDocument;
        _urlToSha[url] = sha256; _sha.Add(sha256);
        return cls;
    }
}
