r"""More speech to teach Bolt with, on GitHub's free PCs (.github/workflows/teach-more.yml). Second round, 2026-12-26.

    python -I tests/voice/teach_more.py say <voice> <part> <out> <how many>     computer voices: libritts, vctk or kokoro
    python -I tests/voice/teach_more.py slurp <part> <of> <out> [skip most]                 real people giving commands near and far from a microphone
    python -I tests/voice/teach_more.py timers <out>                            real people: timers, alarms, sums, units
    python -I tests/voice/teach_more.py read <LibriSpeech .parquet> <out> <name>

Sources: Piper libritts_r and vctk, LibriSpeech (CC BY 4.0), Kokoro (Apache-2.0), Timers and Such (CC0), SLURP (words CC BY 4.0, sound
CC BY-NC 4.0). The hard voice test's 150 voices, its sentences and its background talk are not in here.

How it is written: real recordings are written down by the ordinary Whisper small.en. Where that agrees with what was said, its way of
writing is taken (capitals, "7:30", "%"), so that the taught model keeps writing the way Bolt expects; otherwise the words are used as given.
"""
import http.client, io, json, random, re, sys, tarfile, time, urllib.request, zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "agent"), str(ROOT / "tests/voice")]
import numpy as np
import soundfile

SR = 16000
clean = lambda t: re.sub(r"[^a-z0-9]", "", t.lower())
ASK = re.compile(r"(what|who|how|is|are|am|will|when|why|where|which|can|could|do|does|did|should|has|have)\b", re.I)


def written(words: str) -> str:
    """ "wake me up at five am" -> "Wake me up at 5 AM." """
    from two_minds import digits
    t = re.sub(r"\s+", " ", words.strip().strip(".?!")).strip()
    t = digits(t)
    t = re.sub(r"\bolly\b", "Bolt", t, flags=re.I)
    t = re.sub(r"\b(\d{1,2}(?::\d\d)?|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve) ?([ap]) ?\.?m\b\.?", lambda m: f"{m[1]} {m[2].upper()}M", t, flags=re.I)
    t = re.sub(r"\bi\b", "I", re.sub(r"\bi'", "I'", t))
    t = re.sub(r"\b(monday|tuesday|wednesday|thursday|friday|saturday|sunday|january|february|april|june|july|august|september|october|november|december|google|spotify|youtube|facebook|twitter|alexa)\b", lambda m: m[0].capitalize(), t)
    return t[:1].upper() + t[1:] + ("?" if ASK.match(t) else ".")


def slurp_file(name):
    """From SLURP's word lists. GitHub's server says "too many" now and then, with twenty of these at once."""
    import time
    if (here := Path("slurp-words/dataset/slurp") / name).exists():              # the workflow took the whole word list along (git clone)
        return here.read_text(encoding="utf-8")
    for go in range(8):
        try:
            with urllib.request.urlopen(f"https://raw.githubusercontent.com/pswietojanski/slurp/master/dataset/slurp/{name}", timeout=120) as f:
                return f.read().decode("utf-8")
        except OSError as e:
            print("again:", e, flush=True)
            time.sleep(5 + 10 * go)
    sys.exit(f"{name} couldn't be read")


def slurp_lines(which="train"):
    return [json.loads(x) for x in slurp_file(f"{which}.jsonl").splitlines() if x.strip()]


class Writer:
    """What ordinary Whisper small.en writes for a clean recording, if it agrees with the words."""
    def __init__(self):
        from faster_whisper import WhisperModel
        self.w = WhisperModel("small.en", device="cpu", compute_type="int8", cpu_threads=4)

    def __call__(self, a, words):
        from difflib import SequenceMatcher
        from two_minds import same
        s, _ = self.w.transcribe(a.astype(np.float32), beam_size=2, language="en", condition_on_previous_text=False, without_timestamps=True)
        got = " ".join(x.text.strip() for x in s).strip()
        mine = written(words)
        return (got, 1) if got and SequenceMatcher(None, same(got).split(), same(mine).split()).ratio() > .9 else (mine, 0)


def keep(out, name, rows):
    (out / f"{name}.json").write_text(json.dumps(rows), encoding="utf-8")
    print(len(rows), "clips,", len({r["who"] for r in rows}), "voices,", round(sum(r["s"] for r in rows) / 3600, 2), "hours; for example", [r["text"] for r in random.Random(1).sample(rows, min(14, len(rows)))], flush=True)


