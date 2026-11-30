#!/usr/bin/env python3
"""Batch 2: compare fixed M4 backends and build offline multi-turn candidates.

Reference transcripts and human decisions are used only AFTER candidate generation.
This module never changes pipeline configuration, speaker truth, or training data.
"""
from __future__ import annotations

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import wave

from short_fragment_batch import digest, file_record, normalized_reference_cues, overlap, read, stamp, write
from community1_reference import hash_pipeline


EPS = 1e-6
BACKENDS = ("local", "official_regular", "official_exclusive_with_regular_overlap_veto")


def checked_turns(turns):
    ids = set()
    for t in turns:
        if t["id"] in ids:
            raise ValueError("Duplicate turn ID")
        ids.add(t["id"])
        if any(type(t[k]) not in (int, float) or not math.isfinite(t[k]) for k in ("startSeconds", "endSeconds")):
            raise ValueError("Invalid turn time")
        if not 0 <= t["startSeconds"] < t["endSeconds"] or not t["speaker"]:
            raise ValueError("Invalid turn")
    return sorted(turns, key=lambda t: (t["startSeconds"], t["endSeconds"], t["id"]))


def union(intervals):
    result = []
    for start, end in sorted(intervals):
        if end <= start:
            continue
        if result and start <= result[-1][1] + EPS:
            result[-1][1] = max(end, result[-1][1])
        else:
            result.append([start, end])
    return result


def overlap_intervals(turns):
    """Actual simultaneous labels, not a flag covering an entire long turn."""
    return union((max(a["startSeconds"], b["startSeconds"]), min(a["endSeconds"], b["endSeconds"]))
                 for i, a in enumerate(turns) for b in turns[i + 1:]
                 if a["speaker"] != b["speaker"] and
                 overlap(a["startSeconds"], a["endSeconds"], b["startSeconds"], b["endSeconds"]) > EPS)


def intersects(start, end, barriers):
    return any(overlap(start, end, a, b) > EPS for a, b in barriers)


def single_speaker_pieces(turns, barriers):
    """Partition source intervals so overlap/exclusion boundaries remain hard stops."""
    edges = sorted({v for t in turns for v in (t["startSeconds"], t["endSeconds"])} |
                   {v for interval in barriers for v in interval})
    pieces = []
    for start, end in zip(edges, edges[1:]):
        if end - start <= EPS or intersects(start, end, barriers):
            continue
        active = [t for t in turns if t["startSeconds"] < end - EPS and t["endSeconds"] > start + EPS]
        speakers = {t["speaker"] for t in active}
        if len(speakers) != 1:
            continue
        speaker = next(iter(speakers))
        ids = sorted(t["id"] for t in active)
        if pieces and pieces[-1]["speaker"] == speaker and abs(pieces[-1]["end_seconds"] - start) <= EPS:
            pieces[-1]["end_seconds"] = end
            pieces[-1]["source_turn_ids"] = sorted(set(pieces[-1]["source_turn_ids"]) | set(ids))
        else:
            pieces.append(dict(start_seconds=start, end_seconds=end, speaker=speaker, source_turn_ids=ids))
    return pieces


def assemble(pieces, barriers, gap, max_span=20.0, ignore_speaker=False):
    groups = []
    for p in pieces:
        previous = groups[-1] if groups else None
        can_extend = (previous and p["start_seconds"] - previous["end_seconds"] <= gap + EPS
                      and p["end_seconds"] - previous["start_seconds"] <= max_span + EPS
                      and (ignore_speaker or previous["speakers"] == [p["speaker"]])
                      and not intersects(previous["end_seconds"], p["start_seconds"], barriers))
        if can_extend:
            previous["end_seconds"] = p["end_seconds"]
            previous["speech_seconds"] += p["end_seconds"] - p["start_seconds"]
            previous["pieces"].append(p)
            previous["speakers"] = sorted(set(previous["speakers"]) | {p["speaker"]})
            previous["source_turn_ids"] = sorted(set(previous["source_turn_ids"]) | set(p["source_turn_ids"]))
        else:
            groups.append(dict(start_seconds=p["start_seconds"], end_seconds=p["end_seconds"],
                               speech_seconds=p["end_seconds"] - p["start_seconds"], speakers=[p["speaker"]],
                               source_turn_ids=list(p["source_turn_ids"]), pieces=[p]))
    return groups


def coverage(group, turn):
    return overlap(group["start_seconds"], group["end_seconds"], turn["startSeconds"], turn["endSeconds"]) / (
        turn["endSeconds"] - turn["startSeconds"])


