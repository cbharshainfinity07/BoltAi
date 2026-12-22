r"""The hard voice test: hundreds of voices in bad conditions, and hours of real people talking, scored against Siri.

    python -I tests/voice/hard_test.py wake <condition> <out> [voices]      does it wake, and does it hear right?
    python -I tests/voice/hard_test.py talk <LibriSpeech .tar.gz> <out>     how often does ordinary talk wake it?
    python -I tests/voice/hard_test.py report <folder with every out>

.github/workflows/hard-tests.yml runs it on GitHub's free PCs. Every wake word model in agent/models/hey_bolt.onnx and
tests/voice/candidates/ hears exactly the same sounds, so they can be compared fairly. The sound goes through Bolt's own
listening code (Agent._listen and transcribe), only faster than real time.

Voices: Piper libritts_r, 904 speakers (CC BY 4.0). Talk: LibriSpeech dev and test sets (CC BY 4.0), real people reading
aloud, none of whom are in the voice model. Needs piper-tts and soundfile, and training/piper/ (see the workflow).
"""
import collections, json, math, os, queue, sys, tarfile, threading, time
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path

os.environ.setdefault("HF_HUB_OFFLINE", "1")
HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
AGENT, PIPER = ROOT / "agent", ROOT / "training" / "piper" / "en_US-libritts_r-medium.onnx"
sys.path[:0] = [str(HERE), str(AGENT)]
import numpy as np
from scipy.signal import butter, fftconvolve, resample_poly, sosfilt

SR, FRAME = 16000, 1280

# What Bolt is measured against. Wake: Apple, "Personalized Hey Siri" (2018), its best system, tested on 2,800 hours.
# Hearing: Loup Ventures' phone test (July 2018), 800 questions, 99% understood. Different sounds and people: a target, not a duel.
SIRI = {"missed": 0.052, "false_per_hour": 1 / 720, "understood": 0.99}

# name: (what it is, speed (1 = normal, less = faster), loudness, extra)
CONDITIONS = {
    "normal":  ("Normal voice, quiet room", 1.0, 0.25, {}),
    "soft-l":  ("Soft l (\"Hey Bort\")", 1.0, 0.25, {"soft": True}),
    "fast":    ("Very fast, one breath", 0.62, 0.25, {"gap": 0.03}),
    "slow":    ("Slow and drawn out", 1.5, 0.25, {}),
    "quiet":   ("Very quiet voice", 1.0, 0.015, {}),
    "child":   ("High, childlike voice", 1.0, 0.25, {"pitch": 1.3}),
    "far":     ("Across an echoey room", 1.0, 0.06, {"echo": True}),
    "noise":   ("Loud fan or traffic (5 dB)", 1.0, 0.25, {"noise": "rumble", "snr": 5}),
    "people":  ("Other people talking (5 dB)", 1.0, 0.25, {"noise": "people", "snr": 5}),
    "music":   ("Loud music (5 dB)", 1.0, 0.25, {"noise": "music", "snr": 5}),
    "badmic":  ("Cheap, distorting microphone", 1.0, 0.25, {"badmic": True}),
    "worst":   ("Across the room, with people talking", 1.0, 0.08, {"echo": True, "noise": "people", "snr": 8}),
}
SAY = ["what time is it", "open my downloads folder", "set the brightness to forty five percent", "close the calculator", "turn off bluetooth",
       "play some relaxing music on youtube", "make a folder called college notes in documents", "don't shut down the laptop yet",
       "tell me when my battery drops below fifteen percent", "what's the weather in hyderabad tomorrow", "put chrome on the left and notepad on the right",
       "set a timer for thirteen minutes", "set a timer for thirty minutes", "remind me to call priya when my download finishes",
       "take a screenshot and open it", "rename the report file to final report", "how much is eighteen percent of four thousand two hundred",
       "pause the music and turn the volume down", "find the photo I downloaded yesterday", "who won the cricket match last night",
       "switch to dark mode", "open youtube and search for guitar lessons", "move this window to the other side", "what did I copy earlier"]