# ---------------------------------------------------------------- computer voices
def requests(r):
    """Half Bolt's own requests (teach_speech.py), a third what people asked a home assistant (SLURP's words), some new ones."""
    from teach_speech import CITIES, PEOPLE, TASKS, MUSIC, APPS, FILES, FACTS, number, request
    asked = sorted({x["sentence"] for x in slurp_lines() if 2 <= len(x["sentence"].split()) <= 16 and not re.search(r"\bolly\b", x["sentence"])})
    print(len(asked), "different sentences from SLURP", flush=True)
    c = r.choice
    THINGS = "milk;eggs;bread;rice;onions;tomatoes;curd;sugar;tea;coffee;soap;batteries;a charger;notebooks;fruit;oil;chicken;paneer;biscuits;shampoo".split(";")
    PLACE = "petrol pump;hospital;ATM;coffee shop;pharmacy;restaurant;hotel;bus stop;railway station;supermarket;gym;park;police station;bank;metro station".split(";")
    def n(lo, hi): k = r.randint(lo, hi); return number(k), str(k)
    def one():
        k, two = r.random(), lambda a: (a, a)
        a, b = n(2, 90), n(2, 60)
        fill = lambda line, **s: tuple(re.sub(r"\{(\w+)\}", lambda m: s[m[1]][i], line) for i in (0, 1))
        if k < .5: return request(r)
        if k < .82: s = c(asked); return s, written(s).rstrip(".?")
        return fill(c(["add {x} to my shopping list", "add {x} and {y} to the shopping list", "remove {x} from my shopping list", "what's on my shopping list", "text {w} I'll be there in {b} minutes", "send a message to {w} saying I'm on the way",
                       "email {w} about the {f}", "tell {w} I'll call later", "find a {p} near me", "directions to {c}", "how long does it take to drive to {c}", "how do I get to {c} from {d}", "remind me to {t} every hour",
                       "remind me to {t} every {b} minutes", "remind me every Monday to {t}", "shut down in {b} minutes", "pause the music in {b} minutes", "lock the PC in {b} minutes", "how do you say thank you in {l}", "translate good night to {l}",
                       "what's {a} percent off {b}", "split {a} hundred between {b} people", "convert {a} kilometres to miles", "how many days until {h}", "what's the date next {g}", "snooze for {b} minutes", "what time is sunset in {c}",
                       "do I need an umbrella in {c}", "what's the humidity in {c}", "is it windy in {c} today", "play some {m}", "play {m} by {w}", "read my last message", "who is {w} calling", "start a note about {f}", "what's on my calendar {g}",
                       "add a meeting with {w} on {g} at {b}", "put {s} on the left and {q} on the right", "close {s} and open {q}", "zoom in", "read this page to me", "what does {f} mean", "stop the alarm", "stop reminding me to {t}"]),
                    x=two(c(THINGS)), y=two(c(THINGS)), w=two(c(PEOPLE)), f=two(c(FILES)), p=two(c(PLACE)), c=two(c(CITIES)), d=two(c(CITIES)), t=two(c(TASKS)), a=a, b=b, l=two(c("Hindi Kannada Tamil Telugu French Spanish German Japanese Marathi Bengali".split())),
                    h=two(c(["Christmas", "New Year", "Diwali", "my birthday", "Holi"])), g=two(c("Monday Tuesday Wednesday Thursday Friday Saturday Sunday".split())), m=two(c(MUSIC)), s=two(c(APPS)), q=two(c(APPS)))
    return one


class Piper:
    def __init__(self, which):
        from piper import PiperVoice
        self.v = PiperVoice.load(str(ROOT / f"training/piper/{which}.onnx"))
        some = self.v.config.num_speakers
        # LibriTTS: the first 150 of this order are the hard test's, the next 100 for checks (teach_speech.py)
        self.who = [int(s) for s in np.random.default_rng(5).permutation(some)[250:]] if "libritts" in which else list(range(some))
        self.name = "piper" if "libritts" in which else "vctk"

    def say(self, text, who, speed, pitch):
        from piper import SynthesisConfig
        from scipy.signal import resample_poly
        parts = list(self.v.synthesize(text, syn_config=SynthesisConfig(speaker_id=who, length_scale=speed * pitch)))
        a = np.concatenate([p.audio_int16_array for p in parts]).astype(np.float64)
        return resample_poly(a, int(round(SR / pitch / 10)), int(round(parts[0].sample_rate / 10)))


