r"""Bolt's natural reply voices: Kokoro-82M (Apache-2.0) run with ONNX Runtime, all on this PC.

Text -> phonemes: misaki (Apache-2.0) with spaCy's small English model (MIT). misaki would normally ask
espeak-ng (GPL-3.0) about words it doesn't know (names: "Bieber", "Spotify", "Arijit"); Bolt doesn't use
espeak-ng so it can be released open source and sold. Instead unknown words go to g2p_en's small neural
network (Apache-2.0, weights only; the ~30 lines that run it are below), and its ARPAbet output is turned
into misaki's symbols.

Files (agent/models/kokoro, from setup_models.py):
  model_quantized.onnx   Kokoro-82M v1.0, int8 (~89 MB)
  tokenizer.json         phoneme -> token id
  voices/*.bin           one style per voice (af_heart, af_bella, ...; ~0.5 MB each)
  g2p_en.npz             g2p_en checkpoint20 (~3 MB)

Measured on the dev PC (CPU, int8): ~0.3 s for "Volume up.", ~1.3 s for a 5.5 s two-sentence reply.
Sentences are made one after another while the previous one plays.
"""
import json, re, threading
from pathlib import Path

import numpy as np

RATE = 24000
DEFAULT = "af_heart"


def available(d: Path) -> bool:
    return all((d / f).exists() for f in ("model_quantized.onnx", "tokenizer.json", "g2p_en.npz")) and any((d / "voices").glob("*.bin"))


def voices(d: Path) -> list[str]:
    return sorted(p.stem for p in (d / "voices").glob("*.bin"))


# ---------------------------------------------------------------- text -> words misaki can read
# misaki can't read clock times ("01:34" became an unknown symbol and was silently dropped, so "It's 01:34 PM"
# was spoken as "It's PM"). Times, percentages, dates and symbols are turned into words first.
_MONTHS = "January|February|March|April|May|June|July|August|September|October|November|December"


def _n(x: int) -> str:
    from num2words import num2words
    return num2words(x)


def _clock(m: re.Match) -> str:
    h, mins, half = int(m[1]), int(m[2]), (m[3] or "").upper().replace(".", "")
    if half and h == 0:
        h = 12
    words = _n(h) + (" o'clock" if mins == 0 and not half else "" if mins == 0 else
                     f" oh {_n(mins)}" if mins < 10 else f" {_n(mins)}")
    end = "." if (m[3] or "").endswith(".") else ""             # keep a sentence's full stop ("PM.")
    return words + (" " + half if half else "") + end            # plain "AM"/"PM" is read best


def speakable(text: str) -> str:
    from num2words import num2words
    t = re.sub(r"\b(\d{1,2}):(\d{2})(?::\d{2})?(?:\s*([AaPp]\.?[Mm]\.?))?(?![\w:])", _clock, text)
    t = re.sub(r"\b(\d{1,2})\s+(" + _MONTHS + r")\b", lambda m: f"the {num2words(int(m[1]), to='ordinal')} of {m[2]}", t)
    t = re.sub(r"\b(" + _MONTHS + r")\s+(\d{1,2})\b(?!\s*:)", lambda m: f"{m[1]} {num2words(int(m[2]), to='ordinal')}", t)
    t = re.sub(r"(\d+(?:\.\d+)?)\s*%", r"\1 percent", t)
    t = t.replace("&", " and ").replace("·", ",").replace("—", ", ").replace("–", ", ")
    t = re.sub(r"\b0+(\d)", r"\1", t)                               # "05" -> "5"
    return re.sub(r"\s{2,}", " ", t).strip()


# ---------------------------------------------------------------- unknown words: g2p_en's GRU, ARPAbet -> misaki
_G = ["<pad>", "<unk>", "</s>"] + list("abcdefghijklmnopqrstuvwxyz")
_P = ["<pad>", "<unk>", "<s>", "</s>"] + (
    "AA0 AA1 AA2 AE0 AE1 AE2 AH0 AH1 AH2 AO0 AO1 AO2 AW0 AW1 AW2 AY0 AY1 AY2 B CH D DH EH0 EH1 EH2 ER0 ER1 ER2 "
    "EY0 EY1 EY2 F G HH IH0 IH1 IH2 IY0 IY1 IY2 JH K L M N NG OW0 OW1 OW2 OY0 OY1 OY2 P R S SH T TH UH0 UH1 UH2 "
    "UW UW0 UW1 UW2 V W Y Z ZH").split()
_VOW = {"AA": "ɑ", "AE": "æ", "AH": "ʌ", "AO": "ɔ", "AW": "W", "AY": "I", "EH": "ɛ", "ER": "ɜɹ", "EY": "A",
        "IH": "ɪ", "IY": "i", "OW": "O", "OY": "Y", "UH": "ʊ", "UW": "u"}
