#!/usr/bin/env python3
"""Run a sherpa-onnx ASR candidate against the synthetic TTS corpus.

This is an offline file-decode comparison, not a live microphone benchmark.
It uses no VAD and no hotword rescoring unless ``--hotwords-score`` is given.
The reported latency is model decode time only, not phrase-end-to-route
latency.
"""
from __future__ import annotations

import argparse
import csv
import json
import math
import platform
import time
import unicodedata
from pathlib import Path

import psutil
import sherpa_onnx
import soundfile as sf

SAMPLE_RATE = 16000

TARGETS = {
    "ja_dot": {"text": "ハロードット", "target": "dot", "lang": "ja"},
    "ja_muse": {"text": "ハローミューズ", "target": "muse", "lang": "ja"},
    "en_dot": {"text": "Hey Dot", "target": "dot", "lang": "en"},
    "en_muse": {"text": "Hey Muse", "target": "muse", "lang": "en"},
}

MODELS = {
    "reazonspeech-ja": {
        "dir": "sherpa-onnx-zipformer-ja-reazonspeech-2024-08-01",
        "kind": "transducer",
        "files": {
            "encoder": "encoder-epoch-99-avg-1.int8.onnx",
            "decoder": "decoder-epoch-99-avg-1.int8.onnx",
            "joiner": "joiner-epoch-99-avg-1.int8.onnx",
            "tokens": "tokens.txt",
        },
        "languages": ["ja"],
        "license": "Apache-2.0 (ReazonSpeech k2 v2 model); sherpa-onnx itself Apache-2.0",
        "hotwords": True,
    },
    "reazonspeech-ja-en": {
        "dir": "sherpa-onnx-zipformer-ja-en-reazonspeech-2025-01-17",
        "kind": "transducer",
        "files": {
            "encoder": "encoder-epoch-35-avg-1.int8.onnx",
            "decoder": "decoder-epoch-35-avg-1.int8.onnx",
            "joiner": "joiner-epoch-35-avg-1.int8.onnx",
            "tokens": "tokens.txt",
        },
        "languages": ["ja", "en"],
        "license": (
            "Export points to reazon-research/reazonspeech-k2-v2-ja-en. "
            "The Japanese-only parent is Apache-2.0, but the bilingual export's "
            "explicit license was not confirmed."
        ),
        "hotwords": True,
    },
    "moonshine-en": {
        "dir": "sherpa-onnx-moonshine-tiny-en-quantized-2026-02-27",
        "kind": "moonshine",
        "files": {
            "encoder": "encoder_model.ort",
            "decoder": "decoder_model_merged.ort",
            "tokens": "tokens.txt",
        },
        "languages": ["en"],
        "license": "MIT (Moonshine English model and code)",
        "hotwords": False,
    },
    "moonshine-ja": {
        "dir": "sherpa-onnx-moonshine-tiny-ja-quantized-2026-02-27",
        "kind": "moonshine",
        "files": {
            "encoder": "encoder_model.ort",
            "decoder": "decoder_model_merged.ort",
            "tokens": "tokens.txt",
        },
        "languages": ["ja"],
        "license": "Moonshine Community License (non-commercial); comparison only",
        "hotwords": False,
    },
}


def normalize(text: str) -> str:
    """NFKC, case-fold, katakana to hiragana, keep letters/numbers and ー."""
    text = unicodedata.normalize("NFKC", text).casefold()
    out: list[str] = []
    for ch in text:
        code = ord(ch)
        if 0x30A1 <= code <= 0x30F6:
            ch = chr(code - 0x60)
        if ch.isalnum() or unicodedata.category(ch).startswith(("L", "N", "M")) or ch == "ー":
            out.append(ch)
    return "".join(out)


def percentile(values: list[float], p: float) -> float | None:
    if not values:
        return None
    ordered = sorted(values)
    index = max(0, min(len(ordered) - 1, math.ceil(p / 100.0 * len(ordered)) - 1))
    return round(ordered[index], 5)