class Kokoro:
    """54 voices in 9 accents; the Indian ones four times as often."""
    name = "kokoro"

    def __init__(self):
        import onnxruntime as ort
        k = ROOT / "agent/models/kokoro"
        o = ort.SessionOptions(); o.log_severity_level = 3
        self.s = ort.InferenceSession(str(k / "model_quantized.onnx"), o, providers=["CPUExecutionProvider"])
        self.names = [i.name for i in self.s.get_inputs()]
        self.vocab = json.loads((k / "tokenizer.json").read_text(encoding="utf-8"))["model"]["vocab"]
        from misaki import en
        from natural_voice import _Guess
        guess = _Guess(k / "g2p_en.npz")
        self.g2p = en.G2P(trf=False, british=False, fallback=lambda tk: ((guess.misaki(tk.text) or None), 1))
        from make_wake_clips import TEST_VOICES
        v = sorted(p.stem for p in (ROOT / "training/kokoro").glob("*.bin") if p.stem not in TEST_VOICES)
        self.who = v + 3 * [x for x in v if x[:2] in ("hf", "hm")]
        self.style = {x: np.fromfile(ROOT / f"training/kokoro/{x}.bin", dtype=np.float32).reshape(-1, 1, 256) for x in v}

    def say(self, text, who, speed, pitch):
        from scipy.signal import resample_poly
        ps = self.g2p(text.replace("Hey Bolt", "Hey Boult"))[0].replace("bˈWlt", "bˈOlt")
        if who[0] == "h":                                            # Indian English: pure e and o, hard t and d
            for a, b in (("A", "eː"), ("O", "oː"), ("t", "ʈ"), ("d", "ɖ"), ("θ", "t"), ("ð", "d"), ("w", "ʋ")):
                ps = ps.replace(a, b)
        ids = [self.vocab[c] for c in ps if c in self.vocab][:500]
        a = self.s.run(None, dict(zip(self.names, [np.array([[0, *ids, 0]], np.int64), self.style[who][min(len(ids), 509)], np.array([1 / (speed * pitch)], np.float32)])))[0].reshape(-1)
        return resample_poly(a.astype(np.float64), int(round(SR / pitch / 10)), 2400)


def trim(a):
    k = np.flatnonzero(np.abs(a) > .02 * np.abs(a).max())
    return a[max(0, k[0] - 320): k[-1] + 800] / np.abs(a).max()


def say(which, part, out, count):
    from teach_speech import used
    v = Kokoro() if which == "kokoro" else Piper({"libritts": "en_US-libritts_r-medium", "vctk": "en_GB-vctk-medium"}[which])
    r = random.Random({"libritts": 21000, "vctk": 22000, "kokoro": 23000}[which] + part)
    one, taken, rows = requests(r), used(), []
    while len(rows) < count:
        spoken, text = one()
        if clean(spoken) in taken or clean(text) in taken:
            continue
        p = r.random()
        for before, after, lo, hi in (("please ", "", 0, .03), ("", " please", .03, .06), ("can you ", "", .06, .09), ("could you please ", "", .09, .1), ("um ", "", .1, .11), ("", " thanks", .11, .12)):
            if lo <= p < hi:
                spoken, text = before + spoken, ("" if before == "um " else before) + text
                spoken, text = spoken + after, text + after
        who, speed, pitch = r.choice(v.who), r.uniform(.68, 1.3), r.choice([1, 1, 1, r.uniform(.88, 1.3)])
        end = "?" if ASK.match(spoken) and "please" not in spoken else "."
        text = text[:1].upper() + text[1:] if (bare := r.random() < .15) else text
        ends = 0                                                      # where "Hey Bolt" ends, in seconds, when it was said on its own: teaches the wake word
        try:
            if bare:                                                 # an answer to Bolt, or a request after it is already listening
                a = trim(v.say(spoken + end, who, speed, pitch))
            elif r.random() < .45:
                a = trim(v.say(f"Hey Bolt{r.choice(['', ','])} {spoken}{end}", who, speed, pitch))
            else:
                hey = trim(v.say(r.choice(["Hey Bolt!", "Hey Bolt.", "Hey Bolt?"]), who, speed, pitch))
                a, ends = np.concatenate([hey, np.zeros(int(r.uniform(.05, .6) * SR)), trim(v.say(spoken + end, who, speed, pitch))]), len(hey) / SR
        except (IndexError, ValueError) as e:
            print("skipped", spoken, e); continue
        if len(a) > 14 * SR:
            continue
        f = f"{which}-{part}-{len(rows):05d}.flac"
        soundfile.write(out / f, np.clip(a / np.abs(a).max() * .7, -1, 1), SR)
        rows.append({"f": f, "text": ("" if bare else "Hey Bolt, ") + text + end, "who": f"{v.name}{who}", "s": len(a) / SR, "wake": round(ends, 3)})
    keep(out, f"{which}-{part}", rows)


