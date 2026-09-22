"""Replay official Community-1 AHC/VBx clustering from a VoiceFoundry embedding cache."""

from __future__ import annotations

import argparse
import hashlib
import json
from pathlib import Path

import numpy as np
from pyannote.audio.utils.vbx import cluster_vbx, vbx_setup
from scipy.cluster.hierarchy import fcluster, linkage
from scipy.optimize import linear_sum_assignment
from scipy.spatial.distance import cdist


def _sha256(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def _load_cache(path: Path) -> tuple[dict, np.ndarray, np.ndarray]:
    cache = json.loads(path.read_text(encoding="utf-8"))
    if cache.get("schemaVersion") != 1:
        raise ValueError("Only VoiceFoundry Community-1 embedding cache schema 1 is supported.")
    if cache.get("algorithm") != "community1-onnx-masked-features-kaldi-v1":
        raise ValueError("The embedding cache algorithm identifier is not supported.")

    tracks = cache.get("tracks", [])
    if not tracks:
        raise ValueError("The embedding cache does not contain any tracks.")
    embeddings = np.asarray([track["embedding"] for track in tracks], dtype=np.float64)
    windows = np.asarray([track["windowIndex"] for track in tracks], dtype=np.int64)
    if embeddings.ndim != 2 or embeddings.shape[1] != 256:
        raise ValueError(f"Expected [tracks,256] embeddings, got {embeddings.shape}.")
    if not np.all(np.isfinite(embeddings)):
        raise ValueError("The embedding cache contains non-finite values.")
    return cache, embeddings, windows


def cluster(
    embeddings: np.ndarray,
    windows: np.ndarray,
    transform_path: Path,
    plda_path: Path,
) -> tuple[np.ndarray, dict]:
    norms = np.linalg.norm(embeddings, axis=1, keepdims=True)
    if np.any(norms <= 0.0):
        raise ValueError("The embedding cache contains a zero-length embedding.")
    normalized = embeddings / norms
    dendrogram = linkage(normalized, method="centroid", metric="euclidean")
    ahc = fcluster(dendrogram, 0.6, criterion="distance") - 1
    _, ahc = np.unique(ahc, return_inverse=True)

    xvec_transform, plda_transform, phi = vbx_setup(transform_path, plda_path)
    features = plda_transform(xvec_transform(embeddings))
    responsibilities, priors = cluster_vbx(
        ahc,
        features,
        phi,
        Fa=0.07,
        Fb=0.8,
        maxIters=20,
    )
    retained = priors > 1e-7
    weights = responsibilities[:, retained]
    centroids = weights.T @ embeddings / weights.sum(axis=0, keepdims=True).T

    assignments = np.full(len(embeddings), -1, dtype=np.int64)
    for window in np.unique(windows):
        indices = np.flatnonzero(windows == window)
        similarities = 1.0 - cdist(embeddings[indices], centroids, metric="cosine")
        speakers, clusters = linear_sum_assignment(similarities, maximize=True)
        assignments[indices[speakers]] = clusters
    if np.any(assignments < 0):
        raise ValueError(
            "VBx retained fewer clusters than simultaneous cached tracks; "
            "the official constrained assignment left tracks unassigned."
        )

    details = {
        "ahcClusterCount": int(np.unique(ahc).size),
        "retainedClusterCount": int(np.count_nonzero(retained)),
        "speakerPriors": priors.tolist(),
        "ahcThreshold": 0.6,
        "fa": 0.07,
        "fb": 0.8,
        "maximumIterations": 20,
        "assignment": "per-window-hungarian-cosine",
    }
    return assignments, details


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--transform", type=Path, required=True, help="xvec_transform.npz")
    parser.add_argument("--plda", type=Path, required=True, help="plda.npz")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()

    for path in (args.cache, args.transform, args.plda):
        if not path.is_file():
            parser.error(f"Input file was not found: {path}")

    cache_path = args.cache.resolve()
    _, embeddings, windows = _load_cache(cache_path)
    assignments, details = cluster(
        embeddings,
        windows,
        args.transform.resolve(),
        args.plda.resolve(),
    )
    document = {
        "schemaVersion": 1,
        "sourceCacheSha256": _sha256(cache_path),
        "assignments": assignments.tolist(),
        "details": details,
    }
    output = args.output.resolve()
    output.parent.mkdir(parents=True, exist_ok=True)
    output.write_text(json.dumps(document, separators=(",", ":")), encoding="utf-8")
    print(
        f"Community-1 clustering replay: tracks={len(assignments)}, "
        f"AHC={details['ahcClusterCount']}, VBx={details['retainedClusterCount']}"
    )
    print(f"Assignments: {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
