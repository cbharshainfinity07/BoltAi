"""Bolt's second ear: hears "Hey Bolt" through loud noise and other people talking.

The wake word models are tiny, and the strict check asks Whisper whether it would WRITE "Hey Bolt"; both fail when others are
talking. This listens to what Whisper base's encoder HEARS in the last 2 seconds (100 steps of 512 numbers), with a small network
of its own trained on "Hey Bolt" in crowds, fans, traffic, music and echo. Looking at only 2 seconds instead of Whisper's usual 30
makes it about 50 times faster: 11 ms on 2 threads (i5-13450HX). Trained by training/ear (see docs/DEVLOG.md).
"""
from pathlib import Path

import numpy as np

SECONDS, RATE = 2, 16000
SIZE = SECONDS * RATE


class Ear:
    def __init__(self, whisper, head: Path):
        import onnxruntime as ort
        o = ort.SessionOptions()
        o.intra_op_num_threads = o.inter_op_num_threads = 1
        self.whisper, self.head = whisper, ort.InferenceSession(str(head), o, providers=["CPUExecutionProvider"])

    def hear(self, sounds) -> np.ndarray:
        """What the encoder hears in each 2 s sound: (n, 100, 512)."""
        f = []
        for x in sounds:
            x = np.asarray(x, np.float32)[-SIZE:]
            x = np.pad(x, (SIZE - len(x), 0))
            f.append(self.whisper.feature_extractor(x / (np.abs(x).max() + 1e-6) * 0.5)[:, :SECONDS * 100])
        return np.asarray(self.whisper.encode(np.stack(f)), dtype=np.float32)

    def scores(self, sounds) -> np.ndarray:
        """For each sound: how sure it is that "Hey Bolt" was said, ending in the last half second. Above 0 is more likely than not."""
        return self.head.run(None, {"heard": self.hear(sounds)})[0].reshape(-1)
