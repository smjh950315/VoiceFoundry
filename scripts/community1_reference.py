#!/usr/bin/env python3
"""Run the official pyannote Community-1 pipeline from a local, offline checkout."""

from __future__ import annotations

import argparse
import hashlib
import importlib.metadata
import json
import os
from pathlib import Path
import platform
import sys
import time
from typing import Any


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description=(
            "Run an explicitly supplied local pyannote Community-1 pipeline as an "
            "offline quality reference. No model is downloaded."
        )
    )
    parser.add_argument("--pipeline-directory", type=Path, required=True)
    parser.add_argument("--audio", type=Path, required=True)
    parser.add_argument("--output-directory", type=Path, required=True)
    parser.add_argument("--device", choices=("cpu", "cuda"), default="cpu")
    parser.add_argument("--num-speakers", type=int)
    parser.add_argument("--min-speakers", type=int)
    parser.add_argument("--max-speakers", type=int)
    parser.add_argument(
        "--diagnostics-path",
        type=Path,
        help="Optional NPZ output containing full segmentation and per-window embeddings.",
    )
    parser.add_argument(
        "--trust-pipeline-checkpoints",
        action="store_true",
        help=(
            "Allow legacy pickle-backed checkpoint loading for an explicitly trusted "
            "local pipeline. Required by current PyTorch for official Community-1 files."
        ),
    )
    parser.add_argument("--force", action="store_true")
    return parser.parse_args()


def require_positive(name: str, value: int | None) -> None:
    if value is not None and value <= 0:
        raise ValueError(f"{name} must be greater than zero.")


def parse_major(version: str) -> int:
    digits = ""
    for character in version:
        if character.isdigit():
            digits += character
        else:
            break
    return int(digits) if digits else 0


def hash_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
    return digest.hexdigest()


def hash_pipeline(directory: Path) -> tuple[str, int]:
    digest = hashlib.sha256()
    file_count = 0
    for path in sorted(
        item
        for item in directory.rglob("*")
        if item.is_file() and ".git" not in item.relative_to(directory).parts
    ):
        relative = path.relative_to(directory).as_posix().encode("utf-8")
        digest.update(len(relative).to_bytes(8, "big"))
        digest.update(relative)
        digest.update(bytes.fromhex(hash_file(path)))
        file_count += 1
    if file_count == 0:
        raise ValueError(f"Pipeline directory contains no files: {directory}")
    return digest.hexdigest(), file_count


def annotation_rows(annotation: Any) -> list[dict[str, Any]]:
    rows = [
        {
            "startSeconds": round(float(segment.start), 6),
            "endSeconds": round(float(segment.end), 6),
            "sourceSpeaker": str(speaker),
        }
        for segment, _, speaker in annotation.itertracks(yield_label=True)
    ]
    rows.sort(key=lambda row: (row["startSeconds"], row["endSeconds"], row["sourceSpeaker"]))
    return rows


def mark_overlaps(rows: list[dict[str, Any]]) -> None:
    active: list[dict[str, Any]] = []
    for row in rows:
        active = [candidate for candidate in active if candidate["endSeconds"] > row["startSeconds"]]
        for candidate in active:
            if candidate["sourceSpeaker"] != row["sourceSpeaker"]:
                candidate["overlap"] = True
                row["overlap"] = True
        active.append(row)


def to_voicefoundry_turns(
    rows: list[dict[str, Any]], speaker_map: dict[str, str]
) -> list[dict[str, Any]]:
    mark_overlaps(rows)
    return [
        {
            "id": f"turn-{index:04d}",
            "startSeconds": row["startSeconds"],
            "endSeconds": row["endSeconds"],
            "speaker": speaker_map[row["sourceSpeaker"]],
            "confidence": None,
            "overlap": bool(row.get("overlap", False)),
        }
        for index, row in enumerate(rows)
    ]


