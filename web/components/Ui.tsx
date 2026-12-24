import { ApiUnavailable } from "@/lib/api";
import { statusLabel } from "@/lib/format";

export function StatusBadge({ status }: { status: string | null }) {
  const s = statusLabel(status);
  return <span className={`badge ${s.live ? "ok" : "bad"}`}>{s.text}</span>;
}
export function LiveBadge({ live }: { live: boolean }) {
  return live ? <span className="badge ok">ライブ対象</span> : <span className="badge warn">ライブ対象外</span>;
}
export function Unavailable({ error }: { error: unknown }) {
  const msg = error instanceof ApiUnavailable ? error.message : "予期しないエラー";
  return <div className="banner bad" role="alert">データを取得できません（{msg}）。これは「情報が無い」ことを意味しません。気象庁の発表を直接ご確認ください。</div>;
}
export function Disclaimer() {
  return <>TerraSignal は気象庁の公開情報を収集・整理して表示する独立したサービスで、気象庁の公式サービスではありません。防災上の判断には、必ず最新の公式発表と関係機関の指示を確認してください。TerraSignal は独自の予報を行いません。</>;
}
