#!/usr/bin/env python3
"""Import human pair decisions and score saved predictions without model reruns."""
from __future__ import annotations

import argparse
from collections import Counter
import json
import math
from pathlib import Path

from short_fragment_batch import digest, file_record, read, stamp, validate_inputs, write


DECISIONS = {"merge", "keep_separate", "reject_mixed", "uncertain", "pending"}
SCORED = {"merge", "keep_separate", "reject_mixed"}
PROFILES = ("m4_context", "left_only")
POLICY_NAMES = {
    "current_drop": "目前不合併",
    "rules_020": "保守規則（間隔 ≤0.2 秒）",
    "rules_100": "同條件規則（間隔 ≤1 秒）",
    "smart_100": "Smart Turn＋共同限制",
    "rules_plus_smart": "保守規則或 Smart Turn",
}


def index_unique(rows, name):
    if not isinstance(rows, list):
        raise ValueError(f"{name} must be a list")
    result = {}
    for row in rows:
        if not isinstance(row, dict) or not isinstance(row.get("id"), str):
            raise ValueError(f"Invalid {name} row")
        if row["id"] in result:
            raise ValueError(f"Duplicate {name} ID: {row['id']}")
        result[row["id"]] = row
    return result


def validate_review(review, manifest_hash, sample_ids):
    if (not isinstance(review, dict) or type(review.get("schema_version")) is not int
            or review["schema_version"] != 1):
        raise ValueError("Unsupported human-review schema")
    if review.get("manifest_sha256") != manifest_hash:
        raise ValueError("Human review belongs to a different manifest")
    rows = index_unique(review.get("reviews"), "review")
    if len(sample_ids) != len(set(sample_ids)) or set(rows) != set(sample_ids):
        raise ValueError("Review IDs must exactly match the registered sample")
    for row in rows.values():
        decision = row.get("decision")
        if not isinstance(decision, str) or decision not in DECISIONS:
            raise ValueError(f"Invalid decision: {row['id']}")
        if not {"start_seconds", "end_seconds", "notes"} <= row.keys():
            raise ValueError(f"Missing review fields: {row['id']}")
        if not isinstance(row["notes"], str):
            raise ValueError(f"Notes must be text: {row['id']}")
        start, end = row["start_seconds"], row["end_seconds"]
        if start is None and end is None:
            continue
        if (any(type(x) not in (int, float) or not math.isfinite(x) for x in (start, end))
                or not 0 <= start < end):
            raise ValueError(f"Invalid crop boundaries: {row['id']}")
    return rows


def guard_reasons(candidate):
    """Explain saved guards; do not use these descriptions to change predictions."""
    left, right = candidate["parts"]
    reasons = []
    if left["speaker"] != right["speaker"]:
        reasons.append("different_m4_labels")
    if left.get("overlap") or right.get("overlap"):
        reasons.append("m4_overlap_flag")
    if candidate["gap_seconds"] < -1e-6:
        reasons.append("negative_gap")
    if candidate["detected_intrusions"]:
        reasons.append("other_m4_label_in_span")
    if sum(t["endSeconds"] - t["startSeconds"] for t in (left, right)) < 1:
        reasons.append("combined_turn_duration_below_1s")
    return reasons


def score(rows, profile, policy):
    result = {key: [] for key in ("true_positive_ids", "false_positive_ids",
                                  "false_negative_ids", "true_negative_ids", "unscored_ids")}
    for row in rows:
        decision = row["human_review"]["decision"]
        if decision not in SCORED:
            result["unscored_ids"].append(row["id"])
            continue
        positive = decision == "merge"
        proposed = row["predictions"][profile]["policies"][policy]
        key = ("true_positive_ids" if positive else "false_positive_ids") if proposed else (
            "false_negative_ids" if positive else "true_negative_ids")
        result[key].append(row["id"])
    tp, fp, fn, tn = (len(result[key + "_ids"]) for key in
                      ("true_positive", "false_positive", "false_negative", "true_negative"))
    fp_ids = set(result["false_positive_ids"])
    result.update(true_positive=tp, false_positive=fp, false_negative=fn, true_negative=tn,
                  scored_pairs=tp + fp + fn + tn, proposed_scored_pairs=tp + fp,
                  precision=tp / (tp + fp) if tp + fp else None,
                  recall=tp / (tp + fn) if tp + fn else None,
                  false_positive_decisions=dict(Counter(r["human_review"]["decision"]
                      for r in rows if r["id"] in fp_ids)))
    return result