def installed() -> list[Path]:
    return [p for p in (AGENT / "models" / "hey_bolt.onnx", AGENT / "models" / "hey_bolt_2.onnx") if p.exists()]


def models() -> dict[str, str]:
    return {p.stem: str(p) for p in installed()} | {p.stem: str(p) for p in sorted((HERE / "candidates").glob("*.onnx"))}


def setups() -> dict[str, list[str]]:
    """Which wake word models listen together: Bolt's own as they are now, and Bolt's own with each candidate added."""
    now = [p.stem for p in installed()]
    return {"Bolt now": now} | {f"Bolt now + {n}": now + [n] for n in models() if n not in now}


class Listener:
    """Bolt's first listener and strict check, for every setup at once. Setups that fire together share one check."""

    def __init__(self, checker):
        from wake_check import Trigger
        self.checker, self.sets, self.cache, self.fast = checker, setups(), {}, None
        if (base := AGENT / "models" / "whisper-base").exists():         # a smaller, faster check being tried out
            from faster_whisper import WhisperModel
            from wake_check import WakeCheck
            Listener.shared = getattr(Listener, "shared", None) or WakeCheck(WhisperModel(str(base), device="cpu", compute_type="int8", cpu_threads=2))
            self.fast = Listener.shared
        self.trig, self.todo = {n: Trigger() for n in self.sets}, []

    def feed(self, k, scores, get):
        """scores: {model: score} for frame k; get(a, b): frames a to b. Returns [(setup, frame, kind, check score, fast check score)]."""
        for n, ms in self.sets.items():
            if fired := self.trig[n].feed(max(scores[m] for m in ms)):
                self.todo.append((n, k, fired))
        out = []
        for n, at, kind in [t for t in self.todo if k - t[1] >= (2 if t[2] == "sure" else 0)]:
            self.todo.remove((n, at, kind))
            end = at + (2 if kind == "sure" else 0)
            if end not in self.cache:
                from wake_check import just_the_phrase
                import bolt_agent as B
                x = np.concatenate(get(max(0, at + 1 - B.PRE_ROLL), end + 1)).astype(np.float32) / 32768
                x = just_the_phrase(x)
                self.cache = {e: v for e, v in self.cache.items() if e > end - 50} | {end: (self.checker.score(x), self.fast.score(x) if self.fast else -99.0)}
            out.append((n, at, kind, *self.cache[end]))
        return out


def wake_model(m: dict):
    from openwakeword.model import Model
    return Model(wakeword_models=list(m.values()), inference_framework="onnx", melspec_model_path=str(AGENT / "models/oww/melspectrogram.onnx"),
                 embedding_model_path=str(AGENT / "models/oww/embedding_model.onnx"))


class Voices:
    def __init__(self):
        from piper import PiperVoice
        self.v = PiperVoice.load(str(PIPER))
        self.count = self.v.config.num_speakers

    def say(self, text, speaker, speed=1.0, pitch=1.0):
        from piper import SynthesisConfig
        parts = list(self.v.synthesize(text, syn_config=SynthesisConfig(speaker_id=int(speaker), length_scale=speed * pitch)))
        a = np.concatenate([p.audio_int16_array for p in parts]).astype(np.float64)
        up = int(round(SR / pitch / 10))                     # pitch: played faster, after being spoken slower
        a = resample_poly(a, up, int(round(parts[0].sample_rate / 10)))
        k = np.flatnonzero(np.abs(a) > 0.02 * np.abs(a).max())
        return a[max(0, k[0] - 320): k[-1] + 800] / np.abs(a).max()


