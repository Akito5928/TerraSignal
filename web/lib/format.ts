// Pure presentation helpers (unit-tested). Official values are never altered; these only choose labels and time notation.
export type SrcTime = { raw: string; utc: string | null; precision: string } | null;

const JST = (o: Intl.DateTimeFormatOptions) => new Intl.DateTimeFormat("ja-JP", { timeZone: "Asia/Tokyo", ...o });

/** Show a source time in JST with the precision it was published with; keep the raw value reachable. */
export function formatSourceTime(t: SrcTime): string {
  if (!t) return "—";
  if (!t.utc) return `${t.raw}（時差の記載なし）`;
  const d = new Date(t.utc);
  if (t.precision === "day") return JST({ year: "numeric", month: "numeric", day: "numeric" }).format(d) + " (JST)";
  const base: Intl.DateTimeFormatOptions = { year: "numeric", month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit", hourCycle: "h23" };
  if (t.precision === "second") base.second = "2-digit";
  return JST(base).format(d) + " (JST)";
}

export function formatInstant(iso: string | null): string {
  if (!iso) return "—";
  return JST({ year: "numeric", month: "numeric", day: "numeric", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" }).format(new Date(iso)) + " (JST)";
}

export function statusLabel(s: string | null): { text: string; live: boolean } {
  if (s === "通常") return { text: "通常", live: true };
  if (s === "訓練") return { text: "訓練（実際の情報ではありません）", live: false };
  if (s === "試験") return { text: "試験（実際の情報ではありません）", live: false };
  if (!s) return { text: "解析できませんでした", live: false };
  return { text: `不明な状態「${s}」（実際の情報としては扱いません）`, live: false };
}

const INFO_TYPE: Record<string, string> = { issued: "発表", corrected: "訂正", cancelled: "取消", delayed: "遅延", unknown: "不明" };
export const infoTypeLabel = (n: string | null) => (n ? INFO_TYPE[n] ?? n : "—");

const SERIES_STATE: Record<string, string> = { active: "有効", corrected: "訂正済み", cancelled: "取消", delayed_unresolved: "遅延（影響は未確定）", unresolved: "判定不能" };
export const seriesStateLabel = (s: string | null) => (s ? SERIES_STATE[s] ?? s : "—");

const ROUTE: Record<string, string> = {
  matched: "対応済みの形式", unsupported_product: "未対応の電文（原本のみ保存）", awaiting_catalog_mapping: "形式の対応付け待ち（原本のみ保存）",
  format_not_enabled: "形式が無効（原本のみ保存）", ambiguous: "形式を一意に決められません（原本のみ保存）",
};
export const routeLabel = (r: string | null) => (r ? ROUTE[r] ?? r : "解析できませんでした");

export function freshnessMessage(state: string): { text: string; level: "ok" | "warn" } {
  if (state === "fresh") return { text: "取得状況: 最新（直近の定期取得に成功しています）", level: "ok" };
  if (state === "stale") return { text: "取得状況: 古い可能性があります。取得が滞っているため、表示されていない情報があるかもしれません。警報等が無いことを意味しません。気象庁の発表を直接ご確認ください。", level: "warn" };
  return { text: "取得状況: 不明です。警報等が無いことを意味しません。気象庁の発表を直接ご確認ください。", level: "warn" };
}

export function formatBytes(n: number): string {
  if (n >= 1 << 20) return (n / (1 << 20)).toFixed(1) + " MiB";
  if (n >= 1 << 10) return (n / (1 << 10)).toFixed(1) + " KiB";
  return n + " B";
}

/** Early-caution style values -> matrix rows (area) x columns (TimeDefine), values kept verbatim ("" with condition 値なし stays visible). */
export type TsValue = { element: string; ref_id: string | null; attributes: Record<string, string>; text: string };
export function rankCell(v: TsValue | undefined): string {
  if (!v) return "—";
  if (v.text) return v.text;
  return v.attributes["condition"] ? `（${v.attributes["condition"]}）` : "（値なし）";
}