def write_json(path: Path, value: Any) -> None:
    temporary = path.with_name(path.name + ".tmp")
    temporary.write_text(
        json.dumps(value, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )
    os.replace(temporary, path)


def package_version(name: str) -> str | None:
    try:
        return importlib.metadata.version(name)
    except importlib.metadata.PackageNotFoundError:
        return None


def main() -> int:
    args = parse_args()
    pipeline_directory = args.pipeline_directory.resolve(strict=True)
    audio_path = args.audio.resolve(strict=True)
    output_directory = args.output_directory.resolve()
    if not pipeline_directory.is_dir():
        raise ValueError(f"Pipeline path is not a directory: {pipeline_directory}")
    if not audio_path.is_file():
        raise ValueError(f"Audio path is not a file: {audio_path}")
    if not (pipeline_directory / "config.yaml").is_file():
        raise ValueError(
            "The local Community-1 checkout must contain config.yaml; converted ONNX "
            "graphs alone are not the official pipeline."
        )

    require_positive("num-speakers", args.num_speakers)
    require_positive("min-speakers", args.min_speakers)
    require_positive("max-speakers", args.max_speakers)
    if args.num_speakers is not None and (
        args.min_speakers is not None or args.max_speakers is not None
    ):
        raise ValueError("num-speakers cannot be combined with min-speakers or max-speakers.")
    if (
        args.min_speakers is not None
        and args.max_speakers is not None
        and args.min_speakers > args.max_speakers
    ):
        raise ValueError("min-speakers cannot exceed max-speakers.")

    outputs = {
        "regular": output_directory / "diarization.json",
        "exclusive": output_directory / "exclusive-diarization.json",
        "provenance": output_directory / "provenance.json",
    }
    if args.diagnostics_path is not None:
        outputs["diagnostics"] = args.diagnostics_path.resolve()
    existing = [str(path) for path in outputs.values() if path.exists()]
    if existing and not args.force:
        raise FileExistsError(
            "Reference outputs already exist; pass --force to replace them: "
            + ", ".join(existing)
        )
    output_directory.mkdir(parents=True, exist_ok=True)

    # Force the reference boundary to remain offline and disable optional telemetry.
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    os.environ["PYANNOTE_METRICS_ENABLED"] = "0"
    if args.trust_pipeline_checkpoints:
        os.environ["TORCH_FORCE_NO_WEIGHTS_ONLY_LOAD"] = "1"

    pyannote_version = package_version("pyannote.audio")
    if pyannote_version is None or parse_major(pyannote_version) < 4:
        raise RuntimeError(
            "The official Community-1 pipeline requires pyannote.audio 4.x or newer "
            "in the explicitly selected Python environment."
        )

    import soundfile
    import torch
    import numpy as np
    from pyannote.audio import Pipeline

    if args.device == "cuda" and not torch.cuda.is_available():
        raise RuntimeError("CUDA was selected but torch.cuda.is_available() is false.")

    pipeline_hash, pipeline_file_count = hash_pipeline(pipeline_directory)
    audio_hash = hash_file(audio_path)
    started = time.perf_counter()
    pipeline = Pipeline.from_pretrained(str(pipeline_directory))
    pipeline.to(torch.device(args.device))
    call_options = {
        name: value
        for name, value in (
            ("num_speakers", args.num_speakers),
            ("min_speakers", args.min_speakers),
            ("max_speakers", args.max_speakers),
        )
        if value is not None
    }
    samples, sample_rate = soundfile.read(
        str(audio_path), dtype="float32", always_2d=True
    )
    waveform = torch.from_numpy(samples.T.copy())
    captured: dict[str, Any] = {}

    def diagnostic_hook(step_name: str, artifact: Any, **kwargs: Any) -> None:
        if args.diagnostics_path is None or artifact is None:
            return
        if step_name == "segmentation" and hasattr(artifact, "data"):
            data = np.asarray(artifact.data)
            if data.ndim == 3:
                captured["segmentations"] = data.copy()
                captured["segmentation_window"] = artifact.sliding_window
        elif step_name == "embeddings":
            data = np.asarray(artifact)
            if data.ndim == 3:
                captured["embeddings"] = data.copy()

    result = pipeline(
        {"waveform": waveform, "sample_rate": int(sample_rate)},
        hook=diagnostic_hook if args.diagnostics_path is not None else None,
        **call_options,
    )
    elapsed_seconds = time.perf_counter() - started
    if not hasattr(result, "speaker_diarization") or not hasattr(
        result, "exclusive_speaker_diarization"
    ):
        raise RuntimeError(
            "The selected pipeline did not return Community-1 regular and exclusive diarization."
        )

    regular_rows = annotation_rows(result.speaker_diarization)
    exclusive_rows = annotation_rows(result.exclusive_speaker_diarization)
    source_speakers = sorted(
        {row["sourceSpeaker"] for row in regular_rows + exclusive_rows}
    )
    speaker_map = {
        source: f"speaker-{index + 1}" for index, source in enumerate(source_speakers)
    }
    regular_turns = to_voicefoundry_turns(regular_rows, speaker_map)
    exclusive_turns = to_voicefoundry_turns(exclusive_rows, speaker_map)
    write_json(outputs["regular"], regular_turns)
    write_json(outputs["exclusive"], exclusive_turns)

    provenance = {
        "schema_version": 1,
        "reference_backend": "pyannote-community-1-official",
        "offline": True,
        "audio": {"path": str(audio_path), "sha256": audio_hash},
        "pipeline": {
            "path": str(pipeline_directory),
            "sha256_tree": pipeline_hash,
            "file_count": pipeline_file_count,
        },
        "runtime": {
            "python": platform.python_version(),
            "pyannote_audio": pyannote_version,
            "torch": package_version("torch"),
            "device": args.device,
            "audio_loader": "soundfile-waveform",
            "trusted_checkpoint_loading": args.trust_pipeline_checkpoints,
        },
        "speaker_constraints": call_options,
        "speaker_mapping": speaker_map,
        "regular_turn_count": len(regular_turns),
        "exclusive_turn_count": len(exclusive_turns),
        "elapsed_seconds": elapsed_seconds,
        "outputs": {
            "regular": str(outputs["regular"]),
            "exclusive": str(outputs["exclusive"]),
        },
    }
    write_json(outputs["provenance"], provenance)
    if args.diagnostics_path is not None:
        if "segmentations" not in captured or "embeddings" not in captured:
            raise RuntimeError("The official pipeline did not expose segmentation and embedding diagnostics.")
        diagnostics_path = outputs["diagnostics"]
        diagnostics_path.parent.mkdir(parents=True, exist_ok=True)
        window = captured["segmentation_window"]
        np.savez_compressed(
            diagnostics_path,
            schema_version=np.asarray([1], dtype=np.int32),
            audio_sha256=np.asarray([audio_hash]),
            segmentations=captured["segmentations"],
            embeddings=captured["embeddings"],
            sliding_window_start=np.asarray([window.start], dtype=np.float64),
            sliding_window_duration=np.asarray([window.duration], dtype=np.float64),
            sliding_window_step=np.asarray([window.step], dtype=np.float64),
        )
        provenance["outputs"]["diagnostics"] = str(diagnostics_path)
        provenance["diagnostics"] = {
            "segmentation_shape": list(captured["segmentations"].shape),
            "embedding_shape": list(captured["embeddings"].shape),
        }
        write_json(outputs["provenance"], provenance)
    print(json.dumps(provenance, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    try:
        raise SystemExit(main())
    except Exception as exception:
        print(f"Community-1 reference failed: {exception}", file=sys.stderr)
        raise SystemExit(1) from exception
