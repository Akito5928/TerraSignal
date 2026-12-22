using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Config;
using TerraSignal.Core.Pipeline;
using TerraSignal.Core.Series;
using TerraSignal.Infrastructure.Postgres;
using TerraSignal.Ingest;

// The ONLY process that talks to JMA. Production runs on a TerraSignal-managed server (Rev 3); never on GitHub Actions.
RuntimeConfig cfg;
try { cfg = RuntimeConfig.FromEnvironment(Environment.GetEnvironmentVariable, requireContact: true); }
catch (ConfigException e) { foreach (var p in e.Problems) Console.Error.WriteLine("config: " + p); return 2; }

var ds = NpgsqlDataSource.Create(cfg.ConnectionString);
var b = Host.CreateApplicationBuilder(args);
b.Services.AddSingleton(ds);
b.Services.AddSingleton<IDocumentStore>(new PostgresDocumentStore(ds));
b.Services.AddSingleton<IPollStateStore>(new PostgresPollStateStore(ds));
b.Services.AddSingleton<IKillSwitch>(new PostgresKillSwitch(ds));
b.Services.AddSingleton<IRawArchive>(new FileSystemRawArchive(cfg.ArchiveDir));
b.Services.AddSingleton(new ObservationLog(Path.Combine(cfg.ArchiveDir, "observations.jsonl")));
b.Services.AddSingleton(PostgresCatalog.Load(ds));
b.Services.AddSingleton(new DownloadBudget(new PostgresBudgetStore(ds), cfg.DailyCapBytes));
b.Services.AddSingleton<SeriesEngine>();
b.Services.AddSingleton(sp => new IngestPipeline(sp.GetRequiredService<IRawArchive>(), sp.GetRequiredService<ObservationLog>(),
    sp.GetRequiredService<IDocumentStore>(), sp.GetRequiredService<ProductCatalog>(), sp.GetRequiredService<SeriesEngine>()));
b.Services.AddSingleton(new FeedPollerOptions { BaseUrl = cfg.FeedBase ?? new FeedPollerOptions().BaseUrl });
b.Services.AddSingleton(_ =>
{
    var h = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate, MaxConnectionsPerServer = 1, PooledConnectionLifetime = TimeSpan.FromMinutes(5) };
    var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(100) };
    c.DefaultRequestHeaders.UserAgent.ParseAdd($"TerraSignal/1.0 (+contact: {cfg.Contact})");
    return c;
});
b.Services.AddSingleton<FeedPoller>();
b.Services.AddHostedService<FeedPollerService>();
await b.Build().RunAsync();
return 0;