def background(kind, size, g, voices):
    if kind == "rumble":
        f = np.fft.rfft(g.normal(0, 1, size))
        a = np.fft.irfft(f / np.sqrt(np.arange(len(f)) + 30.0), size)
        t = np.arange(size) / SR
        return a * (1 + 0.5 * np.sin(2 * np.pi * g.uniform(0.2, 0.6) * t + g.uniform(0, 6)))
    if kind == "people":
        a = np.zeros(size)
        for _ in range(3):
            line = voices.say("So we went to the market yesterday and it was full, then my brother called and said the train was late again, so we waited.", g.integers(voices.count))
            line = np.roll(np.resize(line, size), g.integers(size))
            a += line / (line.std() + 1e-9)
        return a
    a = np.zeros(size + SR)
    beat, root = g.uniform(0.18, 0.3), g.choice([196, 220, 247, 262])
    for k in range(int(size / SR / beat) + 1):
        i, t = int(k * beat * SR), np.arange(int(0.6 * SR)) / SR
        note = sum(np.sin(2 * np.pi * root * 2 ** (n / 12) * h * t) / h for n in g.choice([0, 3, 5, 7, 10, 12, 15], 2) for h in (1, 2, 3, 4)) * np.exp(-t * 5)
        if k % 2 == 0:
            note += 3 * np.sin(2 * np.pi * 55 * t) * np.exp(-t * 20)
        note += 0.8 * g.normal(0, 1, len(t)) * np.exp(-t * 60)
        m = min(len(note), len(a) - i)
        a[i:i + m] += note[:m]
    return a[:size]


def make(voices, cond, text, speaker, seed):
    _, speed, loud, x = CONDITIONS[cond]
    g = np.random.default_rng(seed)
    speed *= g.uniform(0.9, 1.1)
    wake = "[[ h\u02c8e\u026a b\u02c8\u0254\u02d0t ]]" if x.get("soft") else "Hey Bolt!"
    if "gap" in x:
        speech = voices.say(f"Hey Bolt {text}.", speaker, speed)             # truly one breath
    else:
        pitch = x.get("pitch", 1.0)
        speech = np.concatenate([voices.say(wake, speaker, speed, pitch), np.zeros(int(g.uniform(0.15, 0.6) * SR)), voices.say(text + ".", speaker, speed, pitch)])
    a = np.concatenate([np.zeros(int(1.5 * SR)), speech, np.zeros(int(2.5 * SR))])
    if x.get("echo"):
        rt, t = g.uniform(0.3, 0.7), np.arange(int(0.7 * SR)) / SR
        tail = g.normal(0, 1, len(t)) * 10 ** (-3 * t / rt)
        tail[: int(0.003 * SR)] = 0
        tail *= math.sqrt(10 ** (-g.uniform(-3, 5) / 10) / np.sum(tail ** 2))   # echo a bit stronger or weaker than the voice itself
        tail[0] = 1.0
        a = fftconvolve(a, tail)[: len(a)]
    a = a / np.abs(a).max() * loud
    if "noise" in x:
        n = background(x["noise"], len(a), g, voices)
        n *= a[np.abs(a) > 0.05 * loud].std() / (n.std() + 1e-9) / 10 ** (x["snr"] / 20)
        a = a + n
    if x.get("badmic"):
        a = sosfilt(butter(4, [300, 3400], "band", fs=SR, output="sos"), a)
        a = np.clip(a / np.abs(a).max() * 0.9, -0.3, 0.3)
    a = a + g.normal(0, 0.0005, len(a))
    return (np.clip(a, -1, 1) * 32767).astype(np.int16)


def frames(a):
    return [a[i:i + FRAME] for i in range(0, len(a) - FRAME + 1, FRAME)]


