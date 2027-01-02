r"""The hard voice test: hundreds of voices in bad conditions, and hours of real people talking, scored against Siri.

    python -I tests/voice/hard_test.py wake <condition> <out> [voices]      does it wake, and does it hear right?
    python -I tests/voice/hard_test.py talk <LibriSpeech .tar.gz> <out>     how often does ordinary talk wake it?
    python -I tests/voice/hard_test.py people <folder> <out> <part> <of>    does it wake for real people? (people-test.yml)
    python -I tests/voice/hard_test.py report <folder with every out>

.github/workflows/hard-tests.yml runs it on GitHub's free PCs. The sound goes through Bolt's own
listening code (Agent._listen and transcribe), only faster than real time.

Voices: Piper libritts_r, 904 speakers (CC BY 4.0). Talk: LibriSpeech dev and test sets (CC BY 4.0), real people reading
aloud, none of whom are in the voice model. Needs piper-tts and soundfile, and training/piper/ (see the workflow).
"""
import collections, functools, json, math, os, queue, sys, tarfile, threading, time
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
    "pause":   ("A moment between \"Hey Bolt\" and the request", 1.0, 0.25, {"wait": (0.8, 3.0)}),      # new on 2026-12-27, not among the 1,800
    "pausetalk": ("The same with other people talking (5 dB)", 1.0, 0.25, {"wait": (0.8, 3.0), "noise": "people", "snr": 5}),
}
SAY = ["what time is it", "open my downloads folder", "set the brightness to forty five percent", "close the calculator", "turn off bluetooth",
       "play some relaxing music on youtube", "make a folder called college notes in documents", "don't shut down the laptop yet",
       "tell me when my battery drops below fifteen percent", "what's the weather in hyderabad tomorrow", "put chrome on the left and notepad on the right",
       "set a timer for thirteen minutes", "set a timer for thirty minutes", "remind me to call priya when my download finishes",
       "take a screenshot and open it", "rename the report file to final report", "how much is eighteen percent of four thousand two hundred",
       "pause the music and turn the volume down", "find the photo I downloaded yesterday", "who won the cricket match last night",
       "switch to dark mode", "open youtube and search for guitar lessons", "move this window to the other side", "what did I copy earlier"]


def models() -> dict[str, str]:
    return {"hey_bolt": str(AGENT / "models/hey_bolt.onnx")}


class Listener:
    """Bolt's own way of deciding (Waker and WakeCheck), with every doubtful sound sent to the strict check and written down."""

    def __init__(self, threads):
        import ear
        from wake_check import WakeCheck, Waker
        self.checker = WakeCheck.load(AGENT / "models", threads)
        if m := os.environ.get("MARKS"):                                     # other limits, to choose them for a new ear: "YES ASK TOGETHER NOTICE [SLOPE]"
            Waker.YES, Waker.ASK, Waker.TOGETHER, Waker.NOTICE, Waker.SLOPE = [*map(float, m.split()), Waker.SLOPE][:5]
            Waker.TOGETHER_CALM, Waker.ASK_JUDGED = Waker.TOGETHER - 1, Waker.ASK
        self.waker = Waker(ear.load(self.checker.w, AGENT / "models"), every=int(os.environ.get("EVERY", "1")))
        from faster_whisper.vad import get_vad_model
        self.waker.vad = get_vad_model()
        self.judge = None
        if (AGENT / "models/hey_bolt_judge.onnx").exists():
            import hearing
            from wake_check import load_judge
            self.judge = load_judge(hearing.load(AGENT / "models/whisper-small.en", threads), AGENT / "models")
            self.waker.judged = self.judge is not None
            if j := os.environ.get("JUDGED"):                                # other limits with the judge: "EAR JUDGE WORDS LEAST CALM CERTAIN"
                *Waker.JUDGED, Waker.LEAST, Waker.LEAST_CALM, Waker.CERTAIN = map(float, j.split()[:6])
                Waker.PLAIN = tuple(map(float, j.split()[6:])) or (0, 0)     # "... PLAIN OTHER", or nothing: as it was before 2027-01-02

    def feed(self, top, get):
        """top: the wake word models' best score; get(n): the last n frames. Returns None or {kind, ear, check, ok}."""
        sound = lambda n: np.concatenate(get(n)).astype(np.float32) / 32768
        kind, ear = self.waker.feed(top, lambda: sound(25))
        if not kind:
            return None
        from faster_whisper.vad import get_vad_model
        from wake_check import person_heard, room_level
        check, room = max(map(self.checker.score, self.waker.moments(sound(25)))), room_level(sound(25))
        if kind == "sure" and not self.waker.surely(ear, room):
            kind = "maybe"
            self.waker.turned_down()
        person = person_heard(get_vad_model(), sound(25))
        nobody = person < self.waker.PERSON
        if self.judge:                                                       # Bolt itself no longer asks the strict check then; here it's kept to compare
            judge, words = self.judge.scores([sound(25)])
            plain = self.checker.plain(sound(25))                            # Bolt only asks where it matters; here it's always written down
            margin = self.waker.margin(ear, judge, words, room, lambda: plain)
            ok, more = self.waker.surely(ear, room) or margin >= 0, {"judge": round(judge, 2), "words": round(words, 2), "plain": round(plain, 2), "margin": round(margin, 2)}
            more["unsure"] = ok and not self.waker.surely(ear, room) and margin < self.waker.UNSURE
        else:
            ok, more = self.waker.passes(ear, check, room), {"unsure": kind == "maybe" and ear + check < -4.0}
        return more | {"person": round(person, 3), "kind": kind, "ear": round(ear, 2), "check": round(check, 2), "room": round(room, 4), "ok": ok and not nobody}


