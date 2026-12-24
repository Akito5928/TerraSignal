import Link from "next/link";
import { apiGet, type DocDetail } from "@/lib/api";
import { formatBytes, formatInstant, formatSourceTime, infoTypeLabel, routeLabel, seriesStateLabel } from "@/lib/format";
import { LiveBadge, StatusBadge, Unavailable } from "@/components/Ui";
import { WarningPayload } from "@/components/WarningPayload";
import { TimeSeriesPayload } from "@/components/TimeSeriesPayload";

export const dynamic = "force-dynamic";

export default async function Detail({ params }: { params: { sha: string } }) {
  let d: DocDetail;
  try { d = (await apiGet<DocDetail>(`/documents/${encodeURIComponent(params.sha)}`)).data; } catch (e) { return <><h1>電文の詳細</h1><Unavailable error={e} /></>; }
  const t = d.times;
  return (
    <>
      <p><Link href="/documents">← 電文一覧</Link></p>
      <h1>{d.control_title ?? "（解析できなかった電文）"}</h1>
      {d.control_status && d.control_status !== "通常" && <div className="banner bad" role="alert">この電文の状態は「{d.control_status}」です。実際の防災情報ではありません。</div>}
      {!d.live.eligible && d.control_status === "通常" && <div className="banner warn">この電文は画面表示の対象外です（{routeLabel(d.route_outcome)}）。原本は保存されています。</div>}
      <section className="card"><h2>基本情報</h2>
        <dl className="facts">
          <dt>状態</dt><dd><StatusBadge status={d.control_status} /> <LiveBadge live={d.live.eligible} /></dd>
          <dt>電文種別</dt><dd>{d.info_type_source ?? "—"}（{infoTypeLabel(d.info_type_normalized)}）</dd>
          <dt>発表官署</dt><dd>{d.editorial_office ?? "—"}{d.publishing_offices && d.publishing_offices.length > 0 && <>（{d.publishing_offices.join("、")}）</>}</dd>
          <dt>発表時刻（Head）</dt><dd>{formatSourceTime(t?.report_datetime ?? null)}</dd>
          <dt>対象時刻</dt><dd>{formatSourceTime(t?.target_datetime ?? null)}{t?.target_dt_dubious && `（${t.target_dt_dubious}）`}{t?.target_duration && ` / 継続 ${t.target_duration}`}</dd>
          <dt>有効期限</dt><dd>{formatSourceTime(t?.valid_datetime ?? null)}</dd>
          <dt>送信時刻（Control）</dt><dd>{formatSourceTime(t?.control_datetime ?? null)}　<span className="muted">発表時刻ではなく送信システムの時刻です</span></dd>
          <dt>取得（TerraSignal）</dt><dd>{formatInstant(d.first_seen_utc)}</dd>
          <dt>Serial / EventID</dt><dd>{d.serial || "（なし）"} / {d.event_ids && d.event_ids.length ? d.event_ids.join(" ") : "（なし）"}</dd>
          <dt>形式</dt><dd>{d.info_kind} {d.info_kind_version}　<span className="muted">{routeLabel(d.route_outcome)}</span></dd>
          <dt>系列</dt><dd>{d.series ? <>{d.series.id}（TerraSignal が付けた系列。確度: {d.series.confidence}、状態: {seriesStateLabel(d.series.state)}）</> : "—"}</dd>
          <dt>原本</dt><dd><Link href={`/documents/${d.sha256}/raw`}>原本 XML を見る</Link>（{formatBytes(d.byte_length)}、改変なし）　<span className="mono">{d.sha256}</span></dd>
        </dl>
        {d.flags.length > 0 && <p className="muted">注意: {d.flags.join(", ")}</p>}
      </section>
      {d.parse_error && <div className="banner warn">解析エラー: {d.parse_error}</div>}
      {d.payload_diagnostics.length > 0 && <div className="banner warn" role="alert"><strong>解析時の注意（未知の値など。値は原本のまま保持しています）:</strong><ul>{d.payload_diagnostics.map((x, i) => <li key={i}>{x}</li>)}</ul></div>}
      {d.payload && (
        <section className="card"><h2>内容</h2>
          {d.payload_regenerated_on_demand && <p className="muted">この内容は原本から表示のたびに再生成しています。</p>}
          {d.payload.groups ? <WarningPayload p={d.payload} /> : d.payload.blocks ? <TimeSeriesPayload p={d.payload} /> : <p>この形式の内容表示には未対応です。原本をご覧ください。</p>}
        </section>)}
      {!d.payload && d.control_status === "通常" && <section className="card"><h2>内容</h2><p>この形式の内容表示には未対応です。原本 XML をご覧ください。</p></section>}
    </>
  );
}
