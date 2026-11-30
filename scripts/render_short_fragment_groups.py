#!/usr/bin/env python3
"""Render the batch-2 listening queue and diagnostic report (no inference)."""
import argparse
import json
from pathlib import Path

from short_fragment_batch import digest, file_record, read, write


NAMES = {"local": "現行 M4", "official_regular": "官方 regular",
         "official_exclusive_with_regular_overlap_veto": "官方 exclusive＋regular 重疊阻擋"}


def label(key):
    backend, gap = key.rsplit("_gap", 1)
    return f"{NAMES[backend]}，間隔 ≤{gap} 秒"


def report(root, result, samples, candidates):
    lines = ["# 短片段 Batch 2：M4 與多片段整合診斷", "",
             "兩個案例已使用各自相同的基準音訊，重新執行官方 Community-1。候選建構已完成；整段人工覆核與精確裁切尚未完成。", "",
             "## 本批做了什麼", "",
             "- 重用 Batch 1 的原始 M4、音訊、既有排除區與人工配對判斷；原檔維持不變。",
             "- 使用同一套本機官方模型／設定，CPU 執行、無說話者數量限制。M5／M6 與 Smart Turn 沒有重跑。",
             "- 比較現行 M4、官方 regular、官方 exclusive 三種切分；exclusive 一律保留 regular 的實際重疊區阻擋。",
             "- 每種切分固定比較 0.2 秒與 1 秒間隔，最多 20 秒；先建構連續同標籤群組，再檢查累計語音至少 1 秒。停頓不計入語音長度。",
             "- 重疊區與既有排除區是硬邊界。群組保留原始連續音訊，不把多段音訊直接拼接。",
             "- 字幕／人工判斷不參與候選生成。候選完成後才附上參考資訊並核對上一批判斷。", "",
             "## 固定輸入與執行", "",
             "| 案例 | 現行 M4 段數 | 官方 regular 段數 | 官方 exclusive 段數 | 官方執行秒數 |",
             "|---|---:|---:|---:|---:|"]
    for case, stats in result["statistics"].items():
        provenance = read(root / "references" / case / "provenance.json")
        lines.append(f"| {case} | {stats['local_gap0.2']['turns']} | {provenance['regular_turn_count']} | "
                     f"{provenance['exclusive_turn_count']} | {provenance['elapsed_seconds']:.1f} |")
    lines += ["", f"前置規格 SHA-256：`{result['protocol_sha256']}`。", "",
              "舊 case-001 官方結果的音訊雜湊與本次基準不同，本批沒有混用。兩個新官方結果均核對音訊 SHA-256，且模型／設定樹雜湊相同。", "",
              "## 上一批 37 筆配對的涵蓋情況", "",
              "以下計算是否有一個候選同時涵蓋配對的兩段（每段至少 80%）。這只是時間涵蓋診斷，**不是整段合併正確率，也不是訓練素材驗收**。", "",
              "| 切分與策略 | 群組數 | 涵蓋可合併配對／15 | 涵蓋應分開配對／22 | 其中不同角色／重疊／2 | 找回原先被擋配對／10 |",
              "|---|---:|---:|---:|---:|---:|"]
    blocked = {r["id"] for r in result["blocked_positive_diagnostics"]}
    for key, scores in result["pair_diagnostics"].items():
        backend, gap = key.rsplit("_gap", 1)
        count = sum(g["backend"] == backend and g["gap_seconds"] == float(gap) for g in candidates)
        rescued = sum(r["id"] in blocked and r["jointly_enclosed"] for r in scores["rows"])
        lines.append(f"| {label(key)} | {count} | {scores['positive_pairs_enclosed']} | {scores['negative_pairs_enclosed']} | "
                     f"{scores['mixed_pairs_enclosed']} | {rescued} |")
    lines += ["", "涵蓋應分開配對表示候選違反既有分開判斷；沒有碰到這 22 筆也不代表其他群組安全。相鄰配對可能共用片段，不能把配對數當成獨立句數或救回素材數。", "",
              "## 原先被擋下的 10 筆", "",
              "說話者標籤數只計算原配對範圍內的模型輸出，不是新的人工角色判定。兩套模型的 speaker 編號不能直接互相比較。", "",
              "| 配對 | 現行標籤數 | 官方 regular 標籤數 | 現行 1 秒群組涵蓋 | 官方 regular 1 秒群組涵蓋 |",
              "|---|---:|---:|---|---|"]
    for row in result["blocked_positive_diagnostics"]:
        lines.append(f"| {row['id']} | {len(row['backends']['local']['speakers'])} | "
                     f"{len(row['backends']['official_regular']['speakers'])} | "
                     f"{'是' if row['matching_groups']['local_gap1.0'] else '否'} | "
                     f"{'是' if row['matching_groups']['official_regular_gap1.0'] else '否'} |")
    lines += ["", "## 整段覆核", "",
              f"已建立 **{len(samples)} 個不重複試聽範圍**，涵蓋預定的 {len(result['focused_pair_ids'])} 筆重點配對：10 筆被擋下的可合併配對、"
              "「まあいい」、2 筆 Smart Turn 誤合併、2 筆不同角色／重疊對照。", "",
              "試聽頁為 review.html。每張卡提供整段原音、前後各 2 秒上下文、原切分／官方切分對照，以及全新整段判斷欄。"
              "初始狀態全部待覆核；不繼承上一批的 merge 決定。模型資訊與舊判斷預設折疊。", "",
              "| 覆核範圍 | 秒數 | 用途 | 涵蓋重點配對數 |",
              "|---|---:|---|---:|"]
    for g in samples:
        lines.append(f"| {g['case_id']} {g['start_seconds']:.3f}–{g['end_seconds']:.3f} | "
                     f"{g['end_seconds']-g['start_seconds']:.3f} | {g['review_purpose']} | {len(g['seed_pair_ids'])} |")
    lines += ["", "`whole_candidate` 是同標籤候選；`label_conflict_or_short_island` 是標籤衝突或過短的診斷範圍；"
              "`pair_context_only` 是無安全擴張範圍的對照。後兩者不會因顯示在頁面上就變成可匯出的素材。", "",
              "## 判讀與下一個門檻", "",
              "模型在幾十毫秒內反覆換標籤，可能造成完整語音碎裂；官方對照可用來定位哪些區域改善、哪些仍然不穩定。"
              "這不表示可把所有短暫換人都抹平。連續多段也可能跨越真正的說話者或句子邊界。", "",
              "本批尚不啟用正式自動整合。先覆核整段範圍；若需修正 M4，須使用本批輸出定位重建／聚類問題，"
              "並以固定策略另做獨立樣本驗證。聲學裁切邊界與 M8 對齊仍是後續驗收項目。", "",
              "所有比較限於校準案例。沒有新增 DER／CER 結論、沒有完整 M7 或 locked-test 驗收，也沒有聲稱節省 M5／M6 時間。", "",
              "機器可讀資料：protocol.json、candidates.json、results.json、review-samples.json；來源與產物雜湊在 analysis-provenance.json 與 review-assets.json。", ""]
    return "\n".join(lines)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--directory", type=Path, required=True)
    root = parser.parse_args().directory.resolve()
    provenance = read(root / "analysis-provenance.json")
    for r in provenance["artifacts"]:
        if digest(r["path"]) != r["sha256"]:
            raise ValueError("Analysis artifact changed")
    result, samples, candidates = [read(root / name) for name in ("results.json", "review-samples.json", "candidates.json")]
    template = Path(__file__).with_name("short_fragment_group_review.html")
    payload = json.dumps(dict(protocol_sha256=result["protocol_sha256"], samples_sha256=digest(root / "review-samples.json"),
                              samples=samples), ensure_ascii=False).replace("<", "\\u003c")
    (root / "review.html").write_text(template.read_text(encoding="utf-8").replace("__PAYLOAD__", payload), encoding="utf-8")
    (root / "report.md").write_text(report(root, result, samples, candidates), encoding="utf-8")
    write(root / "review-assets.json", dict(renderer=file_record(__file__), template=file_record(template),
          artifacts=[file_record(root / name) for name in ("review.html", "report.md")],
          audio=[file_record(p) for p in sorted((root / "clips").glob("*.wav"))]))
    print(f"Rendered {len(samples)} review groups: {root / 'review.html'}")


if __name__ == "__main__":
    main()