def wake_model(m: dict):
    from openwakeword.model import Model
    return Model(wakeword_models=list(m.values()), inference_framework="onnx", melspec_model_path=str(AGENT / "models/oww/melspectrogram.onnx"),
                 embedding_model_path=str(AGENT / "models/oww/embedding_model.onnx"))


SPEAKERS = 904                         # in the LibriTTS voice


class Voices:
    def __init__(self):
        from piper import PiperVoice
        self.v = PiperVoice.load(str(PIPER))
        self.count = self.v.config.num_speakers
        assert self.count == SPEAKERS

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
    _, speed, _, x = CONDITIONS[cond]
    g = np.random.default_rng(seed)
    speed *= g.uniform(0.9, 1.1)
    wake = "[[ h\u02c8e\u026a b\u02c8\u0254\u02d0t ]]" if x.get("soft") else "Hey Bolt!"
    if "gap" in x:
        speech = voices.say(f"Hey Bolt {text}.", speaker, speed)             # truly one breath
    else:
        pitch = x.get("pitch", 1.0)
        speech = np.concatenate([voices.say(wake, speaker, speed, pitch), np.zeros(int(g.uniform(*x.get("wait", (0.15, 0.6))) * SR)), voices.say(text + ".", speaker, speed, pitch)])
    return place(np.concatenate([np.zeros(int(1.5 * SR)), speech, np.zeros(int(2.5 * SR))]), cond, g, voices)


def place(a, cond, g, voices):
    """The sound a as it is heard in that room."""
    _, _, loud, x = CONDITIONS[cond]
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


def clip(voices, cond, i, speaker, text):
    """Test sound i of this condition: made once, then the same in every exam (GitHub keeps the folder "clips"). The voices come out a
    little different each time they speak: only 29 of 150 sounds were written down the same twice, and that hid small steps (2026-12-23)."""
    import soundfile
    f = Path("clips") / f"{cond}-{i:03d}-{speaker}.flac"
    if f.exists():
        return soundfile.read(f, dtype="int16")[0]
    a = make(voices(), cond, text, speaker, 7000 + i)
    f.parent.mkdir(exist_ok=True)
    soundfile.write(f, a, SR)
    return a


def frames(a):
    return [a[i:i + FRAME] for i in range(0, len(a) - FRAME + 1, FRAME)]


