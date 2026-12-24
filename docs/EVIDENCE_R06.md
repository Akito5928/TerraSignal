# Evidence for the 気象警報・注意報（Ｒ０６）body parser

| Fact used in code | Source |
|---|---|
| Kind/Status domain (発表, 継続, 特別警報から危険警報, 特別警報から警報, 特別警報から注意報, 危険警報から警報, 危険警報から注意報, 警報から注意報, 解除, 発表警報・注意報はなし) | JMA 解説資料 "気象警報・注意報（Ｒ０６）" §3-2-1-1-1 (Phase 0 explanatory ZIP, `jmaxml_20261209_Manual(pdf).zip`) |
| 解除 = a kind issued in the previous message is no longer issued anywhere in the area; "no warning" Kind has no Name/Code/Condition | same, §3-2-1-1-1 explanation 1-3 |
| ChangeStatus, FullStatus, EditingMark domains; omitted when Status is "発表警報・注意報はなし" | same, §3-2-1-1-3..5 |
| "Previous message" = same Control/Title + Control/Status + Control/EditorialOffice, ordered by Head/ReportDateTime | same, "本資料中で用いる用語について" |
| Warning section types (5, incl. 高潮予報区間) | same, §2-8-2 |
| Warning level is carried in the Kind name/code (レベル３大雨警報 …) and in Property/SignificancyPart/Base/Significancy (type, Name, Code) | same + official samples |
| Seven Titles, InfoKind 気象警報・注意報, InfoKindVersion 1.5_0, Status 通常, InfoType 発表 only in samples | 784 official samples of 2025-12-17 (`SampleXml_Weather warning, advisory, etc_20251217.zip`); 384 are R06 warnings |
| Observed in samples (not an exhaustive domain): only Kind/Status 発表 and 発表警報・注意報はなし; no 解除 sample exists, so release handling rests on the document and a synthetic test | sample scan |

Not modelled yet: Addition/Property quantity semantics beyond the preserved raw XML, LastKind semantics beyond name/code, aggregated-report messages (集約通報, VPWS50).

## Time series (VPWP50) and early caution (VPFD61)
| Fact used in code | Source |
|---|---|
| "Previous message" for 気象警報・注意報時系列情報（Ｒ０６）= same Title + Status + EditorialOffice, ordered by ReportDateTime | 解説資料 "気象警報・注意報時系列情報（Ｒ０６）", terminology section |
| 修正発表 is transmitted as InfoType 発表 with an updated ReportDateTime (TargetDateTime unchanged); InfoType is 発表 or 訂正; EventID and Serial are always empty tags | same, §2-2..2-6 |
| TimeDefine (timeId, DateTime, Duration, Name); values refer to timeId through refID | same, §3-1-1-1 |
| 早期注意情報（明後日まで）: InfoKind 警報級の可能性（明日まで）, InfoKindVersion 1.5_0; legacy 警報級の可能性（明日まで）1.2_0 keeps its structure but no longer carries values; InfoType may be 発表, 訂正 or 遅延; EventID/Serial/Headline empty | 解説資料 "警報級の可能性（明日まで）／早期注意情報（明後日まで）" |
| No "previous message" definition exists for VPFD61, so the general FAQ rule (Title + EditorialOffice + Status, latest DateTime) is used | same (absence) + JMA FAQ |
| Value domains seen: Parts (8 + PossibilityRankOfWarningPart), Duration PT3H/PT6H/PT12H/PT18H/PT24H, ranks 高/中/なし, condition 値なし | 400 official samples of 2025-12-17 |
