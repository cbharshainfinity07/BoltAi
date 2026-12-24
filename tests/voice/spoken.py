"""Makes spoken tests: a computer voice says "Hey Bolt, ...", with room sound added, as 16 kHz WAV files.

Voices are Kokoro voices the wake word never trained on. Room echo (MIT impulse responses), everyday noise (ESC-50) and
music come from training/hey_mira/data on the developer's PC. That data can't be in the public repo, so without it (in the
cloud tests) echo, a noisy room and music are generated here instead: similar, but not the same difficulty.
"""
import json, os, random, sys, wave
from pathlib import Path

import numpy as np
import scipy.io.wavfile
from scipy.signal import fftconvolve, resample_poly

ROOT = Path(__file__).resolve().parents[2]
AGENT, DATA = Path(os.environ.get("BOLT_AGENT_DIR") or ROOT / "agent"), ROOT / "training" / "hey_mira" / "data"
sys.path.insert(0, str(AGENT))
SR = 16000

# name: (what it is, wake sounds, speed, loudness of the voice, room echo, background, how much louder the voice is in dB)
CONDITIONS = {
    "clear":  ("Clear voice, quiet room",       "hˈA bˈOlt", 1.0, 0.35, False, None, 0),
    "indian": ("Indian accent, soft l",         "hˈe bˈɔːɹʈ", 1.1, 0.30, False, None, 0),
    "fast":   ("Fast and casual, one breath",   "hA bˈOlt", 1.35, 0.30, False, None, 0),
    "quiet":  ("Quiet voice",                   "hˈA bˈOlt", 1.0, 0.05, False, None, 0),
    "far":    ("Across the room, with echo",    "hˈA bˈOlt", 1.0, 0.08, True, None, 0),
    "noise":  ("Household noise",               "hˈA bˈOlt", 1.0, 0.30, False, "esc50", 10),
    "music":  ("Music playing",                 "hˈA bˈOlt", 1.0, 0.30, False, "fma", 10),
}
EXTRA_VOICES = ROOT / "training" / "hey_bolt" / "voices"
VOICES = {"indian": ["hf_beta", "hm_psi"]}
OTHERS = ["af_river", "am_eric", "bf_lily", "bm_lewis"]


class Speaker:
    def __init__(self):
        from natural_voice import NaturalVoice, speakable
        self.nv, self.speakable = NaturalVoice(AGENT / "models" / "kokoro"), speakable

    def _say(self, voice, speed, text="", sounds=""):
        nv = self.nv
        if voice not in nv.styles:
            nv.styles[voice] = np.fromfile(EXTRA_VOICES / f"{voice}.bin", np.float32).reshape(-1, 1, 256)
        ps = sounds or nv._g2p(voice)(self.speakable(text))[0].replace("❓", "")
        ids = [nv.vocab[c] for c in ps if c in nv.vocab][:509]
        a = nv.sess.run(None, dict(zip(nv.inputs, [np.array([[0, *ids, 0]], np.int64), nv.styles[voice][len(ids)], np.array([speed], np.float32)])))[0].reshape(-1)
        a = resample_poly(a, 2, 3)
        k = np.flatnonzero(np.abs(a) > 0.02 * np.abs(a).max())
        return a[max(0, k[0] - 480): k[-1] + 960] / np.abs(a).max()

    def _room(self, size, seed):
        """A fan's low rumble with someone else talking."""
        g = np.random.default_rng(seed)
        f = np.fft.rfft(g.normal(0, 1, size))
        rumble = np.fft.irfft(f / np.sqrt(np.arange(len(f)) + 20.0), size)
        talk = np.resize(self._say(random.Random(seed).choice(["am_puck", "af_bella"]) if (EXTRA_VOICES / "am_puck.bin").exists() else "af_heart", 1.0,
                                   text="So I went to the market yesterday and it was completely full, we waited almost an hour."), size)
        return rumble / rumble.std() + 0.8 * talk / talk.std()

    @staticmethod
    def _music(size, seed):
        """A plucked chord pattern with a beat."""
        g, a = np.random.default_rng(seed), np.zeros(size + SR)
        for k in range(int(size / SR / 0.25) + 1):
            i, t = int(k * 0.25 * SR), np.arange(int(0.5 * SR)) / SR
            hz = 220 * 2 ** (g.choice([0, 3, 7, 10, 12, 15]) / 12)
            note = sum(np.sin(2 * np.pi * hz * h * t) / h for h in (1, 2, 3)) * np.exp(-t * 7)
            if k % 2 == 0:
                note = note + 2 * np.sin(2 * np.pi * 60 * t) * np.exp(-t * 25)
            m = min(len(note), len(a) - i)
            a[i:i + m] += note[:m]
        return a[:size]

    def make(self, out: Path, text: str, condition: str, seed: int, wake=True, gap=None, voice=None):
        """Writes the WAV and returns the voice used. gap: silence between "Hey Bolt" and the request, in seconds."""
        _, sounds, speed, loud, echo, bg, snr = CONDITIONS[condition]
        rng = random.Random(seed)
        voice = voice or rng.choice(VOICES.get(condition, OTHERS))
        parts = [np.zeros(int(0.8 * SR))]
        if wake:
            parts += [self._say(voice, speed, sounds=sounds), np.zeros(int((gap if gap is not None else 0.12 if condition == "fast" else 0.45) * SR))]
        if text:
            parts.append(self._say(voice, speed, text=text))
        a = np.concatenate(parts + [np.zeros(int(1.8 * SR))])
        if echo:
            if (DATA / "mit").exists():
                sr, ir = scipy.io.wavfile.read(rng.choice(sorted((DATA / "mit" / "16khz").glob("*.wav"))))
            else:                                                    # a direct sound, then a fading echo of about 0.4 s
                t = np.arange(int(0.4 * SR)) / SR
                ir = np.random.default_rng(seed).normal(0, 0.12, len(t)) * np.exp(-t / 0.09)
                ir[0] = 1.0
            ir = ir.astype(np.float64) if ir.ndim == 1 else ir[:, 0].astype(np.float64)
            a = fftconvolve(a, ir / np.abs(ir).max())[: len(a)]
        a = a / np.abs(a).max() * loud
        if bg:
            if (DATA / "background" / bg).exists():
                sr, n = scipy.io.wavfile.read(rng.choice(sorted((DATA / "background" / bg).glob("*.wav"))))
            else:
                n = self._room(len(a), seed) if bg == "esc50" else self._music(len(a), seed)
            n = (n if n.ndim == 1 else n[:, 0]).astype(np.float64)
            n = np.resize(n, len(a))
            speech = a[np.abs(a) > 0.05 * loud]
            n *= np.sqrt(np.mean(speech ** 2)) / (np.sqrt(np.mean(n ** 2)) + 1e-9) / 10 ** (snr / 20)
            a = a + n
        a = a + np.random.default_rng(seed).normal(0, 0.0004, len(a))      # a microphone's own hiss
        out.parent.mkdir(parents=True, exist_ok=True)
        with wave.open(str(out), "wb") as w:
            w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR)
            w.writeframes((np.clip(a, -1, 1) * 32767).astype("<i2").tobytes())
        return voice
