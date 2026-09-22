"""Compare VoiceFoundry Community-1 ONNX intermediates with official pyannote output."""

from __future__ import annotations

import argparse
import base64
import json
from pathlib import Path

import numpy as np
from scipy.optimize import linear_sum_assignment


def _quantiles(values: np.ndarray) -> dict[str, float]:
    return {
        "minimum": float(np.min(values)),
        "p01": float(np.quantile(values, 0.01)),
        "p05": float(np.quantile(values, 0.05)),
        "median": float(np.quantile(values, 0.5)),
        "p95": float(np.quantile(values, 0.95)),
        "p99": float(np.quantile(values, 0.99)),
        "maximum": float(np.max(values)),
        "mean": float(np.mean(values)),
    }


def _mask_iou(left: np.ndarray, right: np.ndarray) -> float:
    union = np.count_nonzero(left | right)
    return 1.0 if union == 0 else float(np.count_nonzero(left & right) / union)


def compare(cache_path: Path, official_path: Path) -> dict:
    cache = json.loads(cache_path.read_text(encoding="utf-8"))
    if cache.get("schemaVersion") != 1:
        raise ValueError("Only VoiceFoundry Community-1 embedding cache schema 1 is supported.")
    if cache.get("algorithm") != "community1-onnx-masked-features-kaldi-v1":
        raise ValueError("The embedding cache algorithm identifier is not supported.")
    with np.load(official_path) as official:
        schema_version = np.asarray(official["schema_version"], dtype=np.int32)
        if schema_version.shape != (1,) or int(schema_version[0]) != 1:
            raise ValueError("Only official Community-1 diagnostics schema 1 is supported.")
        segmentations = np.asarray(official["segmentations"], dtype=np.float32)
        embeddings = np.asarray(official["embeddings"], dtype=np.float64)

    cached_counts = [
        np.frombuffer(base64.b64decode(window), dtype=np.uint8)
        if isinstance(window, str)
        else np.asarray(window, dtype=np.uint8)
        for window in cache["activeSpeakerCountsByWindow"]
    ]
    tracks = cache["tracks"]
    if segmentations.ndim != 3 or embeddings.ndim != 3:
        raise ValueError("Official diagnostics must contain rank-three segmentation and embedding arrays.")
    if segmentations.shape[:1] != (len(cached_counts),) or embeddings.shape[0] != len(cached_counts):
        raise ValueError("Official diagnostics and VoiceFoundry cache have different window counts.")
    if segmentations.shape[2] != 3:
        raise ValueError("Official segmentation output must contain three local speaker tracks.")
    if embeddings.shape[1:] != (3, 256):
        raise ValueError(f"Expected official embeddings [windows,3,256], got {embeddings.shape}.")

    cached_count_matrix = np.asarray(cached_counts, dtype=np.int16)
    cached_frame_count = cached_count_matrix.shape[1]
    official_frame_count = segmentations.shape[1]
    official_masks_native = segmentations > 0.5
    resample_indices = np.minimum(
        official_frame_count - 1,
        np.arange(cached_frame_count) * official_frame_count // cached_frame_count,
    )
    official_masks = official_masks_native[:, resample_indices, :]
    official_counts = np.sum(official_masks, axis=2, dtype=np.int16)
    count_equal = cached_count_matrix == official_counts

    official_counts_native = np.sum(official_masks_native, axis=2, dtype=np.int16)
    clean = official_masks_native & (official_counts_native[:, :, None] == 1)
    official_selected = np.sum(clean, axis=1) >= 0.2 * official_frame_count

    tracks_by_window: dict[int, list[tuple[int, dict]]] = {}
    for index, track in enumerate(tracks):
        tracks_by_window.setdefault(int(track["windowIndex"]), []).append((index, track))

    matches: list[dict] = []
    assignments_by_window: dict[int, set[int]] = {}
    for window, window_tracks in tracks_by_window.items():
        similarities = np.zeros((len(window_tracks), 3), dtype=np.float64)
        cached_masks: list[np.ndarray] = []
        for row, (_, track) in enumerate(window_tracks):
            mask = np.zeros(cached_frame_count, dtype=bool)
            mask[np.asarray(track["segmentFrameIndices"], dtype=np.int64)] = True
            cached_masks.append(mask)
            for slot in range(3):
                similarities[row, slot] = _mask_iou(mask, official_masks[window, :, slot])
        rows, slots = linear_sum_assignment(similarities, maximize=True)
        assignments_by_window[window] = set(int(slot) for slot in slots)
        for row, slot in zip(rows, slots):
            cache_index, track = window_tracks[int(row)]
            left = np.asarray(track["embedding"], dtype=np.float64)
            right = embeddings[window, int(slot)]
            left /= np.linalg.norm(left)
            right /= np.linalg.norm(right)
            cosine = float(np.dot(left, right))
            matches.append(
                {
                    "cacheTrackIndex": cache_index,
                    "windowIndex": window,
                    "officialSlot": int(slot),
                    "maskIou": float(similarities[row, slot]),
                    "embeddingCosine": cosine,
                    "normalizedL2": float(np.linalg.norm(left - right)),
                }
            )

    unmatched_selected = []
    for window in range(official_selected.shape[0]):
        matched = assignments_by_window.get(window, set())
        for slot in np.flatnonzero(official_selected[window]):
            if int(slot) not in matched:
                unmatched_selected.append({"windowIndex": window, "officialSlot": int(slot)})

    mask_ious = np.asarray([match["maskIou"] for match in matches])
    cosines = np.asarray([match["embeddingCosine"] for match in matches])
    distances = np.asarray([match["normalizedL2"] for match in matches])
    high_mask = mask_ious >= 0.99
    worst = sorted(matches, key=lambda match: match["embeddingCosine"])[:20]
    return {
        "schemaVersion": 1,
        "voiceFoundryCache": str(cache_path),
        "officialDiagnostics": str(official_path),
        "windowCount": int(segmentations.shape[0]),
        "voiceFoundryFrameCountPerWindow": int(cached_frame_count),
        "officialFrameCountPerWindow": int(official_frame_count),
        "cachedTrackCount": len(tracks),
        "officialSelectedTrackCount": int(np.count_nonzero(official_selected)),
        "matchedTrackCount": len(matches),
        "unmatchedOfficialSelectedTracks": unmatched_selected,
        "segmentation": {
            "speakerCountExactFrameRate": float(np.mean(count_equal)),
            "speakerCountMismatchFrames": int(np.count_nonzero(~count_equal)),
            "maskIou": _quantiles(mask_ious),
            "exactMaskMatches": int(np.count_nonzero(mask_ious == 1.0)),
        },
        "embedding": {
            "cosine": _quantiles(cosines),
            "normalizedL2": _quantiles(distances),
            "highMaskMatchCount": int(np.count_nonzero(high_mask)),
            "highMaskCosine": _quantiles(cosines[high_mask]),
            "worstMatches": worst,
        },
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--official", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    for path in (args.cache, args.official):
        if not path.is_file():
            parser.error(f"Input file was not found: {path}")

    report = compare(args.cache.resolve(), args.official.resolve())
    output = args.output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    print(
        "Community-1 intermediate parity: "
        f"count-frame-match={report['segmentation']['speakerCountExactFrameRate']:.6f}, "
        f"matched={report['matchedTrackCount']}/{report['cachedTrackCount']}, "
        f"embedding-cosine-mean={report['embedding']['cosine']['mean']:.6f}, "
        f"median={report['embedding']['cosine']['median']:.6f}"
    )
    print(f"Report: {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
