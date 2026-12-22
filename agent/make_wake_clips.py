r"""Makes wake-word training clips for openWakeWord, in many voices and accents.

    .venv\Scripts\python.exe -I make_wake_clips.py ..\training\hey_bolt hey_bolt    ("Hey Bolt", the app's name since 2026-12-08)
    .venv\Scripts\python.exe -I make_wake_clips.py ..\training\hey_mira             ("Hey Mira", the old name)

The first "Hey Mira" model learned from one synthetic voice and missed natural, quick ways of saying it.
This adds Kokoro's 54 voices (US, UK, Indian, Spanish, French, Italian, Portuguese, Japanese and Chinese
accents speaking English) at different speeds, plus look-alike phrases as "not the wake word" examples.
"Mira" is given as sounds ("MEE-ruh"), not spelling: Kokoro reads the spelling "Mira" as "MY-ruh".

Voices are split by speaker: the test clips use 8 voices the model never trains on.
Writes 16 kHz mono 16-bit WAVs to <out>/clips/{positive_train,positive_test,negative_train,negative_test},
ready to copy into openWakeWord's training folders (see training/hey_mira/README.md).
Needs: models/kokoro (setup_models.py) and <out>/voices/*.bin (all Kokoro voices).
"""
import json, os, random, sys, time
from pathlib import Path

import numpy as np
import onnxruntime as ort
import scipy.io.wavfile
from scipy.signal import resample_poly

ROOT = Path(__file__).resolve().parent
KOKORO = ROOT / "models" / "kokoro"

# Wake phrases. Positives are given as sounds (misaki/Kokoro symbols), with a weight; spelling can be misread.
# ˈ = stress. i = "ee", ɹ = r, ɾ = tapped r, ə = "uh", A = "ay", O = US "oh", Q = UK "oh", o/e = pure vowels,
# ː = long, ʈ = Indian hard t.
PHRASES = {}
# "Hey Mira" as misaki/Kokoro sounds. ˈ = stress. i = "ee", ɹ = r, ə = "uh", A = "ay", I = "eye".
_MIRA_POS = [
    ("hˈA mˈiɹə", 6),     # hey MEE-ruh (the main way)
    ("hˌA mˈiɹə", 4),     # lighter "hey"
    ("hˈA, mˈiɹə", 3),    # small pause
    ("hˈA mˈiɹɑ", 3),     # MEE-rah
    ("hA mˈiɹə", 3),      # quick, run together
    ("hɛ mˈiɹə", 2),      # "heh-meera"
    ("həmˈiɹə", 2),       # "hemira", fully run together
    ("hˈA mˈɪɹə", 2),     # shorter i
    ("hˈA mˈiɹə!", 2),
    ("hˈA mˈiɹə?", 1),
    ("hˈA mˈIɹə", 1),     # some people will say MY-ra
]
_MIRA_NEG = [
    "Hey Maria.", "Hey Siri.", "Hey there.", "Mirror.", "A mirror.", "Hey Mike.", "Okay, here.", "Hey Amir.",
    "Hey Nina.", "Hey Tara.", "Hey Vera.", "Hey Kira.", "Hey Lyra.", "Hey, near here.", "Hey Mia.", "Hey Mila.",
    "Hey Lisa.", "Hey Rita.", "Hey Sara.", "Hey Mina.", "Hey Mister.", "Hey Mary.", "My era.", "Hey, I'm here.",
    "Camera.", "Hey Miriam.", "Hey Emma.", "Hey Google.", "Hey Alexa.", "Okay Google.", "Hey Cortana.",
    "Hey Mira's friend called.",
]
_MIRA_SOUNDS = ["hˈA mˈɑɹə", "hˈA mˈɛɹi", "hˈA ˈIɹə", "hˈA nˈiɹə", "mˈiɹə", "hˈA mˈiə", "hˈA mˈIəɹ"]
PHRASES["hey_mira"] = (_MIRA_POS, _MIRA_NEG, _MIRA_SOUNDS)

