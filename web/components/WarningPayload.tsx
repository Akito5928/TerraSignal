// 気象警報・注意報（Ｒ０６）: shows official values verbatim. 解除 and "no warning" are stated in words, never inferred or hidden.
export function WarningPayload({ p }: { p: any }) {
  return (
    <>
      {p.headline_text && <p><strong>見出し:</strong> {p.headline_text}</p>}
      {p.groups.map((g: any, gi: number) => (
        <section key={gi} aria-label={g.type}>
          <h3>{g.type}（{g.items.length} 区域）</h3>
          <table><thead><tr><th>区域</th><th>種別（コード）</th><th>発表形態</th><th>警戒レベル等</th><th>変化</th><th>範囲</th></tr></thead><tbody>
            {g.items.map((it: any, ii: number) => it.kinds.map((k: any, ki: number) => (
              <tr key={`${ii}-${ki}`}>
                {ki === 0 && <td rowSpan={it.kinds.length}>{it.area_name}<br /><span className="muted mono">{it.area_code}</span></td>}
                <td>{k.is_no_warning ? <span className="muted">発表なし</span> : <>{k.name}<span className="muted mono">（{k.code}）</span></>}</td>
                <td>{k.is_release ? <span className="release">解除</span> : k.is_no_warning ? "発表警報・注意報はなし" : k.status}</td>
                <td>{k.properties.flatMap((pr: any) => pr.significancies).map((s: any, i: number) => <div key={i}>{s.type}: {s.name}<span className="muted mono">（{s.code}）</span></div>)}{k.addition_notes.map((n: string, i: number) => <div key={i} className="muted">{n}</div>)}</td>
                {ki === 0 && <td rowSpan={it.kinds.length}>{it.change_status ?? "—"}</td>}
                {ki === 0 && <td rowSpan={it.kinds.length}>{it.full_status ?? "—"}</td>}
              </tr>)))}
          </tbody></table>
        </section>))}
      {p.comments.length > 0 && <section><h3>補足情報</h3>{p.comments.map((c: any, i: number) => <p key={i}><strong>{c.type}</strong><br />{c.text}</p>)}</section>}
      {p.offices.length > 0 && <section><h3>関係機関</h3><ul>{p.offices.map((o: any, i: number) => <li key={i}>{o.type}: {o.text}</li>)}</ul></section>}
    </>
  );
}