def listener():
    """Bolt's own Agent, without its microphone, window or voice."""
    import bolt_agent as B
    from faster_whisper import WhisperModel
    from faster_whisper.vad import get_vad_model
    B.log, B.sd.play = lambda *a: None, lambda *a, **k: None
    got = {}
    B.send = lambda **m: got.update(m) if m.get("t") == "heard" else None
    ag = B.Agent.__new__(B.Agent)
    ag.whisper = WhisperModel(str(AGENT / "models" / "whisper-small.en"), device="cpu", compute_type="int8", cpu_threads=os.cpu_count() or 4)
    ag.vad, ag.lock, ag._rest = get_vad_model(), threading.Lock(), lambda: None

    def hear(fr, hit):
        """What Bolt writes down when the wake word fires at frame `hit`."""
        got.clear()
        ag.mode, ag.cancel, ag.heard_q = "listen", threading.Event(), queue.Queue()
        quiet = [np.random.default_rng(0).normal(0, 12, FRAME).astype(np.int16)] * 100
        for f in fr[hit + 1: hit + 200] + quiet:
            ag.heard_q.put(f)
        ag._listen(fr[max(0, hit + 1 - B.PRE_ROLL): hit + 1])
        return got.get("text", "")

    hear.whisper = ag.whisper
    return hear


def test_wake(cond, out, count=150):
    from run_voice_tests import heard_score
    import soundfile
    out.mkdir(parents=True, exist_ok=True)
    voices, ms, hear, rows = Voices(), models(), listener(), []
    from wake_check import PASS, WakeCheck
    checker = WakeCheck(hear.whisper)
    oww = wake_model(ms)
    keys = [Path(p).stem for p in ms.values()]
    speakers = np.random.default_rng(5).permutation(voices.count)[:count]
    for i, sp in enumerate(speakers):
        text = SAY[i % len(SAY)]
        a = make(voices, cond, text, sp, 7000 + i)
        fr, peak, first, checks = frames(a), collections.defaultdict(float), None, {}
        fires = {}
        oww.reset()
        lis = Listener(checker)
        for k, f in enumerate(fr):
            s = oww.predict(f)
            now = {name: float(s[key]) for name, key in zip(ms, keys)}
            for name, v in now.items():
                peak[name] = max(peak[name], v)
            for name, at, kind, score, fast in lis.feed(k, now, lambda x, y: fr[x:y]):
                checks[name] = max(checks.get(name, -99), score)
                fires.setdefault(name, []).append((score, fast))
                if first is None and score >= PASS:
                    first = at
        hit = first
        # hearing is measured on every clip, from where the best model woke or, if none did, right after "Hey Bolt"
        heard = hear(fr, hit if hit is not None else int(2.3 * SR / FRAME))
        rows.append({"cond": cond, "speaker": int(sp), "say": text, "peak": dict(peak), "check": checks, "fires": fires, "woke": hit is not None, "heard": heard, "score": heard_score(text, heard) if heard else 0.0})
        if i < 12:
            soundfile.write(out / f"{cond}-{i:02d}.flac", a, SR)
        if i % 25 == 24:
            print(f"{i + 1}/{count}: woke {sum(r['woke'] for r in rows)}, heard right {sum(r['score'] >= 0.85 for r in rows)}", flush=True)
    (out / f"wake-{cond}.json").write_text(json.dumps(rows), encoding="utf-8")