def make_recognizer(model: dict, models_dir: Path, args) -> "sherpa_onnx.OfflineRecognizer":
    root = models_dir / model["dir"]
    files = {key: str(root / name) for key, name in model["files"].items()}
    if model["kind"] == "transducer":
        hotwords_file = ""
        hotwords_score = 0.0
        decoding_method = "greedy_search"
        if args.hotwords_score is not None and model["hotwords"]:
            hotwords_file = str(args.hotwords_file)
            hotwords_score = args.hotwords_score
            decoding_method = "modified_beam_search"
        return sherpa_onnx.OfflineRecognizer.from_transducer(
            encoder=files["encoder"],
            decoder=files["decoder"],
            joiner=files["joiner"],
            tokens=files["tokens"],
            num_threads=args.threads,
            sample_rate=SAMPLE_RATE,
            feature_dim=80,
            decoding_method=decoding_method,
            max_active_paths=args.beam,
            hotwords_file=hotwords_file,
            hotwords_score=hotwords_score,
        )
    return sherpa_onnx.OfflineRecognizer.from_moonshine_v2(
        encoder=files["encoder"],
        decoder=files["decoder"],
        tokens=files["tokens"],
        num_threads=args.threads,
    )


def write_hotwords(path: Path, languages: list[str]) -> None:
    phrases = [info["text"] for info in TARGETS.values() if info["lang"] in languages]
    path.write_text("\n".join(phrases) + "\n", encoding="utf-8")


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model", required=True, choices=sorted(MODELS))
    parser.add_argument("--models-dir", required=True, type=Path)
    parser.add_argument("--tts-dir", required=True, type=Path)
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument("--threads", type=int, default=8)
    parser.add_argument("--beam", type=int, default=4)
    parser.add_argument(
        "--hotwords-score",
        type=float,
        default=None,
        help="Enable hotword rescoring with this score (transducer models only).",
    )
    args = parser.parse_args()

    model = MODELS[args.model]
    languages = model["languages"]
    manifest = json.loads((args.tts_dir / "manifest.json").read_text(encoding="utf-8-sig"))
    clips = [c for c in manifest["clips"] if c["lang"] in languages]
    if not clips:
        raise SystemExit("No clips for this model's languages")

    output = args.output
    output.parent.mkdir(parents=True, exist_ok=True)
    args.hotwords_file = output.with_suffix(".hotwords.txt")
    if args.hotwords_score is not None:
        if not model["hotwords"]:
            raise SystemExit(f"{args.model} does not support hotword rescoring")
        write_hotwords(args.hotwords_file, languages)

    process = psutil.Process()
    rss_before = process.memory_info().rss
    cpu_start = process.cpu_times()
    t0 = time.perf_counter()
    recognizer = make_recognizer(model, args.models_dir, args)
    load_seconds = time.perf_counter() - t0
    rss_loaded = process.memory_info().rss
    peak_rss = rss_loaded

    phrase_map = {
        key: normalize(value["text"])
        for key, value in TARGETS.items()
        if value["lang"] in languages
    }
    rows: list[dict] = []
    for clip in clips:
        path = args.tts_dir / clip["file"]
        if not path.exists():
            raise FileNotFoundError(path)
        samples, sample_rate = sf.read(str(path), dtype="float32")
        if samples.ndim > 1:
            samples = samples.mean(axis=1)
        if sample_rate != SAMPLE_RATE:
            raise ValueError(f"{path}: expected {SAMPLE_RATE} Hz, got {sample_rate}")

        stream = recognizer.create_stream()
        stream.accept_waveform(SAMPLE_RATE, samples)
        t_decode = time.perf_counter()
        recognizer.decode_stream(stream)
        decode_seconds = time.perf_counter() - t_decode
        transcript = stream.result.text
        normalized = normalize(transcript)
        matched = [key for key, phrase in phrase_map.items() if phrase and phrase in normalized]
        matched_targets = [TARGETS[key]["target"] for key in matched]
        expected = clip.get("target", "")
        if clip["kind"] == "target":
            if expected in matched_targets:
                outcome = "correct"
            elif matched_targets:
                outcome = "wrong_target"
            else:
                outcome = "no_match"
        else:
            outcome = "false_wake" if matched_targets else "clean"
        rows.append({
            "clip_id": clip["id"],
            "kind": clip["kind"],
            "lang": clip["lang"],
            "voice": clip.get("voice", ""),
            "rate": clip.get("rate"),
            "volume": clip.get("volume"),
            "text": clip["text"],
            "expected_target": expected,
            "transcript": transcript,
            "matched_targets": ",".join(matched_targets),
            "outcome": outcome,
            "decode_seconds": round(decode_seconds, 5),
        })
        try:
            peak_rss = max(peak_rss, process.memory_info().rss)
        except (psutil.NoSuchProcess, psutil.AccessDenied):
            pass

    cpu_end = process.cpu_times()
    rss_end = process.memory_info().rss
    cpu_seconds = (cpu_end.user + cpu_end.system) - (cpu_start.user + cpu_start.system)

    per_target: dict[str, dict] = {}
    for key, info in TARGETS.items():
        if info["lang"] not in languages:
            continue
        target_rows = [r for r in rows if r["clip_id"] == key]
        decode_times = [r["decode_seconds"] for r in target_rows]
        per_target[key] = {
            "phrase": info["text"],
            "trials": len(target_rows),
            "correct": sum(r["outcome"] == "correct" for r in target_rows),
            "wrong_target": sum(r["outcome"] == "wrong_target" for r in target_rows),
            "no_match": sum(r["outcome"] == "no_match" for r in target_rows),
            "decode_seconds_p50": percentile(decode_times, 50),
            "decode_seconds_p95": percentile(decode_times, 95),
        }
    negative_rows = [r for r in rows if r["kind"] == "negative"]
    cross_fire = sum(
        len(set(r["matched_targets"].split(",")) - {r["expected_target"]})
        for r in rows
        if r["kind"] == "target" and r["matched_targets"]
    )
    all_decode = [r["decode_seconds"] for r in rows]
    summary = {
        "model": args.model,
        "model_files": model["files"],
        "license": model["license"],
        "evaluation": {
            "data": "Windows SAPI TTS, 16 kHz mono WAV; no microphone",
            "pipeline": "direct file decode; no VAD; no streaming endpoint detection",
            "matching": "normalized canonical phrase is a substring of the transcript",
            "hotwords": {
                "enabled": args.hotwords_score is not None,
                "score": args.hotwords_score,
                "phrase_count": sum(1 for v in TARGETS.values() if v["lang"] in languages),
                "decoding_method": (
                    "modified_beam_search" if args.hotwords_score is not None else "greedy_search"
                ),
                "beam": args.beam if args.hotwords_score is not None else None,
            },
            "latency_note": (
                "decode_seconds is ASR decode time alone, not phrase-end-to-route latency. "
                "The sapi_ja_eval.ps1 results in this repository are non-real-time batch runs; the separate wsr_realtime_eval.ps1 covers a non-microphone real-time stream."
            ),
        },
        "environment": {
            "sherpa_onnx": sherpa_onnx.__version__,
            "python": platform.python_version(),
            "platform": platform.platform(),
            "threads": args.threads,
        },
        "per_target": per_target,
        "negatives": {
            "clips": len(negative_rows),
            "false_wake_clips": sum(r["outcome"] == "false_wake" for r in negative_rows),
            "false_wake_clip_ids": [r["clip_id"] for r in negative_rows if r["outcome"] == "false_wake"],
        },
        "cross_fire_events": cross_fire,
        "resources": {
            "rss_before_mb": round(rss_before / 1e6, 1),
            "rss_after_load_mb": round(rss_loaded / 1e6, 1),
            "peak_rss_mb": round(peak_rss / 1e6, 1),
            "rss_end_mb": round(rss_end / 1e6, 1),
            "load_seconds": round(load_seconds, 3),
            "total_wall_seconds": round(sum(all_decode), 3),
            "cpu_seconds": round(cpu_seconds, 3),
            "decode_seconds_p50": percentile(all_decode, 50),
            "decode_seconds_p95": percentile(all_decode, 95),
        },
    }

    output.write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    csv_path = output.with_suffix(".clips.csv")
    with csv_path.open("w", newline="", encoding="utf-8-sig") as handle:
        writer = csv.DictWriter(handle, fieldnames=list(rows[0].keys()))
        writer.writeheader()
        writer.writerows(rows)
    print(json.dumps(summary, ensure_ascii=False, indent=2))


if __name__ == "__main__":
    main()
