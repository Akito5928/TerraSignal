# TerraSignal — implementation, drops 1-3: Core, ingestion, API, PostgreSQL, R06 warning bodies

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
| **気象警報・注意報（Ｒ０６）本文パーサー**（7形式: 大雨/土砂/高潮/暴風/波浪/大雪/その他注意報）。型付き Kind・Status・ChangeStatus・FullStatus・EditingMark・警戒レベル(Significancy)・コメント・官署。値域は公式解説資料の定義から。未知の値は保持して診断に出し、推測しない。解除(Kind/Status=解除)を判別 | Core/Bodies | 公式サンプル 784 件を実際に通して確認（R06 の 384 件は全件: 形式一致・Documented・診断 0 件）。テストには公式サンプル 9 件を同梱 |
| 系列規則 `generic-reporttime`: 前回電文 = 同一 Title + Status + EditorialOffice、順序は Head/ReportDateTime（解説資料の定義どおり。EventID は無関係） | Core/Series | self-tests |
| PostgreSQL schema v1 + 002 (payload) | db/migrations | applied and exercised on a real PostgreSQL 16 (the exact SQL issued by the stores was run) |
| PostgreSQL stores, migrator, catalog import/load, kill switch | Infrastructure.Postgres | **compiled against a stub only; first real run is CI (`postgres-integration`)** |
| Server and Worker executables, admin subcommands | Server, Worker | type-checked against the same stub; first real run is CI |

## Not built yet (and why)
- Web UI (Next.js), notifications, GIS import/map tiles: next drop.
- Further product-body parsers. Next in line, with real samples already in hand: 気象警報・注意報時系列情報（Ｒ０６）(VPWP50, 232 samples), 早期注意情報（警報級の可能性, VPFD61, 168 samples). Others need the sample corpus; the spec forbids inventing a universal body schema.
- S3-compatible raw archive: hosting is undecided (D-O2); the file-system archive implements the same interface.
- Release (解除), expiry, warning-level fields: spec items U-06/U-07/U-08, blocked on explanatory documents.
- OpenAPI document generation (needs a NuGet package; version choice U-12).

## Unverified assumptions the first live run will test
Atom entry links point at the XML file; XML files are served plain or gzip; conditional requests are honoured. The Phase 0 live probe (`audit.cmd probe`) should be run first; until then nothing is assumed beyond what the poller tolerates safely (unknown shapes are skipped, never guessed).

See docs/RUNBOOK.md for configuration and first start. Run the tests: `dotnet build -warnaserror && dotnet run --project tests/TerraSignal.Core.SelfTests`