PHRASES["hey_bolt"] = _BOLT = (
    [
        ("hˈA bˈOlt", 6),     # hey BOLT (US)
        ("hˌA bˈOlt", 4),     # lighter "hey"
        ("hˈA, bˈOlt", 3),    # small pause
        ("hA bˈOlt", 3),      # quick, run together
        ("hˈe bˈolt", 4),     # Indian English: pure "e" and "o"
        ("hˈe bˈoːlʈ", 3),    # Indian English: long "o", hard t
        ("hˈA bˈOlʈ", 2),
        ("hˈA bˈQlt", 2),     # British "oh"
        ("hɛ bˈOlt", 2),
        ("hˈA bˈOl", 1),      # t barely said
        ("hˈA bˈOlt!", 2),
        ("hˈA bˈOlt?", 1),
    ],
    [
        "Hey bold.", "Hey Bob.", "Hey Paul.", "Hey Colt.", "Hey volt.", "Hey boat.", "Hey bowl.", "Hey both.",
        "Hey ball.", "Hey Bolton.", "A bolt.", "Bolt.", "Hey bot.", "Hey Holt.", "Hey pole.", "Hey, I bought it.",
        "Hey Mira.", "Hey Siri.", "Hey Google.", "Hey Alexa.", "Okay.", "Hey there.", "Hey, hold on.",
        "Usain Bolt is fast.", "A lightning bolt.", "It's bolted shut.", "Hey, bolt the door.", "Hey Boldy.",
        "Hey Baldev.", "Hey Bhola.", "Hey bro.", "Hey, both of you.",
    ],
    ["bˈOlt", "bˈoːlʈ", "hˈA bˈOld", "hˈA bˈOt", "hˈA bˈɔl", "hˈA vˈOlt", "hˈe bˈoːl", "hˈA bˈɑlt"],
)
# Extra round for Indian English voices (hf_/hm_): mostly the Indian ways of saying it, and Indian "boat"/"bold".
PHRASES["hey_bolt_in"] = (
    [("hˈe bˈolt", 5), ("hˈe bˈoːlʈ", 5), ("hˈA bˈOlʈ", 3), ("he bˈoːlʈ", 3), ("hˈe, bˈoːlʈ", 2), ("hˈA bˈOlt", 2)],
    _BOLT[1],
    _BOLT[2] + ["hˈe bˈoːʈ", "hˈe bˈoːt", "hˈe bˈoːlɖ", "hˈe bˈɑb", "hˈe bˈoːl", "bˈoːlʈ"],
)
# Soft "l" round (2026-12-22): speech to text heard real Indian English takes as "Hey Bort", "Hey Burt" and "Hey board".
# The l is nearly an r or a longer vowel, and the b can be light. The earlier rounds only had a clear l, and missed these.
PHRASES["hey_bolt_soft"] = (
    [("hˈA bˈɔɹt", 5), ("hˈe bˈɔːɹʈ", 4), ("hˈA bˈɜɹt", 4), ("hˈe bˈɔːʈ", 3), ("hˈA bˈɔːlt", 3), ("hˈe bˈɔlʈ", 3),
     ("hA bˈɔɹt", 3), ("hə bˈɔɹt", 2), ("ˈA bˈɔɹt", 2), ("hˈe bˈoːɹʈ", 3), ("hˈA bˈOɹt", 2), ("hˈe, bˈɔɹʈ", 1), ("hˈA bˈɔɹ", 1)],
    _BOLT[1] + ["A word.", "In a word.", "What about it?", "About.", "Hello world.", "Hey, what?", "A vote.", "Hey bird.",
                "Report.", "Airport.", "Support.", "He bought it.", "They were.", "Heyday.", "Abort.", "Hey, wait."],
    ["bˈɔɹt", "bˈɜɹt", "ɹəpˈɔɹt", "hˈA pˈɔɹt", "hˈA ʃˈɔɹt", "hˈA kˈɔɹt", "hˈA bˈɔɹɪŋ", "hˈA bˈɛt", "hˈA bˈAt"],
)
TEST_VOICES = {"af_river", "am_eric", "bf_lily", "bm_lewis", "hf_beta", "hm_psi", "if_sara", "zm_yunxi"}
PER_VOICE = {"positive_train": 70, "positive_test": 60, "negative_train": 30, "negative_test": 25}


