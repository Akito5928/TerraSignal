import { test } from "node:test";
import assert from "node:assert/strict";
import { formatSourceTime, statusLabel, freshnessMessage, rankCell, formatBytes, routeLabel } from "./format.ts";

test("source times are shown in JST with the published precision", () => {
  assert.equal(formatSourceTime({ raw: "2025-10-27T12:00:00+09:00", utc: "2025-10-27T03:00:00Z", precision: "second" }), "2025/10/27 12:00:00 (JST)");
  assert.equal(formatSourceTime({ raw: "2025-10-27T12:00:00+09:00", utc: "2025-10-27T03:00:00Z", precision: "minute" }), "2025/10/27 12:00 (JST)");
  assert.equal(formatSourceTime({ raw: "2025-10-27", utc: null, precision: "day" }), "2025-10-27（時差の記載なし）");
  assert.equal(formatSourceTime({ raw: "2025-10-27T00:00:00Z", utc: "2025-10-27T00:00:00Z", precision: "day" }), "2025/10/27 (JST)");
  assert.equal(formatSourceTime(null), "—");
});
test("training, test and unknown statuses are never presented as live", () => {
  assert.equal(statusLabel("通常").live, true);
  for (const s of ["訓練", "試験", "不明", null]) assert.equal(statusLabel(s).live, false);
  assert.match(statusLabel("訓練").text, /実際の情報ではありません/);
});
test("freshness wording never implies 'no warnings' when data is stale or unknown", () => {
  for (const s of ["stale", "unknown"]) { const m = freshnessMessage(s); assert.equal(m.level, "warn"); assert.match(m.text, /意味しません/); }
  assert.equal(freshnessMessage("fresh").level, "ok");
});
test("rank cells keep verbatim values and visible 値なし conditions", () => {
  assert.equal(rankCell({ element: "PossibilityRankOfWarning", ref_id: "1", attributes: { type: "x" }, text: "高" }), "高");
  assert.equal(rankCell({ element: "PossibilityRankOfWarning", ref_id: "1", attributes: { condition: "値なし" }, text: "" }), "（値なし）");
  assert.equal(rankCell(undefined), "—");
});
test("misc labels", () => { assert.equal(formatBytes(1536), "1.5 KiB"); assert.match(routeLabel("unsupported_product"), /原本のみ/); });
