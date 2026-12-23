"""Follows one voice in a room with others: whoever said "Hey Bolt".

Without it, a voice detector alone never hears the end of a request while others are talking: Bolt recorded for 13 s and wrote
down their words instead (hard voice test, 2026-12-22). This compares the sound now with the sound of "Hey Bolt" itself: the
voice, as Whisper base's encoder hears it (agent/ear.py), and how loud it is next to the wake word and to the room. Nothing
about the voice is kept after the request. Trained by training/ear on 693 computer-made voices (see docs/DEVLOG.md).
"""
from pathlib import Path

import numpy as np

RATE, STEP, SIZE = 16000, 320, 32000


def levels(a: np.ndarray) -> np.ndarray:
    """Loudness in dB every 20 ms, counting only the pitches speech is made of (300 to 3400 Hz)."""
    x = np.lib.stride_tricks.sliding_window_view(np.pad(a, (160, 480)), 640)[::STEP][: len(a) // STEP]
    f = np.abs(np.fft.rfft(x * np.hanning(640), axis=1)) ** 2
    return 10 * np.log10(f[:, 12:136].sum(1) + 1e-9)


class Follower:
    def __init__(self, ear, model: Path):
        import onnxruntime as ort
        o = ort.SessionOptions()
        o.intra_op_num_threads = o.inter_op_num_threads = 1
        self.ear, self.net = ear, ort.InferenceSession(str(model), o, providers=["CPUExecutionProvider"])
        self.wake = None

    @staticmethod
    def _last(a):
        a = np.asarray(a, np.float32)[-SIZE:]
        return np.pad(a, (SIZE - len(a), 0)), len(a) // STEP

    def _loud(self, a):
        x, n = self._last(a)
        v = levels(x * 30)                                   # the scale it was trained at; only the smallest sounds care
        if n < 100:
            v[: 100 - n] = v[100 - n]
        return v

    def start(self, before: np.ndarray) -> float:
        """before: the sound up to just after "Hey Bolt". Returns how much louder that was than the room, in dB."""
        v = self._loud(before)
        self.voice, self.room = float(np.quantile(v[-55:], 0.85)), float(np.quantile(v, 0.15))
        self.wake = self.ear.hear([self._last(before)[0]]), np.clip((v - self.voice) / 10, -4, 4)[None].astype(np.float32)
        return self.voice - self.room

    def quiet_now(self, sound: np.ndarray) -> float:
        """How much louder "Hey Bolt" was than this short piece of sound, in dB."""
        return self.voice - float(np.quantile(levels(np.asarray(sound, np.float32) * 30), 0.85))

    def talking(self, sound: np.ndarray) -> float:
        """How sure it is (0 to 1) that the same person was talking in the newest quarter of a second."""
        v = self._loud(sound)
        loud = np.stack([(v - self.voice) / 10, (v - self.room) / 10, np.full(100, (self.voice - self.room) / 10)], 1)
        y = self.net.run(None, {"wake": self.wake[0], "wake_loud": self.wake[1], "now": self.ear.hear([self._last(sound)[0]]),
                                "now_loud": np.clip(loud, -4, 4)[None].astype(np.float32)})[0][0]
        return float((1 / (1 + np.exp(-y[-14:-1]))).mean())