# ---------------------------------------------------------------- real people
def at_16k(a, sr):
    from scipy.signal import resample_poly
    a = a if a.ndim == 1 else a.mean(1)
    return a if sr == SR else resample_poly(a, SR, sr)


class Web:
    """A big file from the web, read from start to end. When the connection breaks, it goes on from where it was."""
    def __init__(self, url, tries=40):
        self.url, self.at, self.tries, self.web = url, 0, tries, None

    def read(self, n=-1):
        out = b""
        while n < 0 or len(out) < n:
            try:
                if self.web is None:
                    self.web = urllib.request.urlopen(urllib.request.Request(self.url, headers={"Range": f"bytes={self.at}-"}), timeout=120)
                    at, self.end = map(int, re.match(r"bytes (\d+)-\d+/(\d+)", self.web.headers["Content-Range"] or "").groups())
                    if at != self.at:
                        raise ValueError(f"the site starts at {at}")
                b = self.web.read(1 << 20 if n < 0 else n - len(out))
                if not b and self.at < self.end:
                    raise ConnectionError(f"it stopped at {self.at} of {self.end}")
            except (OSError, ValueError, AttributeError, http.client.HTTPException) as e:
                self.web, self.tries = None, self.tries - 1
                if self.tries < 0 or getattr(e, "code", 0) == 416:
                    raise
                print("again from", self.at, "after:", e, flush=True)
                time.sleep(20)
                continue
            if not b:
                break
            out, self.at = out + b, self.at + len(b)
        return out


def slurp(part, of, out, skip=0, most=3600):
    """Recordings that SLURP's own checks call correct. The near and the far microphone of one sentence go to the same part. skip: that many
    were taken by a run before this one."""
    who = {f: m.get("usrid", "?") for x in json.loads(slurp_file("metadata.json")).values() for f, m in x["recordings"].items()}
    want = {}
    for x in slurp_lines():
        for m in x["recordings"]:
            f = m["file"]
            if m.get("status") == "correct" and hash_(f.replace("-headset", "")) % of == part:
                want[f] = (x["sentence"], who.get(f, "?"))
    print(len(want), "recordings wanted, of", len({w for _, w in want.values()}), "people", flush=True)
    write, rows, sure, seen = Writer(), [], 0, 0
    with tarfile.open(fileobj=Web("https://zenodo.org/records/4274930/files/slurp_real.tar.gz?download=1"), mode="r|gz") as t:
        for m in t:
            f = m.name.rsplit("/", 1)[-1]
            if f not in want:
                continue
            a, sr = soundfile.read(io.BytesIO(t.extractfile(m).read()), dtype="float32")
            a = at_16k(a, sr)
            if not .5 < len(a) / SR < 14 or np.abs(a).max() < .003:
                continue
            seen += 1
            if seen <= skip:
                continue
            text, ok = write(a, want[f][0])
            sure += ok
            name = f"slurp-{part}-{seen - 1:05d}.flac"
            soundfile.write(out / name, np.clip(a / np.abs(a).max() * .7, -1, 1), SR)
            rows.append({"f": name, "text": text, "said": want[f][0], "who": f"slurp{want[f][1]}", "s": len(a) / SR, "near": "headset" in f, "sure": ok})
            if len(rows) >= most:
                break
    print("Whisper agreed with", sure, "of", len(rows))
    keep(out, f"slurp-{part}-{skip}" if skip else f"slurp-{part}", rows)


