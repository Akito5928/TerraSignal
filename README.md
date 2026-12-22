# TerraSignal — implementation, drops 1-2: Core, ingestion, API, PostgreSQL

Implemented from the Rev 3 specification after the owner's explicit start instruction (2026-12-21). **Not production-ready**:
the Phase 0 evidence gate (L2 audit) and the legal gate are still open, and several spec items are deliberately left
`Provisional`/`Unresolved` instead of guessed.

## What exists
| Area | Where | Verified how |
|---|---|---|
| IP-level daily download budget (one counter, cap < 10 GB, durable) | Core | self-tests |
| Safe XML, Control/Head parsing (verbatim, Serial as text, EventID list, time precision), Atom parsing | Core | self-tests |
| Catalog routing (byte-exact Title + InfoKind + InfoKindVersion; explicit aliases only; code never a key) | Core | self-tests |
| Series/lifecycle (generic and quake-tsunami rules, EventID-list overlap with merge aliases, Status separation, order-independent) | Core | self-tests; behaviour confirmed against the real sample corpus findings |
| Live/notification safety gate (訓練/試験/unknown Status, unsupported or disabled formats never live) | Core | self-tests |
| Immutable raw archive, observation log, dedup | Core | self-tests |
| Ingest pipeline (archive -> parse -> route -> series -> store; never throws on bad input; gzip/DTD/oversize handled; restart rebuild) | Core | self-tests |
| Feed poller + hosted loop (conditional GET, new-only downloads, retry caps, kill switch, budget stop, adaptive intervals) | Ingest | self-tests against a local fake JMA server |
| Public API: envelope with attribution and freshness, filters, cursor paging, raw bytes (ETag/immutable, `X-TerraSignal-Unaltered`), problem+json, rate limit, kill switch | Api | self-tests against a real Kestrel server |
| PostgreSQL schema v1 | db/migrations | applied and exercised on a real PostgreSQL 16 (the exact SQL issued by the stores was run) |
| PostgreSQL stores, migrator, catalog import/load, kill switch | Infrastructure.Postgres | **compiled against a stub only; first real run is CI (`postgres-integration`)** |
| Server and Worker executables, admin subcommands | Server, Worker | type-checked against the same stub; first real run is CI |

## Not built yet (and why)
- Web UI (Next.js), notifications, GIS import/map tiles: next drop.
- Product-specific payload parsers and typed tables: need the real sample XML bodies (Phase 0 corpus); the spec forbids inventing a universal body schema.
- S3-compatible raw archive: hosting is undecided (D-O2); the file-system archive implements the same interface.
- Release (解除), expiry, warning-level fields: spec items U-06/U-07/U-08, blocked on explanatory documents.
- OpenAPI document generation (needs a NuGet package; version choice U-12).

## Unverified assumptions the first live run will test
Atom entry links point at the XML file; XML files are served plain or gzip; conditional requests are honoured. The Phase 0 live probe (`audit.cmd probe`) should be run first; until then nothing is assumed beyond what the poller tolerates safely (unknown shapes are skipped, never guessed).

See docs/RUNBOOK.md for configuration and first start. Run the tests: `dotnet build -warnaserror && dotnet run --project tests/TerraSignal.Core.SelfTests`
