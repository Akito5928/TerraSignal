using Npgsql;
using TerraSignal.Api;
using TerraSignal.Core.Archive;
using TerraSignal.Core.Bodies;
using TerraSignal.Core.Budget;
using TerraSignal.Core.Catalog;
using TerraSignal.Core.Config;
using TerraSignal.Infrastructure.Postgres;

// Composition root for the public API plus admin subcommands (run with no subcommand to serve):
//   migrate | import-catalog <catalog.json> | seed-known-formats | enable-format <id> | kill <name> on|off [reason]
RuntimeConfig cfg;
try { cfg = RuntimeConfig.FromEnvironment(Environment.GetEnvironmentVariable, requireContact: false); }
catch (ConfigException e) { foreach (var p in e.Problems) Console.Error.WriteLine("config: " + p); return 2; }

await using var ds = NpgsqlDataSource.Create(cfg.ConnectionString);
var cmd = args.Length > 0 && !args[0].StartsWith("--") ? args[0] : "serve";
switch (cmd)
{
    case "migrate":
        foreach (var m in Migrator.Apply(ds)) Console.WriteLine("applied " + m);
        Console.WriteLine("schema up to date"); return 0;
    case "import-catalog" when args.Length == 2:
        Console.WriteLine($"{PostgresCatalog.Import(ds, ProductCatalog.FromAuditJson(File.ReadAllText(args[1])))} formats inserted (all disabled until enabled explicitly)"); return 0;
    case "seed-known-formats":
    {
        var seed = new ProductCatalog(); foreach (var f in WarningR06.KnownFormats()) seed.Add(f);
        Console.WriteLine($"{PostgresCatalog.Import(ds, seed)} verified formats inserted (disabled until enabled explicitly)"); return 0;
    }
    case "enable-format" when args.Length == 2:
    {
        using var c = ds.CreateCommand("UPDATE product_formats SET enabled = true WHERE id = $1"); c.Parameters.AddWithValue(args[1]);
        var n = c.ExecuteNonQuery();
        using var a = ds.CreateCommand("INSERT INTO audit_log (actor, action, detail) VALUES ('cli', 'enable_format', jsonb_build_object('id', $1::text))"); a.Parameters.AddWithValue(args[1]); a.ExecuteNonQuery();
        Console.WriteLine(n == 1 ? "enabled (restart worker and server to apply)" : "no such format"); return n == 1 ? 0 : 1;
    }
    case "kill" when args.Length >= 3 && args[2] is "on" or "off":
        new PostgresKillSwitch(ds).Set(args[1], args[2] == "on", args.Length > 3 ? string.Join(' ', args.Skip(3)) : null, "cli");
        Console.WriteLine($"kill switch '{args[1]}' {args[2]}"); return 0;
    case "serve":
    {
        var deps = new ApiDependencies(new PostgresDocumentStore(ds), new FileSystemRawArchive(cfg.ArchiveDir), new PostgresPollStateStore(ds),
            PostgresCatalog.Load(ds), new PostgresKillSwitch(ds), new DownloadBudget(new PostgresBudgetStore(ds), cfg.DailyCapBytes));
        ApiHost.Build(deps, new ApiOptions(), args.Where(a => a != "serve").ToArray()).Run();
        return 0;
    }
    default:
        Console.Error.WriteLine("usage: Server [serve] | migrate | import-catalog <catalog.json> | seed-known-formats | enable-format <id> | kill <name> on|off [reason]"); return 2;
}
