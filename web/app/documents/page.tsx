import Link from "next/link";
import { apiGet, type Doc } from "@/lib/api";
import { formatInstant, formatSourceTime, routeLabel } from "@/lib/format";
import { LiveBadge, StatusBadge, Unavailable } from "@/components/Ui";

export const dynamic = "force-dynamic";
type SP = { title?: string; info_kind?: string; include_non_normal?: string; cursor?: string };

export default async function Documents({ searchParams }: { searchParams: SP }) {
  const q = new URLSearchParams({ limit: "50" });
  if (searchParams.title) q.set("title", searchParams.title);
  if (searchParams.info_kind) q.set("info_kind", searchParams.info_kind);
  const inc = searchParams.include_non_normal === "true"; if (inc) q.set("include_non_normal", "true");
  if (searchParams.cursor) q.set("cursor", searchParams.cursor);
  let docs: Doc[]; let next: string | null | undefined;
  try { const r = await apiGet<Doc[]>(`/documents?${q}`); docs = r.data; next = r.meta.next_cursor; } catch (e) { return <><h1>電文一覧</h1><Unavailable error={e} /></>; }
  const keep = new URLSearchParams(); if (searchParams.title) keep.set("title", searchParams.title); if (searchParams.info_kind) keep.set("info_kind", searchParams.info_kind); if (inc) keep.set("include_non_normal", "true");
  return (
    <>
      <h1>電文一覧</h1>
      <form className="filters card" method="get" action="/documents">
        <label>種類（Title・完全一致）<input type="text" name="title" defaultValue={searchParams.title ?? ""} /></label>
        <label>InfoKind（完全一致）<input type="text" name="info_kind" defaultValue={searchParams.info_kind ?? ""} /></label>
        <label style={{ flexDirection: "row", gap: ".4rem", alignItems: "center" }}><input type="checkbox" name="include_non_normal" value="true" defaultChecked={inc} />訓練・試験・解析不能な電文も表示（運用者向け）</label>
        <button type="submit">絞り込む</button>
      </form>
      {inc && <div className="banner warn" role="alert">訓練・試験・解析不能な電文を含めて表示しています。これらは実際の防災情報ではありません。</div>}
      <div className="card">
        <table><thead><tr><th>取得</th><th>種類</th><th>状態</th><th>電文種別</th><th>発表官署</th><th>発表時刻</th><th>解釈</th><th>判定</th></tr></thead><tbody>
          {docs.map((d) => (
            <tr key={d.sha256}><td>{formatInstant(d.first_seen_utc)}</td><td><Link href={`/documents/${d.sha256}`}>{d.control_title ?? "（解析不能）"}</Link></td>
              <td><StatusBadge status={d.control_status} /></td><td>{d.info_type_source ?? "—"}</td><td>{d.editorial_office ?? "—"}</td>
              <td>{formatSourceTime(d.times?.report_datetime ?? null)}</td><td>{routeLabel(d.route_outcome)}</td><td><LiveBadge live={d.live.eligible} /></td></tr>))}
          {docs.length === 0 && <tr><td colSpan={8}>該当する電文はありません。</td></tr>}
        </tbody></table>
        {next && <p><Link href={`/documents?${keep}${keep.size ? "&" : ""}cursor=${encodeURIComponent(next)}`}>次の 50 件 →</Link></p>}
      </div>
    </>
  );
}