def assess(manifest, candidates, predictions, reviews):
    candidate_by_id = index_unique(candidates, "candidate")
    prediction_by_id = index_unique(predictions, "prediction")
    if set(candidate_by_id) != set(prediction_by_id):
        raise ValueError("Prediction population differs from candidates")
    selected = {c["id"] for c in candidates if c["selected_for_review"]}
    if selected != set(manifest["review_sample_ids"]) or set(reviews) != selected:
        raise ValueError("Review selection differs from manifest")
    if set(manifest["policies"]) != set(POLICY_NAMES):
        raise ValueError("Unsupported policy set")
    rows = []
    for identifier in manifest["review_sample_ids"]:
        c, p = candidate_by_id[identifier], prediction_by_id[identifier]
        if c["case_id"] != p["case_id"]:
            raise ValueError(f"Prediction case mismatch: {identifier}")
        for profile in PROFILES:
            saved = p[profile]["policies"]
            if set(saved) != set(POLICY_NAMES) or any(type(v) is not bool for v in saved.values()):
                raise ValueError(f"Invalid saved policy decisions: {identifier}")
        rows.append(dict(id=identifier, case_id=c["case_id"], start_seconds=c["start_seconds"],
                         end_seconds=c["end_seconds"], gap_seconds=c["gap_seconds"],
                         human_review=reviews[identifier],
                         deployment_guards_pass=c["deployment_guards_pass"],
                         guard_reasons=guard_reasons(c),
                         original_proxy_category=c["category"],
                         original_proxy_decision=c["proxy_decision"],
                         reference_cues=c["reference_cues"],
                         context_reference_speakers=c["context_reference_speakers"],
                         predictions={profile: p[profile] for profile in PROFILES}))
    rows.sort(key=lambda r: (r["case_id"], r["start_seconds"], r["id"]))
    positives = [r for r in rows if r["human_review"]["decision"] == "merge"]
    eligible = [r for r in positives if r["deployment_guards_pass"]]
    blocked = [r for r in positives if not r["deployment_guards_pass"]]
    subsets = {"all_reviewed": rows, **{case: [r for r in rows if r["case_id"] == case]
                for case in sorted({r["case_id"] for r in rows})}}
    return dict(schema_version=1, created_at=stamp(), dataset_split="calibration_only",
                review_counts=dict(Counter(r["human_review"]["decision"] for r in rows)),
                boundary_labels_supplied=sum(r["human_review"]["start_seconds"] is not None for r in rows),
                human_positive_count=len(positives), guard_eligible_positive_ids=[r["id"] for r in eligible],
                guard_blocked_positive_ids=[r["id"] for r in blocked],
                guard_blocked_reason_counts=dict(Counter(reason for r in blocked for reason in r["guard_reasons"])),
                metrics={profile: {name: {policy: score(subset, profile, policy) for policy in POLICY_NAMES}
                                   for name, subset in subsets.items()} for profile in PROFILES},
                rows=rows,
                limitations=["Only the registered stratified sample is human-scored; not a population error estimate.",
                             "Human pair decisions do not relabel speakers or verify acoustic crop boundaries.",
                             "Pairs are independent; merge decisions do not authorize transitive group assembly.",
                             "No thresholds tuned, model inference rerun, or production pipeline changed."])


def percentage(value):
    return "—" if value is None else f"{value:.1%}"