def _talk(args):
    """One process: a list of real recordings, end to end. Returns every moment the first listener fired, with its strict check score."""
    import soundfile
    files, texts = args
    ms = models()
    oww, keys, names = wake_model(ms), [Path(p).stem for p in ms.values()], list(ms)
    from faster_whisper import WhisperModel
    from wake_check import WakeCheck
    checker = WakeCheck(WhisperModel(str(AGENT / "models" / "whisper-small.en"), device="cpu", compute_type="int8", cpu_threads=1))
    lis, events, k, ring = Listener(checker), [], -1, collections.deque(maxlen=60)
    for f in files:
        a, sr = soundfile.read(f, dtype="int16")
        assert sr == SR
        for fr in frames(np.concatenate([a, np.zeros(SR // 2, np.int16)])):
            ring.append(fr)
            k += 1
            s = oww.predict(fr)
            get = lambda x, y: [ring[len(ring) - 1 - (k - i)] for i in range(max(x, k - len(ring) + 1), y)]
            for n, at, kind, score, fast in lis.feed(k, {n: float(s[key]) for n, key in zip(names, keys)}, get):
                events.append({"setup": n, "t": round(at * FRAME / SR, 1), "kind": kind, "check": score, "fast": fast, "file": Path(f).stem, "text": texts.get(Path(f).stem, "")})
    return (k + 1) * FRAME / SR, events


def test_talk(archive, out):
    out.mkdir(parents=True, exist_ok=True)
    d = out.parent / "libri"
    with tarfile.open(archive) as t:
        t.extractall(d, filter="data")
    texts = {}
    for p in d.rglob("*.trans.txt"):
        for line in p.read_text(encoding="utf-8").splitlines():
            k, v = line.split(" ", 1)
            texts[k] = v.lower()
    files = sorted(map(str, d.rglob("*.flac")))
    n = os.cpu_count() or 4
    t0 = time.time()
    with ProcessPoolExecutor(n) as ex:
        res = list(ex.map(_talk, [(files[k::n], texts) for k in range(n)]))
    hours, events = sum(r[0] for r in res) / 3600, [e for r in res for e in r[1]]
    name = Path(archive).name.split(".")[0]
    (out / f"talk-{name}.json").write_text(json.dumps({"set": name, "hours": hours, "events": events}), encoding="utf-8")
    print(f"{hours:.2f} hours of talk in {time.time() - t0:.0f}s; " + ", ".join(f"{m}: {sum(e['setup'] == m for e in events)}" for m in setups()))


def interval(k, n):
    """95% range for k out of n (Wilson)."""
    if not n:
        return 0.0, 1.0
    p, z = k / n, 1.96
    c, w = (p + z * z / 2 / n) / (1 + z * z / n), z * math.sqrt(p * (1 - p) / n + z * z / 4 / n / n) / (1 + z * z / n)
    return max(0.0, c - w), min(1.0, c + w)


def report(root):
    from wake_check import PASS
    rows = [r for p in root.rglob("wake-*.json") for r in json.loads(p.read_text(encoding="utf-8"))]
    talk = [json.loads(p.read_text(encoding="utf-8")) for p in root.rglob("talk-*.json")]
    if not rows or not talk:
        sys.exit("results are missing")
    hours, events = sum(t["hours"] for t in talk), [e for t in talk for e in t["events"]]
    names = sorted({k for r in rows for k in r["check"]} | {e["setup"] for e in events}, key=lambda n: (n != "Bolt now", n))
    pct = lambda k, n: f"{k / n:.0%}" if n else "-"

    def wakes(some, n, limit=PASS):
        return sum(r["check"].get(n, -99) >= limit for r in some)

    def false_wakes(n, limit=PASS):
        return sum(e["setup"] == n and e["check"] >= limit for e in events)

    L = ["## Bolt hard voice test", "", f"{len(rows)} spoken requests from {len({r['speaker'] for r in rows})} voices, and {hours:.1f} hours of real people talking.",
         f"Every wake has passed the strict check (pass mark {PASS:g}), the way Bolt runs.", "",
         "### Against Siri's published numbers", "", "| | Siri | " + " | ".join(names) + " |", "|---|---|" + "---|" * len(names)]
    easy = [r for r in rows if r["cond"] == "normal"]
    for title, some in (("Wakes, normal voice in a quiet room", easy), ("Wakes, all hard conditions together", rows)):
        cells = []
        for n in names:
            k = wakes(some, n)
            lo, hi = interval(k, len(some))
            cells.append(f"{pct(k, len(some))} ({lo:.0%} to {hi:.0%})")
        L.append(f"| {title} | {1 - SIRI['missed']:.1%} | " + " | ".join(cells) + " |")
    L.append("| False wakes per hour of talk | 0.0014 (1 a month) | " + " | ".join(f"{false_wakes(n) / hours:.2f}" for n in names) + " |")
    L.append("| Quiet checks per hour of talk (nothing to see) | - | " + " | ".join(f"{sum(e['setup'] == n and e['kind'] == 'maybe' for e in events) / hours:.1f}" for n in names) + " |")
    L.append("| Island opens, then closes again, per hour | - | " + " | ".join(f"{sum(e['setup'] == n and e['kind'] == 'sure' and e['check'] < PASS for e in events) / hours:.2f}" for n in names) + " |")
    for title, some in (("Hears the request right, normal voice", easy), ("Hears the request right, all conditions", rows)):
        L.append(f"| {title} | {SIRI['understood']:.0%} | " + " | ".join([pct(sum(r["score"] >= 0.85 for r in some), len(some))] + ["same"] * (len(names) - 1)) + " |")
    L += ["", "Siri's figures come from other people, sounds and years, so they are a target and not a head-to-head result.", "",
          "### By condition", "", "| Condition | " + " | ".join(names) + " | Heard right |", "|---|" + "---|" * (len(names) + 1)]
    for c, (label, *_) in CONDITIONS.items():
        some = [r for r in rows if r["cond"] == c]
        if some:
            L.append(f"| {label} | " + " | ".join(pct(wakes(some, n), len(some)) for n in names) + f" | {pct(sum(r['score'] >= 0.85 for r in some), len(some))} |")
    L += ["", "### How strict should the check be?", "", "| Pass mark | " + " | ".join(f"{n}: woke / false wakes per hour" for n in names) + " |", "|---|" + "---|" * len(names)]
    for t in (-98, -16, -14, -13, -12, -11, -10, -9, -8, -7, -6, -5):
        L.append(f"| {t if t > -98 else 'no check'} | " + " | ".join(f"{pct(wakes(rows, n, t), len(rows))} / {false_wakes(n, t) / hours:.2f}" for n in names) + " |")
    L += ["", "### Could a smaller, faster check do it?", "", "The fast check (Whisper base) decides when it's clear; Bolt's own check only decides the middle.", "",
          "| Fast check: no below / yes from | Woke, all conditions | Woke, normal voice | False wakes | Own check still needed |", "|---|---|---|---|---|"]
    n = names[0]
    mine = [e for e in events if e["setup"] == n]
    for lo, hi in ((-99, 99), (-18, -4), (-16, -5), (-14, -6), (-12, -6), (-12, -8), (-10, -6), (-10, -10), (-9, -9), (-8, -8), (-7, -7), (-6, -6)):
        ok = lambda s, f: f >= hi or (f >= lo and s >= PASS)
        woke = lambda some: sum(any(ok(*x) for x in r["fires"].get(n, [])) for r in some)
        every = [x[1] for r in rows for x in r["fires"].get(n, [])] + [e["fast"] for e in mine]
        L.append(f"| {'own check only' if hi == 99 else f'{lo} / {hi}'} | {pct(woke(rows), len(rows))} | {pct(woke(easy), len(easy))} | {sum(ok(e['check'], e['fast']) for e in mine)} in {hours:.1f} h | {pct(sum(lo <= f < hi for f in every), len(every))} |")
    text = "\n".join(L) + "\n"
    (root / "hard-results.md").write_text(text, encoding="utf-8")
    print(text)
    if s := os.environ.get("GITHUB_STEP_SUMMARY"):
        Path(s).write_text(text, encoding="utf-8")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    what, args = sys.argv[1], sys.argv[2:]
    if what == "wake":
        test_wake(args[0], Path(args[1]).resolve(), *map(int, args[2:3]))
    elif what == "talk":
        test_talk(Path(args[0]).resolve(), Path(args[1]).resolve())
    else:
        report(Path(args[0]).resolve())