def hash_(s):
    import zlib
    return zlib.crc32(s.encode())


class Far(io.RawIOBase):
    """A file on the web, read in pieces: the zip has 13 GB and only the real recordings are wanted."""
    def __init__(self, url):
        q = urllib.request.Request(url, headers={"Range": "bytes=0-0"})
        with urllib.request.urlopen(q, timeout=120) as f:
            self.url, self.size = f.geturl(), int(f.headers["Content-Range"].split("/")[1])
        self.at = 0
    def seekable(self): return True
    def readable(self): return True
    def tell(self): return self.at
    def seek(self, n, how=0): self.at = n + (0, self.at, self.size)[how]; return self.at
    def readinto(self, b):
        n = min(len(b), self.size - self.at)
        if n <= 0: return 0
        for go in range(5):
            try:
                with urllib.request.urlopen(urllib.request.Request(self.url, headers={"Range": f"bytes={self.at}-{self.at + n - 1}"}), timeout=120) as f: d = f.read()
                break
            except OSError as e:
                print("again:", e, flush=True)
                if go == 4: raise
        b[: len(d)] = d; self.at += len(d); return len(d)


def timers(out):
    import csv
    z = zipfile.ZipFile(io.BufferedReader(Far("https://zenodo.org/records/4623772/files/timers-and-such-v1.0.zip?download=1"), 4 << 20))
    names = z.namelist()
    print(len(names), "files;", [n for n in names if n.endswith(".csv")], flush=True)
    said, write, rows = {}, Writer(), []
    for n in names:
        if n.endswith(".csv") and "real" in n and "synth" not in n and "MACOSX" not in n:
            for x in csv.DictReader(io.StringIO(z.read(n).decode("utf-8"))):
                said[x["path"].rsplit("/", 1)[-1]] = (x["transcription"], x.get("speakerId", "?"), "test" in n)
    wavs = [n for n in names if n.endswith(".wav") and n.rsplit("/", 1)[-1] in said and "synth" not in n and "MACOSX" not in n]
    print(len(said), "sentences,", len(wavs), "recordings", flush=True)
    for n in wavs:
        words, who, test = said[n.rsplit("/", 1)[-1]]
        a, sr = soundfile.read(io.BytesIO(z.read(n)), dtype="float32")
        a = at_16k(a, sr)
        if not .5 < len(a) / SR < 14 or np.abs(a).max() < .003:
            continue
        text, ok = write(a, words)
        name = f"timers-{len(rows):05d}.flac"
        soundfile.write(out / name, np.clip(a / np.abs(a).max() * .7, -1, 1), SR)
        rows.append({"f": name, "text": text, "said": words, "who": f"timers{who}", "s": len(a) / SR, "sure": ok, "test": test})
    keep(out, "timers", rows)


def read(parquet, out, name, short=1500, long=700):
    import pyarrow.parquet as pq
    write, rows, n = Writer(), [], [0, 0]
    for b in pq.ParquetFile(parquet).iter_batches(batch_size=64):
        for x in b.to_pylist():
            a, sr = soundfile.read(io.BytesIO(x["audio"]["bytes"]), dtype="float32")
            kind = 0 if 1.5 < len(a) / sr < 9 else 1
            if n[kind] >= (short, long)[kind]:
                continue
            a = a[: 10 * sr]
            text, ok = write(a, x["text"].lower()) if kind == 0 else ("", 1)
            if not ok:
                continue
            f = f"read-{name}-{'sl'[kind]}{n[kind]:04d}.flac"
            soundfile.write(out / f, a, sr)
            rows.append({"f": f, "text": text, "who": f"libri{x['speaker_id']}", "s": len(a) / sr})
            n[kind] += 1
    keep(out, f"read-{name}", rows)


if __name__ == "__main__":
    kind, a = sys.argv[1], sys.argv[2:]
    out = Path(a[{"say": 2, "slurp": 2, "timers": 0, "read": 1}[kind]])
    out.mkdir(parents=True, exist_ok=True)
    if kind == "say": say(a[0], int(a[1]), out, int(a[3]))
    elif kind == "slurp": slurp(int(a[0]), int(a[1]), out, *map(int, a[3:]))
    elif kind == "timers": timers(out)
    else: read(a[0], out, a[2])