def main():
    POSITIVE, NEGATIVE_TEXT, NEGATIVE_SOUNDS = PHRASES[sys.argv[2] if len(sys.argv) > 2 else "hey_mira"]
    out = Path(sys.argv[1]).resolve()
    voices = sorted(p.stem for p in (out / "voices").glob("*.bin"))
    # Optional extra round (e.g. more Indian English): WAKE_VOICES=hf_alpha,hm_omega WAKE_SEED=11 WAKE_TAG=kokoro2
    only = [v for v in os.environ.get("WAKE_VOICES", "").split(",") if v]
    if only:
        voices = [v for v in voices if v in only]
    tag = os.environ.get("WAKE_TAG", "kokoro")
    if not voices:
        sys.exit(f"No voices in {out / 'voices'}")
    clips = out / "clips"
    for d in PER_VOICE:
        (clips / d).mkdir(parents=True, exist_ok=True)

    vocab = json.loads((KOKORO / "tokenizer.json").read_text(encoding="utf-8"))["model"]["vocab"]
    so = ort.SessionOptions(); so.log_severity_level = 3
    so.intra_op_num_threads = int(os.environ.get("WAKE_THREADS", "0"))      # 0 = all; set it when running several at once
    sess = ort.InferenceSession(str(KOKORO / "model_quantized.onnx"), so, providers=["CPUExecutionProvider"])
    names = [i.name for i in sess.get_inputs()]
    sys.path.insert(0, str(ROOT))
    from misaki import en
    from natural_voice import _Guess
    guess = _Guess(KOKORO / "g2p_en.npz")
    g2p = en.G2P(trf=False, british=False, fallback=lambda tk: ((guess.misaki(tk.text) or None), 1))
    neg_sounds = [g2p(t)[0] for t in NEGATIVE_TEXT] + NEGATIVE_SOUNDS

    rng = random.Random(int(os.environ.get("WAKE_SEED", "7")))
    pos_pool = [p for p, w in POSITIVE for _ in range(w)]

    def speak(ps: str, style: np.ndarray, speed: float) -> np.ndarray:
        ids = [vocab[c] for c in ps if c in vocab]
        feed = dict(zip(names, [np.array([[0, *ids, 0]], np.int64), style[len(ids)], np.array([speed], np.float32)]))
        a = sess.run(None, feed)[0].reshape(-1)
        a = resample_poly(a, 2, 3)                                    # 24 kHz -> 16 kHz
        loud = np.flatnonzero(np.abs(a) > 0.02 * np.abs(a).max())     # trim silence, keep ~60 ms each side
        if len(loud):
            a = a[max(0, loud[0] - 960): loud[-1] + 960]
        a = a / (np.abs(a).max() + 1e-9) * rng.uniform(0.3, 0.95)    # varied loudness
        return (a * 32767).astype(np.int16)

    t0, n = time.perf_counter(), 0
    for v in voices:
        style = np.fromfile(out / "voices" / f"{v}.bin", dtype=np.float32).reshape(-1, 1, 256)
        test = v in TEST_VOICES
        for kind in ("positive", "negative"):
            split = f"{kind}_{'test' if test else 'train'}"
            for i in range(PER_VOICE[split]):
                ps = rng.choice(pos_pool if kind == "positive" else neg_sounds)
                # People say "Hey Mira" fast (0.3-0.5 s measured on real takes), so most clips are quick.
                speed = rng.uniform(0.8, 1.3) if rng.random() < 0.35 else rng.uniform(1.3, 2.0)
                scipy.io.wavfile.write(clips / split / f"{tag}_{v}_{i:03d}.wav", 16000, speak(ps, style, speed))
                n += 1
        print(f"{v:14} done, {n} clips, {time.perf_counter() - t0:.0f}s", flush=True)
    print({d: len(list((clips / d).glob('*.wav'))) for d in PER_VOICE})


if __name__ == "__main__":
    main()