def listener():
    """Bolt's own Agent, without its microphone, window or voice."""
    import bolt_agent as B, hearing
    from faster_whisper.vad import get_vad_model
    B.log, B.sd.play = lambda *a: None, lambda *a, **k: None
    got = {}
    B.send = lambda **m: got.update(m) if m.get("t") == "heard" else None
    ag = B.Agent.__new__(B.Agent)
    ag.whisper = hearing.load(AGENT / "models" / "whisper-small.en", os.cpu_count() or 4)
    ag.vad, ag.lock, ag.words, ag._rest = get_vad_model(), threading.Lock(), threading.Lock(), lambda: None
    if os.environ.get("PARAKEET", "1") == "1" and (AGENT / "models" / "parakeet").exists():          # as on a PC with 12 GB or more
        ag.load_parakeet()
        import platform
        from parakeet import Parakeet
        raw = Parakeet(AGENT / "models" / "parakeet", 2, exact=False)
        print(platform.processor(), "| without the exact switch:", raw.works(), repr(raw.said), "| with it:", bool(ag.parakeet), flush=True)
        assert ag.parakeet, "Parakeet doesn't work on this PC"

    ag.load_cleaner()
    print("cleaner:", bool(ag.cleaner), flush=True)

    def hear(fr, hit, doubt=False):
        """What Bolt writes down when the wake word fires at frame `hit`; doubt: the wake was a doubtful one."""
        got.clear()
        ag.doubt = doubt
        ag.mode, ag.cancel, ag.heard_q = "listen", threading.Event(), queue.Queue()
        quiet = [np.random.default_rng(0).normal(0, 12, FRAME).astype(np.int16)] * 100
        for f in fr[hit + 1: hit + 200] + quiet:
            ag.heard_q.put(f)
        ag._listen(fr[max(0, hit + 1 - B.PRE_ROLL): hit + 1])
        return got.get("text", "")

    def follow(ear):
        from follow import Follower
        ag.follower = Follower(ear, AGENT / "models" / "hey_bolt_follow.onnx")

    hear.follow, hear.agent = follow, ag
    return hear


def test_wake(cond, out, count=150):
    from run_voice_tests import heard_score
    import bolt_agent as B, hearing
    import soundfile
    out.mkdir(parents=True, exist_ok=True)
    ms, hear, rows = models(), listener(), []
    voices = functools.cache(Voices)
    lis = Listener(os.cpu_count() or 4)
    hear.follow(lis.waker.ear)
    oww = wake_model(ms)
    speakers = np.random.default_rng(5).permutation(SPEAKERS)[:count]
    for i, sp in enumerate(speakers):
        text = SAY[i % len(SAY)]
        a = clip(voices, cond, i, int(sp), text)
        fr, peak, hit, events = frames(a), 0.0, None, []
        oww.reset()
        lis.waker.reset()
        for k, f in enumerate(fr):
            top = float(max(oww.predict(f).values()))
            peak = max(peak, top)
            if e := lis.feed(top, lambda n: fr[max(0, k + 1 - n): k + 1]):
                events.append(e | {"at": k})
                if hit is None and e["ok"]:
                    hit = k
        # hearing is measured on every clip, from where Bolt woke or, if none did, right after "Hey Bolt"
        won = next((e for e in events if e["ok"]), None)
        heard = hear(fr, hit if hit is not None else int(2.3 * SR / FRAME), bool(won) and won["unsure"])
        rows.append({"cond": cond, "speaker": int(sp), "say": text, "peak": round(peak, 4), "events": events, "woke": hit is not None, "heard": heard, "score": heard_score(text, heard) if heard else 0.0})
        if i < 12 or (cond == "normal" and rows[-1]["score"] < 0.85):      # some to listen to, and what was misheard
            soundfile.write(out / f"{cond}-{i:02d}.flac", a, SR)
        if i % 25 == 24:
            print(f"{i + 1}/{count}: woke {sum(r['woke'] for r in rows)}, heard right {sum(r['score'] >= 0.85 for r in rows)}", flush=True)
    (out / f"wake-{cond}.json").write_text(json.dumps(rows), encoding="utf-8")


PEOPLE_ROOMS = ["normal", "quiet", "far", "music", "noise", "people", "badmic", "worst"]


