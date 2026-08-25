from __future__ import annotations

import argparse
import json
import wave
from pathlib import Path


def _arguments() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="VoiceFoundry Silero VAD backend")
    parser.add_argument("--input", required=True, type=Path)
    parser.add_argument("--output-path", required=True, type=Path)
    parser.add_argument("--sample-rate", type=int, default=16_000)
    parser.add_argument("--threshold", type=float, default=0.5)
    parser.add_argument("--min-speech-duration-ms", type=int, default=250)
    parser.add_argument("--min-silence-duration-ms", type=int, default=150)
    return parser.parse_args()


def _read_wave(path: Path, target_rate: int):
    import torch

    with wave.open(str(path), "rb") as audio:
        channels = audio.getnchannels()
        sample_rate = audio.getframerate()
        sample_width = audio.getsampwidth()
        frame_count = audio.getnframes()
        raw = audio.readframes(frame_count)

    if sample_width != 2:
        raise ValueError("Silero Python expects 16-bit PCM WAV input")
    values = torch.frombuffer(bytearray(raw), dtype=torch.int16).to(torch.float32) / 32768.0
    if channels > 1:
        values = values.reshape(-1, channels).mean(dim=1)
    if sample_rate != target_rate:
        values = torch.nn.functional.interpolate(
            values.reshape(1, 1, -1),
            size=round(values.numel() * target_rate / sample_rate),
            mode="linear",
            align_corners=False,
        ).reshape(-1)
    return values, target_rate


def main() -> None:
    args = _arguments()
    if not args.input.is_file():
        raise FileNotFoundError(f"Input audio was not found: {args.input}")
    if args.sample_rate not in (8_000, 16_000):
        raise ValueError("Silero VAD supports 8000 or 16000 Hz output")
    if not 0 <= args.threshold <= 1:
        raise ValueError("--threshold must be between 0 and 1")

    from silero_vad import get_speech_timestamps, load_silero_vad

    audio, sample_rate = _read_wave(args.input, args.sample_rate)
    model = load_silero_vad()
    timestamps = get_speech_timestamps(
        audio,
        model,
        threshold=args.threshold,
        sampling_rate=sample_rate,
        min_speech_duration_ms=args.min_speech_duration_ms,
        min_silence_duration_ms=args.min_silence_duration_ms,
    )
    intervals = [
        {
            "id": f"speech-{index:04d}",
            "startSeconds": timestamp["start"] / sample_rate,
            "endSeconds": timestamp["end"] / sample_rate,
            "speechProbability": None,
        }
        for index, timestamp in enumerate(timestamps, start=1)
    ]
    args.output_path.parent.mkdir(parents=True, exist_ok=True)
    args.output_path.write_text(json.dumps(intervals), encoding="utf-8")
    print(json.dumps(intervals))