def render_report(result):
    counts = result["review_counts"]
    lines = ["# 短片段 Batch 1：人工覆核評估", "",
             f"已匯入 {len(result['rows'])} 筆。可合併 {counts.get('merge', 0)} 筆、維持分開 {counts.get('keep_separate', 0)} 筆、"
             f"不同角色／重疊不合併 {counts.get('reject_mixed', 0)} 筆、尚未確定 {counts.get('uncertain', 0) + counts.get('pending', 0)} 筆。", "",
             f"已填裁切起訖 {result['boundary_labels_supplied']} 筆。空白時間不會由字幕或 M4 邊界代填；合併判斷不等於裁切或訓練匯出已驗收。", "",
             "使用原本保存的模型輸出與固定策略重新計分；本次人工判斷優先於字幕推導分類。原始實驗與正式資料維持原樣。", ""]
    for profile, name in (("m4_context", "M4 累積上下文"), ("left_only", "前段單獨輸入（敏感度比較）")):
        lines += [f"## {name}", "", "| 策略 | 提議合併 | 正確合併 | 錯誤合併 | 漏掉可合併 | 合併精確率 | 找回比例 |",
                  "|---|---:|---:|---:|---:|---:|---:|"]
        for policy, label in POLICY_NAMES.items():
            m = result["metrics"][profile]["all_reviewed"][policy]
            lines.append(f"| {label} | {m['proposed_scored_pairs']} | {m['true_positive']} | {m['false_positive']} | "
                         f"{m['false_negative']} | {percentage(m['precision'])} | {percentage(m['recall'])} |")
        lines += [""]
    lines += ["## 漏失拆解與錯誤", "",
              f"{result['human_positive_count']} 筆人工可合併中，{len(result['guard_eligible_positive_ids'])} 筆通過共同限制，"
              f"{len(result['guard_blocked_positive_ids'])} 筆被擋下。被擋下者不算 Smart Turn 本身的分類錯誤。", ""]
    reason_names = {"different_m4_labels": "兩段 M4 說話者標籤不同", "m4_overlap_flag": "M4 標示重疊",
                    "negative_gap": "時間重疊", "other_m4_label_in_span": "範圍內有其他 M4 標籤（可包含後段）",
                    "combined_turn_duration_below_1s": "兩段語音長度相加仍不足 1 秒"}
    for reason, count in result["guard_blocked_reason_counts"].items():
        lines.append(f"- {reason_names[reason]}：{count} 筆。")
    lines += ["", "以上原因可重疊；不應為找回這些片段直接解除說話者限制。較長的連續候選與 M4 說話者邊界需要另外驗證。", "",
              "Smart Turn（M4 上下文）的結果：", ""]
    by_id = {r["id"]: r for r in result["rows"]}
    main = result["metrics"]["m4_context"]["all_reviewed"]["smart_100"]
    eligible_misses = set(main["false_negative_ids"]) & set(result["guard_eligible_positive_ids"])
    lines += [f"通過共同限制後，Smart Turn 找到 {main['true_positive']} 筆可合併，另漏掉 {len(eligible_misses)} 筆。", ""]
    for identifier in main["false_positive_ids"]:
        r = by_id[identifier]
        lines.append(f"- `{identifier}`，{r['start_seconds']:.3f}–{r['end_seconds']:.3f} 秒；人工為 `{r['human_review']['decision']}`，"
                     f"原參考分類為 `{r['original_proxy_category']}`。")
    lines += ["", "`keep_separate` 只表示不合併，不能自動當成新的人工說話者／重疊標註。", ""]
    anchor = by_id.get("case-001-turn-0014-turn-0015")
    if anchor:
        lines += ["## 原先提出的「まあいい」", "", f"人工判斷：`{anchor['human_review']['decision']}`。", ""]
        for profile in PROFILES:
            p = anchor["predictions"][profile]
            lines.append(f"- `{profile}`：完成機率 {p['probability_complete']:.6f}，"
                         f"{'提議合併' if p['policies']['smart_100'] else '不合併'}。")
        lines += ["", f"累積上下文的原參考說話者：{', '.join(anchor['context_reference_speakers'])}。"
                  "單一正確提案不能證明模型已可靠救回整句；裁切仍需另外核定。", ""]
    lines += ["## 逐筆記錄", "", "時間欄是既有 M4 候選範圍，並非新人工裁切邊界。完整機率、備註、限制原因及逐策略錯誤 ID 保存在 assessment.json。", "",
              "| 樣本 | 候選範圍（秒） | 人工判斷 | 共同限制 | Smart Turn 上下文 | Smart Turn 單段 |",
              "|---|---|---|---|---|---|"]
    for r in result["rows"]:
        yes = lambda profile: "合併" if r["predictions"][profile]["policies"]["smart_100"] else "不合併"
        lines.append(f"| {r['id']} | {r['start_seconds']:.3f}–{r['end_seconds']:.3f} | {r['human_review']['decision']} | "
                     f"{'通過' if r['deployment_guards_pass'] else '未通過'} | {yes('m4_context')} | {yes('left_only')} |")
    lines += ["", "## 解讀限制", "",
              "這是 37 筆分層抽樣的校準結果，不能推算全部 451 筆的錯誤率，也不是獨立測試集驗收。模型完成機率不是同說話者機率或合併正確率。", "",
              "此次只保存覆核與評估；未產生訓練裁切、未重新執行 M5/M6，也沒有啟用正式 M4b。", "",
              "來源與評估檔案的 SHA-256、輸入核對結果與執行腳本版本見 provenance.json。", ""]
    return "\n".join(lines)


