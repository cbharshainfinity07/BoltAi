"""Takes other voices and noise out of a request before it is written down (docs/DEVLOG.md, 2026-12-24).

The model is weya-ai/hush (Apache-2.0), which keeps the nearest voice. It knows nothing about whose voice that is, and nothing is kept.
Its cleaned sound alone made Bolt worse (the speech models stumble over what it cuts away); a third of it in the untouched sound
made Bolt better in crowds and noise. Calm rooms are left alone. The sound maths below is that of DeepFilterNet's libdf, in numpy: training/hush/export.py compares the two.
"""
import json
from pathlib import Path

import numpy as np

FFT, HOP, BINS = 320, 160, 64                     # 20 ms pieces, every 10 ms, at 16 kHz; the 64 lowest pitches get the fine treatment
KEEP = float(np.exp(-HOP / 16000))                # how slowly the running levels follow the sound (1 s)
WINDOW = np.sin(np.pi / 2 * np.sin(np.pi * (np.arange(FFT) + .5) / FFT) ** 2).astype(np.float32)


def running(x: np.ndarray, start: np.ndarray) -> np.ndarray:
    out, s = np.empty_like(x), start.astype(np.float32)
    for i, v in enumerate(x):
        s = v * (1 - KEEP) + s * KEEP
        out[i] = s
    return out


class Cleaner:
    MIX = .3                                      # half does as much good and a little more harm
    NOISY = 22.0                                  # dB between the loud and the quiet moments: crowds and noise 7 to 16, calm rooms 35 to 44
    LOUD = .05                                    # as loud as the rooms Hush helped in: as it was, a soft voice came out worse

    def __init__(self, model: Path, threads: int = 2):
        import onnxruntime as ort
        o = ort.SessionOptions()
        o.intra_op_num_threads, o.inter_op_num_threads = threads, 1
        self.net = ort.InferenceSession(str(model), o, providers=["CPUExecutionProvider"])
        self.widths = np.array(json.loads(self.net.get_modelmeta().custom_metadata_map["widths"]))

    def only_voice(self, a: np.ndarray) -> np.ndarray:
        """The nearest voice alone, as the model hears it."""
        a = np.asarray(a, np.float32)
        x = np.pad(a, (HOP, FFT + -len(a) % HOP))
        s = np.fft.rfft(np.lib.stride_tricks.sliding_window_view(x, FFT)[::HOP] * WINDOW, axis=1).astype(np.complex64) / FFT
        bands = 10 * np.log10(np.add.reduceat(np.abs(s) ** 2, np.r_[0, np.cumsum(self.widths)[:-1]], axis=1) / self.widths + 1e-10)
        bands = (bands - running(bands, np.linspace(-60, -90, len(self.widths)))) / 40
        low = s[:, :BINS]
        low = low / np.sqrt(running(np.abs(low), np.linspace(.001, .0001, BINS)))
        two = lambda c: np.stack([c.real, c.imag], -1)[None, None].astype(np.float32)
        y = self.net.run(None, {"spec": two(s), "bands": bands[None, None].astype(np.float32), "low": two(low)})[0][0, 0]
        y = np.fft.irfft((y[..., 0] + 1j * y[..., 1]) * FFT, axis=1) * WINDOW
        out = np.zeros(len(x), np.float32)
        out[: len(y) * HOP] = y[:, :HOP].reshape(-1)
        out[HOP: (len(y) + 1) * HOP] += y[:, HOP:].reshape(-1)
        return out[HOP: HOP + len(a)]

    def noisy(self, a: np.ndarray) -> bool:
        from follow import levels
        low, high = np.quantile(levels(np.asarray(a, np.float32)), [.15, .85])
        return float(high - low) < self.NOISY

    def __call__(self, a: np.ndarray) -> np.ndarray:
        """The untouched sound with some of the voice alone in it, as loud as before."""
        a = np.asarray(a, np.float32)
        was = float(np.sqrt(np.mean(a ** 2))) + 1e-9
        v = self.only_voice(a * (self.LOUD / was))
        v *= was / (float(np.sqrt(np.mean(v ** 2))) + 1e-9)
        x = self.MIX * v + (1 - self.MIX) * a
        return x / max(1.0, float(np.abs(x).max(initial=0)))