def _people(args):
    """One process: some of the calls of real people, in every room. Only waking is measured."""
    import soundfile
    calls, todo = args
    oww, lis, rows, doubtful = wake_model(models()), Listener(1), [], []
    voices = functools.cache(Voices)
    for i, cond in todo:
        f = Path("clips") / f"real-{cond}-{i:03d}.flac"
        if f.exists():
            a = soundfile.read(f, dtype="int16")[0]
        else:
            g = np.random.default_rng(50000 + i)
            parts = [np.zeros(int(1.5 * SR)), calls[i][1] / 32768]
            if i % 2:                                                         # half of them go on talking, the others wait for the island
                parts += [np.zeros(int(g.uniform(0.15, 0.6) * SR)), 0.3 * voices().say(SAY[i % len(SAY)] + ".", g.integers(SPEAKERS))]
            a = place(np.concatenate([*parts, np.zeros(SR)]), cond, g, voices())
            f.parent.mkdir(exist_ok=True)
            soundfile.write(f, a, SR)
        fr, tops, events = frames(a), [], []
        oww.reset()
        lis.waker.reset()
        for k, x in enumerate(fr):
            tops.append(float(max(oww.predict(x).values())))
            if e := lis.feed(tops[-1], lambda n: fr[max(0, k + 1 - n): k + 1]):
                events.append(e | {"at": k})
                if e["ear"] < 2 and k >= 24:                                  # kept, to try another judge on them without a new exam
                    events[-1]["behind"] = [lis.waker.early, lis.waker.behind]
                    doubtful.append((i, cond, k, np.concatenate(fr[k - 24: k + 1])))
        rows.append({"i": i, "who": calls[i][0], "cond": cond, "top": round(max(tops), 4), "events": events, "woke": any(e["ok"] for e in events)})
    return rows, doubtful


