import { rankCell, type TsValue } from "@/lib/format";

// Time-series style bodies. Early caution (PossibilityRankOfWarning) is shown as an area x time matrix; large quantitative series as a summary
// (every value remains available through the API and the original XML).
export function TimeSeriesPayload({ p }: { p: any }) {
  return (
    <>
      {p.blocks.map((b: any, bi: number) => b.series.map((s: any, si: number) => {
        const rank = s.items.some((i: any) => i.kinds.some((k: any) => k.properties.some((pr: any) => pr.values.some((v: TsValue) => v.element === "PossibilityRankOfWarning"))));
        return (
          <section key={`${bi}-${si}`} aria-label={b.type}>
            <h3>{b.type}（{s.items.length} 区域・{s.time_defines.length} 時間帯）</h3>
            {rank ? (
              <table><thead><tr><th>区域</th>{s.time_defines.map((t: any) => <th key={t.id}>{t.name || t.date_time_raw}<br /><span className="muted mono">{t.date_time_raw}</span></th>)}</tr></thead><tbody>
                {s.items.map((it: any, ii: number) => {
                  const vals: TsValue[] = it.kinds.flatMap((k: any) => k.properties.flatMap((pr: any) => pr.values)).filter((v: TsValue) => v.element === "PossibilityRankOfWarning");
                  return <tr key={ii}><td>{it.area_name}<br /><span className="muted mono">{it.area_code}</span></td>{s.time_defines.map((t: any) => <td key={t.id}>{rankCell(vals.find((v) => v.ref_id === t.id))}</td>)}</tr>;
                })}
              </tbody></table>
            ) : (
              <>
                <table><thead><tr><th>時間帯 ID</th><th>基準時刻</th><th>継続時間</th></tr></thead><tbody>
                  {s.time_defines.map((t: any) => <tr key={t.id}><td>{t.id}</td><td>{t.date_time_raw}</td><td className="mono">{t.duration}</td></tr>)}</tbody></table>
                <table><thead><tr><th>区域</th><th>項目（値の数）</th></tr></thead><tbody>
                  {s.items.map((it: any, ii: number) => <tr key={ii}><td>{it.area_name}<br /><span className="muted mono">{it.area_code}</span></td>
                    <td>{it.kinds.flatMap((k: any) => k.properties).map((pr: any, pi: number) => <span key={pi}>{pr.type}（{pr.values.length}）　</span>)}</td></tr>)}</tbody></table>
                <p className="muted">時系列の個々の値（降水量・風・潮位・波高など）は API の詳細（payload）または原本 XML で参照できます。</p>
              </>
            )}
          </section>);
      }))}
    </>
  );
}
