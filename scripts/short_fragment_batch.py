#!/usr/bin/env python3
"""Offline, non-mutating short-fragment experiment over explicit calibration runs.

Prepare freezes samples and policies BEFORE inference. Annotation-derived labels
are proxies, never human-approved merge decisions. No model downloads occur here.
"""
from __future__ import annotations

import argparse
from collections import Counter
from datetime import datetime, timezone
import hashlib
import importlib.metadata
import json
import math
import os
from pathlib import Path
import platform
import statistics
import sys
import time


MODEL_HASH = "2bb026316b14a660486a75b1733cd3fbab8c2fd0314dc9af7be49f8cca967e4f"
SAMPLE_QUOTAS = {"same_cue_fragment": 6, "cross_speaker": 4,
                 "overlap": 3, "complete_short_candidate": 4, "uncertain": 3}
POLICIES = {
    "current_drop": "No pair assembly; raw turns below 1 second are skipped.",
    "rules_020": "Same M4 speaker, no detected overlap/intrusion, gap <= 0.2 s.",
    "rules_100": "Matched-window control: same guards, gap <= 1.0 s.",
    "smart_100": "Same guards and 1.0 s window; completion probability <= 0.5.",
    "rules_plus_smart": "rules_020 OR smart_100; checks whether model expands recall.",
}


