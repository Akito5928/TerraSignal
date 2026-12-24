import type { Metadata } from "next";
import Link from "next/link";
import "./globals.css";
import { apiGet, type Status } from "@/lib/api";
import { freshnessMessage } from "@/lib/format";
import { Disclaimer } from "@/components/Ui";

export const metadata: Metadata = { title: "TerraSignal", description: "気象庁防災情報XMLの収集・整理・表示（非公式）" };
export const dynamic = "force-dynamic";

const FALLBACK_ATTRIBUTION = "出典：気象庁ホームページ（防災情報XML）を加工して作成";

export default async function RootLayout({ children }: { children: React.ReactNode }) {
  let banner: { text: string; level: "ok" | "warn" | "bad" } | null = null; let attribution = FALLBACK_ATTRIBUTION; let notice = "";
  try {
    const { data, meta } = await apiGet<Status>("/system/status");
    attribution = meta.attribution.source; notice = meta.attribution.processing_notice;
    banner = freshnessMessage(meta.source_freshness.state);
    if (data.kill_switches.ingest) banner = { text: "取得は運用上の理由で停止されています。表示は最新ではありません。警報等が無いことを意味しません。", level: "warn" };
  } catch { banner = { text: "サーバーに接続できません。表示できる情報がありません。これは「警報等が無い」ことを意味しません。気象庁の発表を直接ご確認ください。", level: "bad" }; }
  return (
    <html lang="ja">
      <body>
        <header className="site"><nav aria-label="メイン">
          <Link href="/" className="brand">TerraSignal</Link><Link href="/">ダッシュボード</Link><Link href="/documents">電文一覧</Link><Link href="/status">システム状態</Link>
        </nav></header>
        <main>
          {banner && <div className={`banner ${banner.level}`} role={banner.level === "ok" ? "status" : "alert"}>{banner.text}</div>}
          {children}
        </main>
        <footer className="site">
          <p>{attribution}</p>{notice && <p>{notice}</p>}<p><Disclaimer /></p>
        </footer>
      </body>
    </html>
  );
}
