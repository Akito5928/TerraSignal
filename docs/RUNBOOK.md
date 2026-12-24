# TerraSignal runbook (drop 2)

Two processes share one PostgreSQL database and one raw-archive directory.

| Process | Project | Talks to JMA? |
|---|---|---|
| Worker (collector) | `src/TerraSignal.Worker` | **Yes. The only process that does.** Runs on a TerraSignal-managed server (Rev 3), never on GitHub Actions. |
| Server (public API + admin subcommands) | `src/TerraSignal.Server` | No |

## Environment variables
| Variable | Used by | Meaning |
|---|---|---|
| `TS_DB` | both | Npgsql connection string |
| `TS_ARCHIVE_DIR` | both | Directory for immutable raw XML (a persistent volume; the S3-compatible archive is a later drop, owner decision D-O2) |
| `TS_CONTACT` | worker (required) | E-mail or URL placed in the User-Agent so JMA can reach the operator |
| `TS_DAILY_CAP_BYTES` | both | Internal daily download cap for the WHOLE source IP (default 5 GiB; values at or above 10 GB are refused) |
| `TS_FEED_BASE` | worker | Override feed base URL (tests only) |

## First start
1. `Server migrate` creates the schema (idempotent).
2. `Server seed-known-formats` inserts the seven verified 気象警報・注意報（Ｒ０６）formats with their body parser and series rule (disabled).
   `Server import-catalog <catalog.json>` loads the catalog produced by the Phase 0 audit (`workspace/runs/<run>/catalog.json`). Every format is inserted **disabled**.
3. `Server enable-format warning-r06-1` … `warning-r06-7` (and any other id) for each format you want shown as live. Formats that are not enabled are still archived and parsed, but never live and never notified.
4. Start the Server (API) and the Worker. Restart both after changing enabled formats.

## Safety controls
- `Server kill ingest on|off [reason]`: the Worker stops contacting JMA within ~2 seconds.
- `Server kill public-display on|off [reason]`: every API route except `/system/health` answers 503.
- `Server kill format:<id> on|off`: reserved name; per-format display switch is not wired yet.
- The download budget is ONE counter per UTC day for the whole IP, stored in PostgreSQL (`download_budget`). At the cap the worker pauses until the next UTC day.

## What is deliberately provisional
Polling intervals (2 min / 1 h), XML size/depth limits, rate limit (120/min per IP), freshness window (10 min): placeholders until the Phase 0 live probe and owner decisions (U-02, U-03, U-09, D-O4).

## Web UI (`web/`)
`cd web && npm ci && npm run build && npm start` (Node 22). Server-rendered; it talks only to the API.
| Variable | Meaning |
|---|---|
| `TS_API_BASE` | API base URL used by the web server (default `http://127.0.0.1:5080`) |
| `TS_PUBLIC_API_BASE` | API base URL shown in browser-visible download links (default = `TS_API_BASE`) |

Local preview without PostgreSQL or JMA: `dotnet run --project tools/TerraSignal.DevServer -- <folder-with-xml> --urls http://127.0.0.1:5080 [--stale|--unknown]`
(loads the XML files through the real ingest pipeline into memory and serves the real API; `--stale` / `--unknown` show the degraded-source banners).
