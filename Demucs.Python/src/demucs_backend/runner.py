from __future__ import annotations

import argparse
import json
import shutil
import sys
import tempfile
from contextlib import redirect_stdout
from pathlib import Path


def _arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="VoiceFoundry Demucs backend")
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--output-path", required=True, type=Path)
    parser.add_argument("--model", required=True, help="Demucs model name, for example htdemucs")
    parser.add_argument("--target", default="vocals")
    parser.add_argument("--device", default="cpu")
    parser.add_argument("--shifts", type=int, default=0)
    parser.add_argument("--segment-seconds", type=float)
    return parser.parse_args()


def _find_stem(directory: Path, target: str) -> Path:
    candidates = sorted(directory.rglob(f"{target}.wav"))
    if not candidates:
        raise RuntimeError(f"Demucs did not produce a '{target}.wav' stem under {directory}")
    return candidates[0]


def main() -> None:
    args = _arguments()
    if not args.input.is_file():
        raise FileNotFoundError(f"Input audio was not found: {args.input}")
    if args.shifts < 0:
        raise ValueError("--shifts must be non-negative")

    from demucs.separate import main as demucs_main

    args.output_path.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="voicefoundry-demucs-") as temporary:
        demucs_arguments = [
            "--out",
            temporary,
            "--name",
            args.model,
            "--device",
            args.device,
            "--shifts",
            str(args.shifts),
        ]
        if args.segment_seconds is not None:
            if args.segment_seconds <= 0:
                raise ValueError("--segment-seconds must be positive")
            demucs_arguments.extend(["--segment", str(int(round(args.segment_seconds)))])
        demucs_arguments.append(str(args.input))

        original_argv = sys.argv
        try:
            sys.argv = ["demucs"] + demucs_arguments
            with redirect_stdout(sys.stderr):
                demucs_main()
        finally:
            sys.argv = original_argv

        stem = _find_stem(Path(temporary), args.target)
        shutil.copyfile(stem, args.output_path)

    import wave

    with wave.open(str(args.output_path), "rb") as audio:
        channels = audio.getnchannels()
        sample_rate = audio.getframerate()
        frame_count = audio.getnframes()

    print(json.dumps({
        "path": str(args.output_path.resolve()),
        "sampleRate": sample_rate,
        "channels": channels,
        "durationSeconds": frame_count / sample_rate,
    }))
