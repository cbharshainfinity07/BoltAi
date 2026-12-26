"""Whisper small.en the way Bolt uses it.

Whisper always listens to 30 seconds, filled up with silence. On two processor cores that takes 4 s, and 0.5 s for a window of 6 s
(measured 2026-12-26). A plain Whisper gets confused by a short window; Bolt's own speech model from "bolt-speech-2" on has learned them.
"""
import re
from pathlib import Path

import numpy as np

SR = 16000


def load(folder, threads: int):
    from faster_whisper import WhisperModel
    w = WhisperModel(str(folder), device="cpu", compute_type="int8", cpu_threads=threads)
    w.short = knows_short(folder)
    return w


def knows_short(folder) -> bool:
    note = Path(folder) / "bolt-speech.txt"
    m = re.search(r"bolt-speech-(\d+)", note.read_text(encoding="utf-8")) if note.exists() else None
    return bool(m) and int(m[1]) >= 2


def window(whisper, samples: int) -> int:
    """How much sound the model gets for a request of so many samples."""
    if not getattr(whisper, "short", False):
        return 30 * SR
    half = SR // 2
    return min(30 * SR, max(6 * SR, -(-(samples + 2 * SR // 5) // half) * half))


def encode(whisper, pcm: np.ndarray) -> np.ndarray:
    x = pcm[-30 * SR:]
    n = window(whisper, len(x))
    x = x[-n:]
    return np.asarray(whisper.encode(whisper.feature_extractor(np.pad(x, (0, n - len(x))))[:, : n // 160]))