_CON = {"B": "b", "CH": "ʧ", "D": "d", "DH": "ð", "F": "f", "G": "ɡ", "HH": "h", "JH": "ʤ", "K": "k", "L": "l",
        "M": "m", "N": "n", "NG": "ŋ", "P": "p", "R": "ɹ", "S": "s", "SH": "ʃ", "T": "t", "TH": "θ", "V": "v",
        "W": "w", "Y": "j", "Z": "z", "ZH": "ʒ"}


class _Guess:
    """How an unknown word is probably said (g2p_en, Kyubyong Park & Jongseok Kim, Apache-2.0)."""

    def __init__(self, path: Path):
        self.v = dict(np.load(path))

    def _cell(self, x, h, p):
        v = self.v
        a = x @ v[p + "_w_ih"].T + v[p + "_b_ih"]
        b = h @ v[p + "_w_hh"].T + v[p + "_b_hh"]
        k = a.shape[-1] * 2 // 3
        r, z = np.split(1 / (1 + np.exp(-(a[:, :k] + b[:, :k]))), 2, -1)
        n = np.tanh(a[:, k:] + r * b[:, k:])
        return (1 - z) * n + z * h

    def arpabet(self, word: str) -> list[str]:
        w = [c for c in word.lower() if c in _G[3:]]
        if not w:
            return []
        x = np.take(self.v["enc_emb"], [[_G.index(c) for c in w] + [2]], axis=0)
        h = np.zeros((1, self.v["enc_w_hh"].shape[1]), np.float32)
        for t in range(x.shape[1]):
            h = self._cell(x[:, t, :], h, "enc")
        d, out = np.take(self.v["dec_emb"], [2], axis=0), []
        for _ in range(20):
            h = self._cell(d, h, "dec")
            p = int((h @ self.v["fc_w"].T + self.v["fc_b"]).argmax())
            if p == 3:
                break
            out.append(_P[p])
            d = np.take(self.v["dec_emb"], [p], axis=0)
        return out

    def misaki(self, word: str) -> str:
        s = ""
        for a in self.arpabet(word):
            base = a.rstrip("012"); st = a[len(base):]
            if base in _VOW:
                v = _VOW[base]
                if st == "0":
                    v = {"ʌ": "ə", "ɜɹ": "əɹ"}.get(v, v)
                s += {"1": "ˈ", "2": "ˌ"}.get(st, "") + v
            else:
                s += _CON.get(base, "")
        return s


# ---------------------------------------------------------------- Kokoro
class NaturalVoice:
    def __init__(self, d: Path):
        import onnxruntime as ort
        from misaki import en
        self.dir = d
        self.guess = _Guess(d / "g2p_en.npz")
        fb = lambda tk: ((self.guess.misaki(tk.text) or None), 1)
        self.g2p = {"a": en.G2P(trf=False, british=False, fallback=fb)}
        self._en, self._fb = en, fb
        self.vocab = json.loads((d / "tokenizer.json").read_text(encoding="utf-8"))["model"]["vocab"]
        so = ort.SessionOptions()
        so.log_severity_level = 3
        self.sess = ort.InferenceSession(str(d / "model_quantized.onnx"), so, providers=["CPUExecutionProvider"])
        self.inputs = [i.name for i in self.sess.get_inputs()]
        self.styles: dict[str, np.ndarray] = {}
        self.lock = threading.Lock()

    def _style(self, voice: str) -> np.ndarray:
        if voice not in self.styles:
            p = self.dir / "voices" / f"{voice}.bin"
            if not p.exists():
                p = self.dir / "voices" / f"{DEFAULT}.bin"
            self.styles[voice] = np.fromfile(p, dtype=np.float32).reshape(-1, 1, 256)
        return self.styles[voice]

    def _g2p(self, voice: str):
        accent = "b" if voice.startswith("b") else "a"     # bf_/bm_ voices are British English
        if accent not in self.g2p:
            self.g2p[accent] = self._en.G2P(trf=False, british=accent == "b", fallback=self._fb)
        return self.g2p[accent]

    def speak(self, text: str, voice: str = DEFAULT, speed: float = 1.0) -> np.ndarray:
        """One sentence -> int16 audio at RATE."""
        with self.lock:
            ps, _ = self._g2p(voice)(speakable(text))
            if "❓" in ps:      # a word misaki couldn't read is skipped; log it so gaps don't go unnoticed
                print(f"natural voice: couldn't read part of {len(text)} characters", flush=True)
            ps = ps.replace("❓", "")
            ids = [self.vocab[c] for c in ps if c in self.vocab][:509]
            if not ids:
                return np.zeros(0, np.int16)
            style = self._style(voice)[len(ids)]
            feed = dict(zip(self.inputs, [np.array([[0, *ids, 0]], np.int64), style, np.array([speed], np.float32)]))
            a = self.sess.run(None, feed)[0].reshape(-1)
        return (np.clip(a, -1, 1) * 32767).astype(np.int16)

    @staticmethod
    def sentences(text: str) -> list[str]:
        return [s for s in re.split(r"(?<=[.!?])\s+", text.strip()) if s]
