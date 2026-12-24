using TerraSignal.Api;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Bodies;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;

// DEVELOPMENT ONLY. Loads XML files from a folder through the real ingest pipeline into IN-MEMORY stores and serves the real API.
// It never contacts JMA. Usage: DevServer <xml-folder>... [--urls http://127.0.0.1:5080] [--stale|--unknown]
var dirs = args.Where(a => !a.StartsWith("--") && Directory.Exists(a)).ToList();
var catalog = new ProductCatalog();
foreach (var f in KnownFormats.All()) { catalog.Add(f); if (f.Lifecycle == ProductLifecycle.Active) catalog.Enable(f.Id); }
var store = new InMemoryDocumentStore(); var polls = new InMemoryPollStateStore();
var archive = new FileSystemRawArchive(Path.Combine(Path.GetTempPath(), "ts_dev_" + Guid.NewGuid().ToString("N")));
var pipe = new IngestPipeline(archive, null, store, catalog, new SeriesEngine());
int n = 0; var baseTime = DateTimeOffset.UtcNow.AddMinutes(-1);
foreach (var f in dirs.SelectMany(d => Directory.GetFiles(d, "*.xml", SearchOption.AllDirectories)).OrderBy(x => x, StringComparer.Ordinal))
{
    pipe.Process(new IncomingDocument("file://" + Path.GetFileName(f), "regular", "dev", baseTime.AddSeconds(n), 200, "application/xml", null, File.ReadAllBytes(f))); n++;
}
var now = DateTimeOffset.UtcNow;
if (!args.Contains("--unknown"))
    foreach (var feed in new[] { "regular", "extra", "eqvol", "other" })
        polls.Save(new PollState(feed, null, null, now, args.Contains("--stale") ? now.AddHours(-3) : now.AddSeconds(-20), 200, 0, null));
Console.WriteLine($"dev data: {n} documents from {dirs.Count} folder(s)");
var passthrough = args.Where(a => a.StartsWith("--urls") || (args.Contains("--urls") && a.StartsWith("http"))).ToArray();
ApiHost.Build(new ApiDependencies(store, archive, polls, catalog, new NeverEngaged()), new ApiOptions { RateLimitPermits = 100000 }, passthrough).Run();