def read(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def write(path, data):
    Path(path).write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")


def digest(path):
    h = hashlib.sha256()
    with Path(path).open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            h.update(block)
    return h.hexdigest()


def stamp():
    return datetime.now(timezone.utc).isoformat()


def overlap(a, b, c, d):
    return max(0.0, min(b, d) - max(a, c))


def duration(t):
    return t["endSeconds"] - t["startSeconds"]


def file_record(path):
    path = Path(path).resolve()
    return dict(path=str(path), sha256=digest(path), size_bytes=path.stat().st_size)


def validate_inputs(manifest):
    records = manifest["input_files"] + manifest["model_files"]
    for item in records:
        if digest(item["path"]) != item["sha256"]:
            raise ValueError(f"Frozen input changed: {item['path']}")
    return len(records)


def cue_speakers(cue, names):
    if "referenceSpeakers" in cue:
        return set(cue["referenceSpeakers"])
    name = names.get(cue.get("speakerId"), "")
    if not name or "excl" in name.lower() or cue.get("backgroundSpeakerUnclear"):
        return set()
    return set(name.split("+"))


def normalized_reference_cues(labels):
    """Use the frozen M7 labels, not an incomplete editable annotation draft."""
    result = []
    for cue in labels["transcript_segments"]:
        speakers = sorted({t["speaker"] for t in labels["speaker_turns"]
                           if overlap(cue["start_seconds"], cue["end_seconds"],
                                      t["start_seconds"], t["end_seconds"]) > 0.03})
        result.append(dict(id=cue["id"], startSeconds=cue["start_seconds"],
                           endSeconds=cue["end_seconds"], text=cue["text"],
                           referenceSpeakers=speakers))
    return result


def reference_info(turn, cues, names):
    matches = [(overlap(turn["startSeconds"], turn["endSeconds"],
                        cue["startSeconds"], cue["endSeconds"]), cue) for cue in cues]
    matches = [(amount, cue) for amount, cue in matches if amount > 0.03]
    if not matches:
        return None
    amount, cue = max(matches, key=lambda pair: pair[0])
    return dict(cue_id=cue["id"], text=cue["text"],
                speakers=sorted(cue_speakers(cue, names)),
                turn_coverage=amount / duration(turn),
                cue_coverage=amount / duration(cue))


def candidate(case, turns, index, cues, names, exclusions):
    left, right = turns[index:index + 2]
    start, end = left["startSeconds"], max(left["endSeconds"], right["endSeconds"])
    gap = right["startSeconds"] - left["endSeconds"]
    if not (-0.5 <= gap <= 1.0 and end - start <= 20 and
            min(duration(left), duration(right)) < 1):
        return None
    if any(overlap(start, end, x["start_seconds"], x["end_seconds"]) > 0 for x in exclusions):
        return None
    refs = [reference_info(t, cues, names) for t in (left, right)]
    related = [cue for cue in cues if overlap(start, end, cue["startSeconds"], cue["endSeconds"]) > 0.03]
    reference_speakers = sorted(set().union(*(cue_speakers(cue, names) for cue in related)))
    ref_overlap = any(len(cue_speakers(cue, names)) > 1 for cue in related)
    intrusive = [t["id"] for t in turns if t["speaker"] != left["speaker"] and
                 overlap(start, end, t["startSeconds"], t["endSeconds"]) > 0.02]
    model_overlap = left.get("overlap", False) or right.get("overlap", False) or gap < -1e-6
    same_cue = (all(refs) and refs[0]["cue_id"] == refs[1]["cue_id"] and
                all(r["turn_coverage"] >= 0.8 and len(r["speakers"]) == 1 for r in refs)
                and len(reference_speakers) == 1)
    complete_short = any(duration(t) < 1 and r and r["cue_coverage"] >= 0.75 and
                         r["turn_coverage"] >= 0.8 and len(r["speakers"]) == 1
                         for t, r in zip((left, right), refs))
    if ref_overlap or model_overlap:
        category, proxy = "overlap", "do_not_merge"
    elif len(reference_speakers) > 1:
        category, proxy = "cross_speaker", "do_not_merge"
    elif same_cue:
        category, proxy = "same_cue_fragment", "merge_candidate"
    elif complete_short:
        category, proxy = "complete_short_candidate", "uncertain"
    else:
        category, proxy = "uncertain", "uncertain"

    # Only M4 evidence determines deployment-side context and guards. Never use
    # reference labels to choose inference audio or permit/forbid a policy merge.
    context_start = max(0.0, start - 0.15)
    context_turns = [left["id"]]
    cursor = index
    while cursor > 0:
        previous, current = turns[cursor - 1], turns[cursor]
        previous_gap = current["startSeconds"] - previous["endSeconds"]
        if (previous["speaker"] != left["speaker"] or not -1e-6 <= previous_gap <= 1.0
                or previous.get("overlap") or current.get("overlap")):
            break
        context_start = max(0.0, previous["startSeconds"] - 0.15)
        context_turns.insert(0, previous["id"])
        cursor -= 1
        if left["endSeconds"] - context_start >= 8:
            break
    boundary_end = left["endSeconds"] + max(0, min(0.2, gap / 2))
    context_start = max(context_start, boundary_end - 8)
    context_refs = [cue for cue in cues if overlap(context_start, boundary_end,
                                                cue["startSeconds"], cue["endSeconds"]) > 0.03]
    context_ref_speakers = sorted(set().union(*(cue_speakers(cue, names) for cue in context_refs)))
    guards = (left["speaker"] == right["speaker"] and not model_overlap and not intrusive
              and gap >= -1e-6 and duration(left) + duration(right) >= 1.0)
    return dict(id=f"{case}-{left['id']}-{right['id']}", case_id=case,
                parts=[left, right], gap_seconds=gap, start_seconds=start, end_seconds=end,
                detected_intrusions=intrusive, deployment_guards_pass=guards,
                category=category, proxy_decision=proxy,
                proxy_basis="Existing subtitle/speaker annotations; not direct merge review.",
                references=refs, reference_speakers=reference_speakers,
                reference_cues=related, context_turn_ids=context_turns,
                context_reference_speakers=context_ref_speakers,
                windows={"m4_context": [context_start, boundary_end],
                         "left_only": [max(0.0, start - 0.15), boundary_end]},
                human_review={"decision": "pending", "start_seconds": None,
                              "end_seconds": None, "notes": ""})


def prepare(args):
    root, output = args.calibration_root.resolve(), args.output.resolve()
    if output.exists():
        raise ValueError("Use a new output directory; frozen experiments are not overwritten.")
    model = args.model_directory.resolve() / "smart-turn-v3.2-cpu.onnx"
    if digest(model) != MODEL_HASH:
        raise ValueError("Unexpected Smart Turn v3.2 CPU model hash.")
    inputs, cases, population = [], [], []
    for case in ("case-001", "case-002"):
        baseline = root / "runs" / case / args.baseline_run
        paths = dict(audio=baseline / "inherited/audio.wav",
                     turns=baseline / "inherited/diarization.json",
                     labels=baseline / "evaluation/labels.json",
                     annotations=root / "video" / f"{case}.ja.annotations.json")
        extra = [baseline / "import-provenance.json", baseline / "database.sqlite",
                 baseline / "evaluation/m7-report.json"]
        extra += list((baseline / f"{case}-short-min1/stages").glob("*.json"))
        inputs.extend(file_record(p) for p in list(paths.values()) + extra)
        turns = sorted(read(paths["turns"]), key=lambda t: (t["startSeconds"], t["endSeconds"], t["id"]))
        labels = read(paths["labels"])
        cues = normalized_reference_cues(labels)
        names = {}
        for index in range(len(turns) - 1):
            item = candidate(case, turns, index, cues, names, labels["excluded_intervals"])
            if item:
                population.append(item)
        cases.append(dict(case_id=case, paths={key: str(path.resolve()) for key, path in paths.items()},
                          total_turns=len(turns), exclusions=labels["excluded_intervals"]))
    selected = []
    anchor = "case-001-turn-0014-turn-0015"
    for case in cases:
        for category, quota in SAMPLE_QUOTAS.items():
            eligible = [p for p in population if p["case_id"] == case["case_id"] and p["category"] == category]
            eligible.sort(key=lambda p: (p["id"] != anchor,
                                        hashlib.sha256(("batch1-v1:" + p["id"]).encode()).hexdigest()))
            selected.extend(p["id"] for p in eligible[:quota])
    if anchor not in selected:
        raise ValueError("The user-reported cue 16 must be included.")
    for p in population:
        p["selected_for_review"] = p["id"] in selected
        if p["id"] == anchor:
            p["user_reported_issue"] = "Lost prefix まあいい in reference cue 16; user identified 44.603–48.943."
            p["human_review"].update(notes="User confirmed the lost prefix. Exact merge decision and audio boundaries still require direct review.")
            p["human_review"]["boundary_status"] = "needs_listening"
    output.mkdir(parents=True)
    model_files = [file_record(p) for p in args.model_directory.iterdir() if p.is_file()]
    manifest = dict(schema_version=1, created_at=stamp(), experiment="short-fragment-batch1",
                    dataset_split="calibration_only", input_files=inputs, model_files=model_files,
                    reference_source="Frozen evaluation/labels.json; editable annotations are hashed only, not used for scoring.",
                    model_path=str(model), cases=cases, sample_quotas=SAMPLE_QUOTAS,
                    review_sample_ids=selected, policies=POLICIES,
                    preregistration=dict(max_pair_gap_seconds=1.0, max_pair_span_seconds=20,
                        minimum_raw_turn_seconds=1.0, conservative_gap_seconds=0.2,
                        floating_point_gap_tolerance_seconds=1e-6,
                        model_completion_threshold=0.5, threshold_source="Official predict_endpoint default; no sweep.",
                        endpoint_silence_seconds="min(0.2, gap/2); no right-part audio for non-overlap pairs",
                        context="Preceding contiguous same-M4-speaker turns with gaps <=1s; maximum 8s.",
                        inference_profiles=["m4_context", "left_only"],
                        limitations=["Pairs evaluated independently, not recursively merged groups.",
                                     "Proxy labels are not human-approved training boundaries.",
                                     "Subtitle timing is coarse; complete-short status is provisional.",
                                     "Complete short utterances do not imply a mandatory split.",
                                     "No ASR, speaker model, acoustic aligner, or M7 workers rerun."]),
                    preparation_script=file_record(__file__))
    write(output / "manifest.json", manifest)
    write(output / "candidates.json", population)
    write(output / "frozen-inputs.json", [file_record(output / name) for name in ("manifest.json", "candidates.json")])
    print(json.dumps(dict(output=str(output), candidates=len(population), review_samples=len(selected),
                          categories=dict(Counter(p["category"] for p in population))), indent=2))


def policies(item, probability):
    guard = item["deployment_guards_pass"]
    short_gap = item["gap_seconds"] <= 0.2
    return dict(current_drop=False, rules_020=guard and short_gap, rules_100=guard,
                smart_100=guard and probability <= 0.5,
                rules_plus_smart=guard and (short_gap or probability <= 0.5))


def aggregate(candidates, predictions, profile):
    by_id = {p["id"]: p for p in predictions}
    result = {}
    for policy in POLICIES:
        counts = Counter()
        rescued = {}
        for c in candidates:
            yes = by_id[c["id"]][profile]["policies"][policy]
            counts["pairs"] += 1
            counts["merged_pairs"] += int(yes)
            if c["proxy_decision"] == "merge_candidate":
                counts["proxy_positive_pairs"] += 1
                counts["proxy_positive_merged"] += int(yes)
                if yes:
                    for t in c["parts"]:
                        if duration(t) < 1:
                            rescued[(c["case_id"], t["id"])] = duration(t)
            elif c["proxy_decision"] == "do_not_merge":
                counts["proxy_negative_pairs"] += 1
                counts["proxy_negative_merged"] += int(yes)
            else:
                counts["proxy_uncertain_pairs"] += 1
                counts["proxy_uncertain_merged"] += int(yes)
            if c["category"] == "cross_speaker":
                counts["proxy_cross_speaker_merged"] += int(yes)
            if c["category"] == "overlap":
                counts["proxy_overlap_merged"] += int(yes)
        result[policy] = dict(counts, proxy_rescued_unique_short_turns=len(rescued),
                              proxy_rescued_short_seconds=sum(rescued.values()))
    return result


def run(args):
    # Explicitly offline inference. All paths are provided by the frozen manifest.
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    os.environ["HF_HUB_DISABLE_TELEMETRY"] = "1"
    import numpy as np
    import onnxruntime as ort
    import soundfile as sf
    import soxr
    from transformers import WhisperFeatureExtractor

    output = args.output.resolve()
    if (output / "results.json").exists():
        raise ValueError("Results exist; create a new experiment for another inference run.")
    manifest, population = read(output / "manifest.json"), read(output / "candidates.json")
    for item in read(output / "frozen-inputs.json"):
        if digest(item["path"]) != item["sha256"]:
            raise ValueError("Pre-registered manifest or candidates changed.")
    verify_count = validate_inputs(manifest)
    started = time.perf_counter()
    so = ort.SessionOptions()
    so.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
    so.inter_op_num_threads = 1
    so.intra_op_num_threads = 1
    so.graph_optimization_level = ort.GraphOptimizationLevel.ORT_ENABLE_ALL
    session = ort.InferenceSession(manifest["model_path"], sess_options=so, providers=["CPUExecutionProvider"])
    extractor = WhisperFeatureExtractor(chunk_length=8)
    session_load_seconds = time.perf_counter() - started
    input_spec = session.get_inputs()[0]
    if input_spec.name != "input_features" or input_spec.shape[1:] != [80, 800]:
        raise ValueError("Unexpected Smart Turn input contract.")
    clips = output / "clips"
    clips.mkdir(exist_ok=True)
    predictions, audio_stats = [], []
    cache = {}
    warm_start = time.perf_counter()
    for _ in range(3):
        session.run(None, {"input_features": np.zeros((1, 80, 800), dtype=np.float32)})
    warmup_seconds = time.perf_counter() - warm_start

    def predict(signal):
        signal = signal[-128000:]
        if len(signal) < 128000:
            signal = np.pad(signal, (128000 - len(signal), 0))
        begin = time.perf_counter()
        features = extractor(signal, sampling_rate=16000, return_tensors="np",
                             padding="max_length", max_length=128000,
                             truncation=True, do_normalize=True).input_features.astype(np.float32)
        feature_ms = (time.perf_counter() - begin) * 1000
        begin = time.perf_counter()
        probability = float(session.run(None, {"input_features": features})[0][0, 0])
        inference_ms = (time.perf_counter() - begin) * 1000
        if not math.isfinite(probability) or not 0 <= probability <= 1:
            raise ValueError("Output must be a sigmoid probability, despite its 'logits' name.")
        return dict(probability_complete=probability, official_complete=probability > 0.5,
                    feature_ms=feature_ms, inference_ms=inference_ms)

    for case in manifest["cases"]:
        audio_start = time.perf_counter()
        audio, sample_rate = sf.read(case["paths"]["audio"], dtype="float32", always_2d=True)
        audio = audio.mean(axis=1)
        if sample_rate != 16000:
            audio = soxr.resample(audio, sample_rate, 16000, quality="HQ").astype(np.float32)
        audio_stats.append(dict(case_id=case["case_id"], source_sample_rate=sample_rate,
                                resampling="soxr HQ", seconds=(time.perf_counter() - audio_start)))

        def crop(a, b):
            return audio[max(0, round(a * 16000)):min(len(audio), round(b * 16000))]

        case_candidates = [p for p in population if p["case_id"] == case["case_id"]]
        for c in case_candidates:
            row = dict(id=c["id"], case_id=c["case_id"])
            for profile, (a, b) in c["windows"].items():
                key = (case["case_id"], round(a * 16000), round(b * 16000))
                hit = key in cache
                if not hit:
                    cache[key] = predict(crop(a, b))
                row[profile] = dict(cache[key], cache_hit=hit, window_seconds=b-a,
                                    short_context_warning=b-a < 1,
                                    policies=policies(c, cache[key]["probability_complete"]))
            if c["selected_for_review"]:
                a, b = max(0, c["start_seconds"] - 0.4), min(len(audio) / 16000, c["end_seconds"] + 0.4)
                path = clips / (c["id"] + ".wav")
                sf.write(path, crop(a, b), 16000, subtype="PCM_16")
                row["review_clip"] = dict(path="clips/" + path.name, start_seconds=a, end_seconds=b,
                                           sha256=digest(path))
            predictions.append(row)
        print(case["case_id"], "pairs", len(case_candidates), flush=True)
    elapsed = time.perf_counter() - started
    timing = list(cache.values())
    timing_summary = dict(unique_windows=len(cache), session_load_seconds=session_load_seconds,
                          warmup_seconds=warmup_seconds, audio_preparation=audio_stats,
                          feature_ms_median=statistics.median(t["feature_ms"] for t in timing),
                          inference_ms_median=statistics.median(t["inference_ms"] for t in timing),
                          feature_ms_total=sum(t["feature_ms"] for t in timing),
                          inference_ms_total=sum(t["inference_ms"] for t in timing),
                          total_seconds_including_audio_and_review_clips=elapsed)
    aggregates = {}
    for profile in ("m4_context", "left_only"):
        aggregates[profile] = {
            "all_candidates": aggregate(population, predictions, profile),
            "review_sample": aggregate([p for p in population if p["selected_for_review"]], predictions, profile),
            **{case["case_id"]: aggregate([p for p in population if p["case_id"] == case["case_id"]], predictions, profile)
               for case in manifest["cases"]}}
    verified_after = validate_inputs(manifest)
    result = dict(schema_version=1, completed_at=stamp(), manifest_sha256=digest(output / "manifest.json"),
                  candidates_sha256=digest(output / "candidates.json"), model_sha256=MODEL_HASH,
                  runtime=dict(python=sys.version, executable=sys.executable, platform=platform.platform(),
                               packages={name: importlib.metadata.version(name) for name in
                                         ("numpy", "onnxruntime", "transformers", "soundfile", "soxr")},
                               execution_providers=session.get_providers(), intra_threads=1, inter_threads=1,
                               input=dict(name=input_spec.name, shape=input_spec.shape, type=input_spec.type),
                               extractor=extractor.to_dict()),
                  timing=timing_summary, predictions=predictions, proxy_metrics=aggregates,
                  original_inputs_unchanged=verify_count == verified_after,
                  verified_file_count=verified_after, execution_script=file_record(__file__),
                  acceptance="NOT ESTABLISHED: proxy labels and pair-only analysis; human merge review remains pending.")
    write(output / "results.json", result)
    print(json.dumps(timing_summary, indent=2))
    print("all input hashes unchanged", verified_after)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    prepare_parser = sub.add_parser("prepare")
    prepare_parser.add_argument("--calibration-root", type=Path, required=True)
    prepare_parser.add_argument("--baseline-run", default="short-min1-20260924-001")
    prepare_parser.add_argument("--output", type=Path, required=True)
    prepare_parser.add_argument("--model-directory", type=Path, required=True)
    run_parser = sub.add_parser("run")
    run_parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    (prepare if args.command == "prepare" else run)(args)


if __name__ == "__main__":
    main()
