// Server-side client for the TerraSignal public API. Every failure becomes an explicit "unavailable" state; nothing is ever rendered as "no data = no warnings".
export const API_BASE = process.env.TS_API_BASE ?? "http://127.0.0.1:5080";
export const PUBLIC_API_BASE = process.env.TS_PUBLIC_API_BASE ?? API_BASE;

export type SourceTime = { raw: string; utc: string | null; precision: "unknown" | "day" | "minute" | "second" } | null;
export type Meta = {
  request_id: string; generated_at: string;
  source_freshness: { state: "fresh" | "stale" | "unknown"; last_success_utc: string | null; fresh_within_seconds: number };
  attribution: { source: string; processing_notice: string; unaltered: boolean };
  next_cursor?: string | null;
};
export type Doc = {
  sha256: string; byte_length: number; first_seen_utc: string; source_url: string; feed: string; parse_status: string; parse_error: string | null;
  route_outcome: string | null; format_id: string | null; control_status: string | null; control_title: string | null; info_kind: string | null;
  info_kind_version: string | null; info_type_source: string | null; info_type_normalized: string | null; serial: string | null; event_ids: string[] | null;
  editorial_office: string | null; publishing_offices: string[] | null;
  times: { control_datetime: SourceTime; report_datetime: SourceTime; target_datetime: SourceTime; target_dt_dubious: string; target_duration: string; valid_datetime: SourceTime } | null;
  series: { id: string; confidence: string; state: string; derived: boolean } | null;
  live: { eligible: boolean; may_notify: boolean }; has_payload: boolean; flags: string[];
};
export type DocDetail = Doc & { payload: any | null; payload_diagnostics: string[]; payload_regenerated_on_demand: boolean };
export type Status = {
  feeds: { feed: string; last_success_utc: string | null; last_attempt_utc: string | null; last_status: number | null; consecutive_failures: number; last_error: string | null }[];
  kill_switches: { ingest: boolean; public_display: boolean };
  download_budget: { used_bytes: number; cap_bytes: number } | null;
};

export class ApiUnavailable extends Error {}

export async function apiGet<T>(path: string): Promise<{ data: T; meta: Meta }> {
  let res: Response;
  try { res = await fetch(`${API_BASE}/api/v1${path}`, { cache: "no-store", headers: { Accept: "application/json" } }); }
  catch (e) { throw new ApiUnavailable("API に接続できません"); }
  if (res.status === 503) throw new ApiUnavailable("公開表示は一時的に停止されています");
  if (res.status === 404) throw new ApiUnavailable("見つかりません");
  if (!res.ok) throw new ApiUnavailable(`API エラー (HTTP ${res.status})`);
  return (await res.json()) as { data: T; meta: Meta };
}