def contains_pair(group, pair, minimum=0.8):
    return all(coverage(group, t) >= minimum for t in pair["parts"])


def make_candidates(case_id, turns, raw_turns, exclusions, regular_turns, backend, gap, policy):
    overlaps = overlap_intervals(turns)
    if backend == "official_exclusive_with_regular_overlap_veto":
        overlaps = union(overlaps + overlap_intervals(regular_turns))
    barriers = union(overlaps + exclusions)
    pieces = single_speaker_pieces(turns, barriers)
    groups = assemble(pieces, barriers, gap, policy["maximum_span_seconds"])
    selected = []
    for g in groups:
        if (g["speech_seconds"] + EPS < policy["minimum_speech_seconds"]
                or g["end_seconds"] - g["start_seconds"] > policy["maximum_span_seconds"] + EPS):
            continue
        short = [t["id"] for t in raw_turns if t["endSeconds"] - t["startSeconds"] < 1
                 and coverage(g, t) >= policy["pair_mapping_minimum_turn_coverage"]]
        if not short:
            continue
        identifier = f"{case_id}-{backend}-gap{gap:.1f}-{len(selected):04d}"
        selected.append(dict(g, id=identifier, case_id=case_id, backend=backend, gap_seconds=gap,
                             covered_local_short_turn_ids=short, human_review_status="pending",
                             assembly_kind="continuous_source_crop"))
    return selected, dict(turns=len(turns), pieces=len(pieces), groups_before_duration_filter=len(groups),
                          proposed_groups=len(selected), overlap_seconds=sum(b-a for a, b in overlaps),
                          short_raw_turns=len([t for t in turns if t["endSeconds"]-t["startSeconds"] < 1]))


def score_pairs(groups, pairs, reviews, minimum):
    rows = []
    for pair in pairs:
        matches = [g["id"] for g in groups if g["case_id"] == pair["case_id"] and contains_pair(g, pair, minimum)]
        rows.append(dict(id=pair["id"], decision=reviews[pair["id"]]["decision"], group_ids=matches,
                         jointly_enclosed=bool(matches)))
    return dict(positive_pairs_enclosed=sum(r["decision"] == "merge" and r["jointly_enclosed"] for r in rows),
                negative_pairs_enclosed=sum(r["decision"] in ("keep_separate", "reject_mixed") and r["jointly_enclosed"] for r in rows),
                mixed_pairs_enclosed=sum(r["decision"] == "reject_mixed" and r["jointly_enclosed"] for r in rows), rows=rows)


def group_proxy(group, cues):
    related = [c for c in cues if overlap(group["start_seconds"], group["end_seconds"],
                                        c["startSeconds"], c["endSeconds"]) > .03]
    return dict(reference_cues=related, reference_speakers=sorted({s for c in related for s in c["referenceSpeakers"]}),
                proxy_only=True)


def write_clip(audio, target, start, end):
    with wave.open(str(audio), "rb") as source:
        params = source.getparams()
        a, b = max(0, round(start * params.framerate)), min(params.nframes, round(end * params.framerate))
        source.setpos(a)
        pcm = source.readframes(b-a)
    with wave.open(str(target), "wb") as dest:
        dest.setparams(params)
        dest.writeframes(pcm)
    return dict(path="clips/" + target.name, start_seconds=a/params.framerate, end_seconds=b/params.framerate,
                sha256=digest(target), frame_count=b-a)


def diagnostic_group(pair, case, candidates, protocol):
    """Select a listening view, not an automatically approved training group."""
    threshold = protocol["candidate_policy"]["pair_mapping_minimum_turn_coverage"]
    matches = [g for g in candidates if g["case_id"] == pair["case_id"] and contains_pair(g, pair, threshold)]
    if matches:
        matches.sort(key=lambda g: (g["backend"] != "official_regular", g["gap_seconds"],
                                   g["end_seconds"] - g["start_seconds"], g["id"]))
        chosen = matches[0]
        return dict(chosen, review_purpose="whole_candidate", original_candidate_id=chosen["id"])
    barriers = union(case["exclusions"] + overlap_intervals(case["local"]))
    islands = assemble(single_speaker_pieces(case["local"], barriers), barriers, .2, ignore_speaker=True)
    islands = [g for g in islands if contains_pair(g, pair, threshold) and g["end_seconds"]-g["start_seconds"] <= 20]
    if islands:
        return dict(min(islands, key=lambda g: g["end_seconds"]-g["start_seconds"]),
                    case_id=pair["case_id"], review_purpose="label_conflict_or_short_island", original_candidate_id=None)
    return dict(start_seconds=pair["start_seconds"], end_seconds=pair["end_seconds"], case_id=pair["case_id"],
                speech_seconds=None, speakers=sorted({t["speaker"] for t in pair["parts"]}),
                source_turn_ids=[t["id"] for t in pair["parts"]], review_purpose="pair_context_only", original_candidate_id=None)