def import_review(directory, review_path, output):
    directory, review_path, output = directory.resolve(), review_path.resolve(), output.resolve()
    if output.exists():
        raise ValueError("Use a new output directory; reviews are never overwritten")
    source_bytes = review_path.read_bytes()
    review = json.loads(source_bytes.decode("utf-8-sig"))
    manifest = read(directory / "manifest.json")
    if manifest.get("dataset_split") != "calibration_only":
        raise ValueError("Only calibration experiments are supported")
    inputs = [file_record(directory / name) for name in
              ("manifest.json", "candidates.json", "results.json", "frozen-inputs.json")]
    hashes = {Path(r["path"]).name: r["sha256"] for r in inputs}
    frozen = read(directory / "frozen-inputs.json")
    if ({Path(r["path"]).name for r in frozen} != {"manifest.json", "candidates.json"}
            or len(frozen) != 2):
        raise ValueError("Invalid experiment freeze record")
    for record in frozen:
        if hashes[Path(record["path"]).name] != record["sha256"]:
            raise ValueError("Frozen experiment has changed")
    predictions = read(directory / "results.json")
    if (predictions["manifest_sha256"] != hashes["manifest.json"]
            or predictions["candidates_sha256"] != hashes["candidates.json"]):
        raise ValueError("Predictions belong to different experiment inputs")
    reviews = validate_review(review, hashes["manifest.json"], manifest["review_sample_ids"])
    result = assess(manifest, read(directory / "candidates.json"), predictions["predictions"], reviews)
    verified = validate_inputs(manifest)
    # Check the small scoring inputs again before publishing the derived artifacts.
    if any(digest(r["path"]) != r["sha256"] for r in inputs) or review_path.read_bytes() != source_bytes:
        raise ValueError("Inputs changed during scoring")
    output.mkdir(parents=True)
    (output / "source-review.json").write_bytes(source_bytes)
    write(output / "assessment.json", result)
    (output / "report.md").write_text(render_report(result), encoding="utf-8")
    write(output / "provenance.json", dict(schema_version=1, imported_at=stamp(),
          original_review_path=str(review_path), source_review=file_record(output / "source-review.json"),
          experiment_inputs=inputs, verified_source_model_files=verified, evaluator=file_record(__file__),
          helper_script=file_record(Path(__file__).with_name("short_fragment_batch.py")),
          artifacts=[file_record(output / name) for name in ("assessment.json", "report.md")],
          model_inference_rerun=False, thresholds_changed=False, production_changed=False))
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--directory", type=Path, required=True)
    parser.add_argument("--review", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    result = import_review(args.directory, args.review, args.output)
    print(json.dumps(dict(output=str(args.output.resolve()), review_counts=result["review_counts"],
                          boundary_labels_supplied=result["boundary_labels_supplied"],
                          metrics=result["metrics"]["m4_context"]["all_reviewed"]), ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
