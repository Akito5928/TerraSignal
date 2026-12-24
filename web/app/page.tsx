import Link from "next/link";
import { apiGet, type Doc } from "@/lib/api";
import { formatInstant, formatSourceTime } from "@/lib/format";
import { LiveBadge, Unavailable } from "@/components/Ui";

export const dynamic = "force-dynamic";

export default async function Dashboard() {
  let docs: Doc[];
  try { docs = (await apiGet<Doc[]>("/documents?limit=100")).data; } catch (e) { return <><h1>ダッシュボード</h1><Unavailable error={e} /></>; }
  const live = docs.filter((d) => d.live.eligible);
  const byTitle = new Map<string, number>(); for (const d of live) byTitle.set(d.control_title ?? "", (byTitle.get(d.control_title ?? "") ?? 0) + 1);
  const hidden = docs.length - live.length;
  return (
    <>
      <h1>ダッシュボード</h1>
      <p className="muted">対象: 直近に取り込んだ通常（訓練・試験以外）の電文 {docs.length} 件のうち、形式を解釈できたもの（ライブ対象）を表示します。</p>
      <section className="card" aria-labelledby="h-summary">
        <h2 id="h-summary">ライブ対象の電文（{live.length} 件）</h2>
        {live.length === 0 ? <p>ライブ対象の電文はまだ取り込まれていません。</p> :
          <table><thead><tr><th>種類</th><th>件数</th></tr></thead><tbody>
            {[...byTitle.entries()].sort((a, b) => b[1] - a[1]).map(([t, n]) => <tr key={t}><td>{t}</td><td>{n}</td></tr>)}</tbody></table>}
        {hidden > 0 && <p className="muted">ほかに、未対応の形式などで画面表示の対象外とした電文が {hidden} 件あります（原本は保存済みで、<Link href="/documents">電文一覧</Link>から確認できます）。</p>}
      </section>
      <section className="card" aria-labelledby="h-recent">
        <h2 id="h-recent">最近の電文</h2>
        <table><thead><tr><th>取得</th><th>種類</th><th>発表官署</th><th>発表時刻</th><th>判定</th></tr></thead><tbody>
          {docs.slice(0, 20).map((d) => (
            <tr key={d.sha256}><td>{formatInstant(d.first_seen_utc)}</td>
              <td><Link href={`/documents/${d.sha256}`}>{d.control_title ?? "（解析不能）"}</Link></td>
              <td>{d.editorial_office ?? "—"}</td><td>{formatSourceTime(d.times?.report_datetime ?? null)}</td><td><LiveBadge live={d.live.eligible} /></td></tr>))}
        </tbody></table>
      </section>
    </>
  );
}