def analyze(directory):
    directory = directory.resolve()
    if (directory / "results.json").exists():
        raise ValueError("Use a new batch directory; results cannot be overwritten")
    protocol = read(directory / "protocol.json")
    if protocol.get("dataset_split") != "calibration_only":
        raise ValueError("Only calibration inputs are supported")
    freeze = read(directory / "protocol.freeze.json")
    if digest(directory / "protocol.json") != freeze["sha256"]:
        raise ValueError("Predeclared protocol changed")
    inputs = protocol["inputs"] + protocol["model_files"] + [protocol["reference_runner"]]
    for r in inputs:
        if digest(r["path"]) != r["sha256"]:
            raise ValueError(f"Frozen input changed: {r['path']}")
    model_root = next(Path(r["path"]).parent for r in protocol["model_files"] if Path(r["path"]).name == "config.yaml")
    expected_model_hash, _ = hash_pipeline(model_root)
    registered_model_files = {str(Path(r["path"]).resolve()) for r in protocol["model_files"]}
    actual_model_files = {str(p.resolve()) for p in model_root.rglob("*") if p.is_file() and ".git" not in p.relative_to(model_root).parts}
    if registered_model_files != actual_model_files:
        raise ValueError("Model directory differs from the registered file set")
    batch1 = Path(protocol["batch1_directory"])
    manifest = read(batch1 / "manifest.json")
    assessment = read(batch1 / "human-review/20260924-38eb5ec04965/assessment.json")
    reviews = {r["id"]: r["human_review"] for r in assessment["rows"]}
    pairs = [p for p in read(batch1 / "candidates.json") if p["id"] in reviews]
    cases, candidates, stats = {}, [], {}
    reference_hashes = set()
    for item in manifest["cases"]:
        case_id = item["case_id"]
        ref = directory / "references" / case_id
        provenance = read(ref / "provenance.json")
        if provenance["reference_backend"] != "pyannote-community-1-official" or provenance["pipeline"]["sha256_tree"] != expected_model_hash:
            raise ValueError("Reference backend/model tree differs from protocol")
        if provenance["audio"]["sha256"] != digest(item["paths"]["audio"]):
            raise ValueError("Official reference does not use the same audio")
        if provenance["speaker_constraints"] or provenance["runtime"]["device"] != "cpu" or not provenance["offline"]:
            raise ValueError("Official reference settings differ from protocol")
        reference_hashes.add(provenance["pipeline"]["sha256_tree"])
        inputs += [file_record(ref / name) for name in ("diarization.json", "exclusive-diarization.json", "provenance.json")]
        labels = read(item["paths"]["labels"])
        case = dict(audio=item["paths"]["audio"], local=checked_turns(read(item["paths"]["turns"])),
                    official_regular=checked_turns(read(ref / "diarization.json")),
                    official_exclusive_with_regular_overlap_veto=checked_turns(read(ref / "exclusive-diarization.json")),
                    exclusions=[[x["start_seconds"], x["end_seconds"]] for x in labels["excluded_intervals"]],
                    cues=normalized_reference_cues(labels), reference_provenance=provenance)
        cases[case_id] = case
        stats[case_id] = {}
        for backend in BACKENDS:
            for gap in protocol["candidate_policy"]["gaps_seconds"]:
                groups, summary = make_candidates(case_id, case[backend], case["local"], case["exclusions"],
                                                  case["official_regular"], backend, gap, protocol["candidate_policy"])
                candidates.extend(groups)
                stats[case_id][f"{backend}_gap{gap:.1f}"] = summary
    if len(reference_hashes) != 1:
        raise ValueError("Cases used different official model/configuration trees")
    minimum = protocol["candidate_policy"]["pair_mapping_minimum_turn_coverage"]
    scores = {f"{backend}_gap{gap:.1f}": score_pairs([g for g in candidates if g["backend"] == backend and g["gap_seconds"] == gap],
                                                   pairs, reviews, minimum)
              for backend in BACKENDS for gap in protocol["candidate_policy"]["gaps_seconds"]}
    focus = set(assessment["guard_blocked_positive_ids"] +
                assessment["metrics"]["m4_context"]["all_reviewed"]["smart_100"]["false_positive_ids"] +
                [p["id"] for p in pairs if reviews[p["id"]]["decision"] == "reject_mixed"] +
                ["case-001-turn-0014-turn-0015"])
    review_groups = {}
    for pair in pairs:
        if pair["id"] not in focus:
            continue
        g = diagnostic_group(pair, cases[pair["case_id"]], candidates, protocol)
        key = (g["case_id"], round(g["start_seconds"], 6), round(g["end_seconds"], 6))
        if key not in review_groups:
            identifier = g["case_id"] + "-group-" + hashlib.sha256(json.dumps(key).encode()).hexdigest()[:12]
            review_groups[key] = dict(g, id=identifier, seed_pair_ids=[], human_review_status="pending")
        review_groups[key]["seed_pair_ids"].append(pair["id"])
    selected = sorted(review_groups.values(), key=lambda g: (g["case_id"], g["start_seconds"]))
    clips = directory / "clips"
    clips.mkdir()
    for g in selected:
        case = cases[g["case_id"]]
        g.update(group_proxy(g, case["cues"]))
        g["local_turns"] = [t for t in case["local"] if overlap(g["start_seconds"], g["end_seconds"], t["startSeconds"], t["endSeconds"]) > EPS]
        g["official_regular_turns"] = [t for t in case["official_regular"] if overlap(g["start_seconds"], g["end_seconds"], t["startSeconds"], t["endSeconds"]) > EPS]
        g["prior_reviews"] = [dict(id=p["id"], decision=reviews[p["id"]]["decision"],
                                   start_seconds=p["start_seconds"], end_seconds=p["end_seconds"])
                              for p in pairs if p["case_id"] == g["case_id"] and contains_pair(g, p, minimum)]
        g["clip"] = write_clip(case["audio"], clips / (g["id"] + ".wav"), g["start_seconds"], g["end_seconds"])
        # Review context follows a fixed time window, never subtitle timing.
        g["context_clip"] = write_clip(case["audio"], clips / (g["id"] + "-context.wav"),
                                       max(0, g["start_seconds"]-2), g["end_seconds"]+2)
    blocked_diagnostics = []
    for p in pairs:
        if p["id"] not in assessment["guard_blocked_positive_ids"]:
            continue
        sources = {}
        for backend in BACKENDS:
            nearby = [t for t in cases[p["case_id"]][backend] if overlap(p["start_seconds"], p["end_seconds"],
                                  t["startSeconds"], t["endSeconds"]) > EPS]
            sources[backend] = dict(turn_ids=[t["id"] for t in nearby], speakers=sorted({t["speaker"] for t in nearby}),
                                   intersecting_turn_count=len(nearby))
        blocked_diagnostics.append(dict(id=p["id"], case_id=p["case_id"], start_seconds=p["start_seconds"],
                                        end_seconds=p["end_seconds"], backends=sources,
                                        matching_groups={key: next(r["group_ids"] for r in value["rows"] if r["id"] == p["id"])
                                                         for key, value in scores.items()}))
    for g in candidates:
        g["proxy"] = group_proxy(g, cases[g["case_id"]]["cues"])
    result = dict(schema_version=1, completed_at=stamp(), protocol_sha256=digest(directory / "protocol.json"),
                  statistics=stats, pair_diagnostics=scores, blocked_positive_diagnostics=blocked_diagnostics,
                  candidate_group_count=len(candidates), review_group_count=len(selected), focused_pair_ids=sorted(focus),
                  verified_input_count=len(inputs), production_changed=False, m5_m6_rerun=False,
                  acceptance="Not established: pair enclosure is not whole-group or acoustic-boundary approval.")
    for r in inputs:
        if digest(r["path"]) != r["sha256"]:
            raise ValueError(f"Input changed during analysis: {r['path']}")
    write(directory / "candidates.json", candidates)
    write(directory / "review-samples.json", selected)
    write(directory / "results.json", result)
    write(directory / "analysis-provenance.json", dict(inputs=inputs, analysis_script=file_record(__file__),
          artifacts=[file_record(directory / name) for name in ("protocol.json", "candidates.json", "review-samples.json", "results.json")]))
    print(json.dumps(dict(candidates=len(candidates), review_groups=len(selected),
                         pair_diagnostics={k: {x: v[x] for x in ("positive_pairs_enclosed", "negative_pairs_enclosed", "mixed_pairs_enclosed")}
                                           for k, v in scores.items()}), indent=2))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--directory", type=Path, required=True)
    analyze(parser.parse_args().directory)
