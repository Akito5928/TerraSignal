import { apiGet, type Status } from "@/lib/api";
import { formatBytes, formatInstant, freshnessMessage } from "@/lib/format";
import { Unavailable } from "@/components/Ui";

export const dynamic = "force-dynamic";

export default async function StatusPage() {
  let s: Status; let fresh;
  try { const r = await apiGet<Status>("/system/status"); s = r.data; fresh = r.meta.source_freshness; } catch (e) { return <><h1>システム状態</h1><Unavailable error={e} /></>; }
  const m = freshnessMessage(fresh.state);
  return (
    <>
      <h1>システム状態</h1>
      <div className={`banner ${m.level}`}>{m.text}　最終成功: {formatInstant(fresh.last_success_utc)}</div>
      <section className="card"><h2>取得フィード</h2>
        <table><thead><tr><th>フィード</th><th>最終成功</th><th>最終試行</th><th>HTTP</th><th>連続失敗</th><th>エラー</th></tr></thead><tbody>
          {s.feeds.map((f) => <tr key={f.feed}><td>{f.feed}</td><td>{formatInstant(f.last_success_utc)}</td><td>{formatInstant(f.last_attempt_utc)}</td><td>{f.last_status ?? "—"}</td><td>{f.consecutive_failures}</td><td>{f.last_error ?? ""}</td></tr>)}
          {s.feeds.length === 0 && <tr><td colSpan={6}>取得の記録はまだありません。</td></tr>}</tbody></table></section>
      <section className="card"><h2>運用スイッチ</h2>
        <p>取得停止: <span className={`badge ${s.kill_switches.ingest ? "bad" : "ok"}`}>{s.kill_switches.ingest ? "停止中" : "稼働中"}</span>　公開表示: <span className={`badge ${s.kill_switches.public_display ? "bad" : "ok"}`}>{s.kill_switches.public_display ? "停止中" : "表示中"}</span></p>
        {s.download_budget && <p>本日のダウンロード量（全フィード合計）: {formatBytes(s.download_budget.used_bytes)} / 内部上限 {formatBytes(s.download_budget.cap_bytes)}</p>}</section>
    </>
  );
}
