# TerraSignal — implementation, drop 1: Core

Implemented from the Rev 3 specification after the owner's explicit start instruction (2026-12-21). **Not production-ready**:
the Phase 0 evidence gate (L2 audit) and the legal gate are still open, and several spec items are deliberately left
`Provisional`/`Unresolved` instead of guessed.

## What exists (src/TerraSignal.Core, .NET 8, no external packages)
| Area | Spec | Status |
|---|---|---|
| IP-level daily download budget (one counter for all feeds/hosts, cap < 10 GB, durable) | OPERATIONS_SECURITY, LEGAL R8 | done, tested |
| Safe XML (no DTD/resolver/entities; size, depth, node limits) | XML_PARSER_SPEC | done; limit numbers PROVISIONAL (U-09) |
| Control/Head parsing (verbatim values, Serial as text, EventID list, time precision) | XML_PARSER_SPEC | done, tested on synthetic messages |
| Atom feed parsing | XML_PARSER_SPEC | done; real feed structure unverified (U-02) |
| Catalog routing: byte-exact Title + InfoKind + InfoKindVersion (+ namespace); explicit aliases only; code never a key | XML_CATALOG | done, tested |
| Series/lifecycle: generic rule, quake-tsunami EventID-list overlap with merge aliases, Status separation, correction/cancel/delay, order-independent recompute | SERIES_AND_LIFECYCLE_SPEC | done; list handling PROVISIONAL (U-10/U-13), release NOT modelled (U-06) |
| Live/notification gate (訓練/試験/unknown Status, unsupported or not-enabled formats never live) | WEB_UI_SPEC, LEGAL R7 | done, tested |
| Immutable content-addressed raw archive, observation log, dedup classes | XML_PARSER_SPEC | done, tested |
| CI (build + self-tests only, no schedule, no JMA access) | OPERATIONS_SECURITY (Rev 3) | done |

## Not built yet (and why)
- PostgreSQL/PostGIS schema + persistence, acquisition worker (HTTP polling loop), ASP.NET Core API, Next.js UI, notifications, GIS import:
  need packages not available in the authoring sandbox (NuGet unreachable), so the first real build of those happens on CI.
- Product-specific payload parsers and typed tables: need the real sample XML corpus; spec says do not invent a universal body schema.
- Release (解除) mapping, expiry, warning-level fields: spec items U-06/U-07/U-08, blocked on explanatory documents.

Run: `dotnet build -warnaserror && dotnet run --project tests/TerraSignal.Core.SelfTests`