def test_people(folder, out, part=0, of=1):
    """people.flac: real people saying "Hey Bolt", one after the other; people.json: [whose voice, length] of each. Nobody in it was ever used
    for teaching. "reader": put together from their own "hey" and "bolt" (Common Voice, LibriSpeech); "borrowed": a computer's "Hey Bolt" in a
    LibriSpeech reader's voice. Computer voices alone made Bolt's waking look better than it was (docs/DEVLOG.md, 2026-12-26)."""
    import soundfile
    out.mkdir(parents=True, exist_ok=True)
    a, sr = soundfile.read(folder / "people.flac", dtype="int16")
    assert sr == SR
    calls, at = [], 0
    for who, n in json.loads((folder / "people.json").read_text(encoding="utf-8")):
        calls.append((who, a[at:at + n]))
        at += n
    todo, n, t0 = [(i, c) for i in range(part, len(calls), of) for c in PEOPLE_ROOMS], os.cpu_count() or 4, time.time()
    with ProcessPoolExecutor(n) as ex:
        done = list(ex.map(_people, [(calls, todo[k::n]) for k in range(n)]))
    rows, doubtful = [r for d in done for r in d[0]], [s for d in done for s in d[1]]
    if doubtful:
        soundfile.write(out / f"doubtful-{part}.flac", np.concatenate([s[3] for s in doubtful]), SR)
        (out / f"doubtful-{part}.json").write_text(json.dumps([s[:3] for s in doubtful]), encoding="utf-8")
    (out / f"people-{part}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(f"{len(rows)} calls in {time.time() - t0:.0f}s")
    for who in dict.fromkeys(r["who"] for r in rows):
        print(who, "|", " | ".join(f"{c} {np.mean([r['woke'] for r in rows if (r['who'], r['cond']) == (who, c)]):.0%}" for c in PEOPLE_ROOMS))


def _talk(args):
    """One process: a list of real recordings, end to end. Returns every moment the first listener fired, with its strict check score."""
    import soundfile
    files, texts = args
    oww, lis, events, k, looks = wake_model(models()), Listener(1), [], -1, 0
    ring = collections.deque(maxlen=25)
    for f in files:
        a, sr = soundfile.read(f, dtype="int16")
        assert sr == SR
        for fr in frames(np.concatenate([a, np.zeros(SR // 2, np.int16)])):
            ring.append(fr)
            k += 1
            top = float(max(oww.predict(fr).values()))
            looks += top >= lis.waker.NOTICE
            if e := lis.feed(top, lambda n: list(ring)[-n:]):
                events.append(e | {"t": round(k * FRAME / SR, 1), "file": Path(f).stem, "text": texts.get(Path(f).stem, "")})
    print(f"the first listener noticed something in {looks / (k + 1):.1%} of the sound")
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
    print(f"{hours:.2f} hours of talk in {time.time() - t0:.0f}s; " + f"{len(events)} doubtful sounds, {sum(e['ok'] for e in events)} false wakes")


def interval(k, n):
    """95% range for k out of n (Wilson)."""
    if not n:
        return 0.0, 1.0
    p, z = k / n, 1.96
    c, w = (p + z * z / 2 / n) / (1 + z * z / n), z * math.sqrt(p * (1 - p) / n + z * z / 4 / n / n) / (1 + z * z / n)
    return max(0.0, c - w), min(1.0, c + w)


def report(root):
    from wake_check import Waker
    rows = [r for p in root.rglob("wake-*.json") for r in json.loads(p.read_text(encoding="utf-8"))]
    talk = [json.loads(p.read_text(encoding="utf-8")) for p in root.rglob("talk-*.json")]
    if not rows:
        sys.exit("results are missing")
    talk = talk or [{"hours": 1e-9, "events": []}]                             # a taught speech model: waking is the same, so no ordinary talk
    hours, events = sum(t["hours"] for t in talk), [e for t in talk for e in t["events"]]
    pct = lambda k, n: f"{k / n:.0%}" if n else "-"
    false = [e for e in events if e["ok"]]

    def share(some):
        k = sum(r["woke"] for r in some)
        lo, hi = interval(k, len(some))
        return f"{pct(k, len(some))} ({lo:.0%} to {hi:.0%})"

    right = lambda some: pct(sum(r["score"] >= 0.85 for r in some), len(some))
    easy = [r for r in rows if r["cond"] == "normal"]
    L = ["## Bolt hard voice test", "", f"{len(rows)} spoken requests from {len({r['speaker'] for r in rows})} voices, and {hours:.1f} hours of real people talking.", "",
         "### Against Siri's published numbers", "", "| | Siri | Bolt |", "|---|---|---|",
         f"| Wakes, normal voice in a quiet room | {1 - SIRI['missed']:.1%} | {share(easy)} |",
         f"| Wakes, all hard conditions together | {1 - SIRI['missed']:.1%} | {share(rows)} |",
         f"| False wakes per hour of talk | 0.0014 (1 a month) | {len(false) / hours:.2f} ({len(false)} in all) |",
         f"| Quiet checks per hour of talk (nothing to see) | - | {sum(e['kind'] == 'maybe' for e in events) / hours:.1f} |",
         f"| Hears the request right, normal voice | {SIRI['understood']:.0%} | {right(easy)} |",
         f"| Hears the request right, all conditions | {SIRI['understood']:.0%} | {right(rows)} |",
         "", "Siri's figures come from other people, sounds and years, so they are a target and not a head-to-head result.", "",
         "### By condition", "", "| Condition | Wakes | Heard right |", "|---|---|---|"]
    for c, (label, *_) in CONDITIONS.items():
        if some := [r for r in rows if r["cond"] == c]:
            L.append(f"| {label} | {pct(sum(r['woke'] for r in some), len(some))} | {right(some)} |")
    L += ["", "### How strict should it be?", "", "Ear alone from (YES), and ear plus check together from (TOGETHER): woke / false wakes in all.", "",
          "| | " + " | ".join(f"YES {y:g}" for y in (2, 3, 4, 5, 99)) + " |", "|---|" + "---|" * 5]
    for t in (-8, -10, -12, -14, -16, -18):
        ok = lambda e, y: e["ear"] >= y or e["ear"] + e["check"] >= t
        L.append(f"| TOGETHER {t} | " + " | ".join(f"{pct(sum(any(ok(e, y) for e in r['events']) for r in rows), len(rows))} / {sum(ok(e, y) for e in events)}" for y in (2, 3, 4, 5, 99)) + " |")
    L += ["", f"In use: YES {Waker.YES:g}, TOGETHER {Waker.TOGETHER:g}, ASK {Waker.ASK:g}.", ""]
    L += ["False wakes: " + "; ".join(f"ear {e['ear']}, check {e['check']}, \"{e['text'][:90]}\"" for e in false[:12])] if false else []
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
    elif what == "people":
        test_people(Path(args[0]).resolve(), Path(args[1]).resolve(), *map(int, args[2:4]))
    elif what == "talk":
        test_talk(Path(args[0]).resolve(), Path(args[1]).resolve())
    else:
        report(Path(args[0]).resolve())
