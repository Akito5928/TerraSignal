import Link from "next/link";
import { API_BASE, PUBLIC_API_BASE } from "@/lib/api";
import { formatBytes } from "@/lib/format";
import { Unavailable } from "@/components/Ui";
import { ApiUnavailable } from "@/lib/api";

export const dynamic = "force-dynamic";
const LIMIT = 512 * 1024;

export default async function Raw({ params }: { params: { sha: string } }) {
  if (!/^[0-9a-fA-F]{64}$/.test(params.sha)) return <Unavailable error={new ApiUnavailable("不正な識別子です")} />;
  let bytes: Uint8Array;
  try {
    const r = await fetch(`${API_BASE}/api/v1/documents/${params.sha}/raw`, { cache: "no-store" });
    if (!r.ok) throw new ApiUnavailable(r.status === 404 ? "見つかりません" : `API エラー (HTTP ${r.status})`);
    bytes = new Uint8Array(await r.arrayBuffer());
  } catch (e) { return <Unavailable error={e instanceof ApiUnavailable ? e : new ApiUnavailable("API に接続できません")} />; }
  const gz = bytes.length > 1 && bytes[0] === 0x1f && bytes[1] === 0x8b;
  const dl = `${PUBLIC_API_BASE}/api/v1/documents/${params.sha}/raw`;
  const shown = bytes.length > LIMIT ? bytes.slice(0, LIMIT) : bytes;
  const text = gz ? "" : new TextDecoder("utf-8", { fatal: false }).decode(shown);
  return (
    <>
      <p><Link href={`/documents/${params.sha}`}>← 詳細</Link></p>
      <h1>原本 XML</h1>
      <p>気象庁が発行した電文のバイト列を改変せずに保存したものです（{formatBytes(bytes.length)}）。<a href={dl}>ダウンロード</a></p>
      {gz ? <div className="banner warn">圧縮された原本のため、ここには表示しません。ダウンロードしてください。</div> : <>
        {bytes.length > LIMIT && <div className="banner warn">サイズが大きいため先頭 {formatBytes(LIMIT)} のみ表示しています。全体はダウンロードしてください。</div>}
        <pre className="raw" tabIndex={0}>{text}</pre></>}
    </>
  );
}
