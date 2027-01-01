"""How Bolt decides that someone said "Hey Bolt".

Three listeners, each stricter than the last: the first one (hey_bolt.onnx, tiny, always on, easily excited), the second ear (ear.py, 11 ms,
hears through noise), and for the doubtful ones a question to Whisper base about the same sound: how likely is it that someone said
"Hey Bolt"? (Whisper's own probability of those words, not what it would have written.) Nothing shows on screen until it's decided.
"""
import time

import numpy as np

SOUNDS = [" Hey Bolt", " Hey, Bolt", " Hey Bort", " Hey Burt", " Hey board", " A bolt"]     # ways Whisper writes a real one


class Waker:
    """Decides, 12.5 times a second, whether "Hey Bolt" was just said. The hard voice test runs this same code.

    1. The first listener, a tiny model, listens all the time. It is there to miss nothing, so it's often wrong (a tenth of
       ordinary talk, a quarter of a loud meeting); from NOTICE on the second ear has a look (22 ms; 11 more when it finds "Hey Bolt" possible).
    2. The second ear (ear.py) decides: at least YES = "sure"; between ASK and YES = "maybe"; less = nothing happens.
    3. A "maybe" goes to the strict check. The surer the ear, the less the check has to find (`passes`)."""

    NOTICE = 0.25
    # Chosen on 2026-12-27 for the two ears together: 0 false wakes in 9.7 h of meetings and 0 in 11.5 h of reading aloud. Of 2,000 calls of
    # real strangers 90% wake Bolt (the ear before, at 2.5, 0 and -13: 40%), of the 1,800 computer voices all, of the owner's 160 115 (95)
    YES, ASK, TOGETHER = 1.0, -1.0, -13.0
    # In a calm or quiet room with people talking to each other, -14 and -13 let four wakes through in 50 minutes on the owner's laptop
    # (2026-12-31: -11.6, -12.1, -12.8, -13.4; the owner's own calls that evening -7.4 and -9.6). -11 costs 4 of 100 strangers' calls
    TOGETHER_CALM, CALM_ROOM = -11.0, 0.012
    # In a room where nobody talks the ear is "sure" of nothing at all now and then: 14 wakes in 2.5 hours at 1.0 to 2.7 on the owner's laptop
    # (2026-12-28), where the microphone alone gives 0.002. Below STILL_ROOM only a much surer ear skips the strict check, and that finds more
    YES_STILL, TOGETHER_STILL, STILL_ROOM = 3.0, -11.0, 0.004
    # In every room the talk detector must hear somebody too. Until 2027-01-01 only in a still one: with the fan loud (room 0.0094) a noise
    # woke Bolt at ear 1.1, person 0.09. Costs none of 8,000 tries with strangers' calls: the lowest that woke it in a calm room had 0.68
    PERSON = 0.3
    SLOPE = 1.0                            # what the ear's word is worth next to the strict check's
    # With the judge (load_judge) every wake is decided on all three words together, also one the ear alone is sure of, up to CERTAIN: in 43.6 h
    # of television talk and debates (VoxConverse, 2027-01-01) the ear alone was "sure" 1.0 to 4.5 of nothing at all, mostly with music behind it
    # Most false wakes are in loud rooms, so those ask for more: `loudness` is 0 in a calm room (up to CALM_ROOM) and 1 from four times that on
    # Chosen on 2027-01-02 from the scores of 6,000 calls and 62 h of talk: 94.5% of the calls (89.4% without the judge) and 8 false wakes (20);
    # 1,000 calls that had no part in it: 94.7% (88.8%). The ear asks a little earlier then; at -3 it would ask four times as often for 0.1%
    JUDGED, CERTAIN, ASK_JUDGED = (1.5, 0.4, 2.0, 4.0, -6.7), 6.0, -1.5    # ear, strict check, judge, a loud room's price; what they must add up to
    NOTHING = -22.0                                                        # the strict check finds nothing like it; less counts as this
    judged = False                                                         # there is a judge
    LOOK, SETTLE = 9, 2                    # frames to keep looking after a reaction; frames without a better score before deciding

    def __init__(self, ear, every: int | None = None):
        """every: look at each frame (1), every second one (2)... None = as often as this PC can keep up with."""
        self.ear, self.fixed, self.every, self.ms, self.k = ear, every, every or 1, 0.0, 0
        self.reset()

    def look(self, sound) -> float:
        t = time.perf_counter()
        s = float(self.ear.scores([sound()])[0])
        if not self.fixed:                             # a frame lasts 80 ms; use at most about half of that
            took = (time.perf_counter() - t) * 1000
            self.ms = took if not self.ms else 0.9 * self.ms + 0.1 * took
            self.every = min(3, 1 + int(self.ms / 45))
        return s

    def reset(self):
        self.near, self.rest, self.best, self.since, self.behind, self.early = 0, 12, -99.0, 0, 0, 0

    def feed(self, top: float, sound) -> tuple[str, float]:
        """top: the wake word models' best score for this frame; sound(): the last 2 seconds. Returns ("sure" | "maybe" | "", ear score)."""
        self.behind += 1                                                        # frames since the ear was surest
        self.early += 1                                                         # frames since it first said "maybe"
        self.near = self.LOOK if top >= self.NOTICE else max(0, self.near - 1)
        if self.rest:
            self.rest -= 1
            return "", -99.0
        self.k += 1
        if self.near and self.k % self.every:
            return "", -99.0
        s = self.look(sound) if self.near else -99.0
        if s >= self.YES:
            self.rest, self.best, self.behind = 12, -99.0, 0
            return "sure", s
        if s > self.best and s >= (self.ASK_JUDGED if self.judged else self.ASK):
            if self.best == -99:
                self.early = 0
            self.best, self.since, self.behind = s, 0, 0
        elif self.best > -99:
            self.since += 1
            if self.since >= self.SETTLE:                                       # it was surest a moment ago: decide on that
                best, self.best, self.rest = self.best, -99.0, 3
                return "maybe", best
        return "", s

    def moments(self, x: np.ndarray) -> list[np.ndarray]:
        """The sounds the strict check should judge, x being the last 2 seconds: up to when the ear first said "maybe", and up to when it
        was surest. In "Hey Bolt how many days ..." it gets surer while the talk goes on, and a slow PC decides later still: "how many
        days" was judged then, not "Hey Bolt" (2026-12-23)."""
        return [just_the_phrase(y) for y in self.spans(x)]

    def spans(self, x: np.ndarray) -> list[np.ndarray]:
        """The same moments with everything around the words, for the judge."""
        late = [max(0, n) * 1280 for n in dict.fromkeys((self.early, self.behind))]
        return [x[: len(x) - n] for n in late if n < len(x) - 8000] or [x]

    def passes(self, ear: float, check: float, room: float = 1.0, judge: float | None = None) -> bool:
        if judge is not None:
            a, c, j, price, least = self.JUDGED
            return ear >= self.CERTAIN or a * ear + c * max(check, self.NOTHING) + j * judge - price * self.loudness(room) >= least
        return self.surely(ear, room) or check + self.SLOPE * ear >= (
            self.TOGETHER_STILL if room < self.STILL_ROOM else self.TOGETHER_CALM if room < self.CALM_ROOM else self.TOGETHER)

    def loudness(self, room: float) -> float:
        return float(np.clip(np.log(max(room, 1e-5) / self.CALM_ROOM) / np.log(4), 0, 1))

    def quick(self, ear: float, judge: float | None, room: float = 1.0) -> bool:
        """Ear and judge are so sure that the strict check, three times slower than the judge, couldn't change it any more."""
        return judge is not None and self.passes(ear, self.NOTHING, room, judge)

    def surely(self, ear: float, room: float) -> bool:
        """Sure enough to wake without the strict check."""
        if self.judged:
            return ear >= self.CERTAIN
        return ear >= (self.YES_STILL if room < self.STILL_ROOM else self.YES)

    def turned_down(self):
        """The strict check said no to a "sure": listen again soon, as after a "maybe"."""
        self.rest = min(self.rest, 3)


def room_level(x: np.ndarray) -> float:
    """How loud the room is between the words: the quieter moments of these 2 seconds (calm rooms about 0.0005, crowds 0.004 to 0.03)."""
    x = x[: len(x) // 1280 * 1280].reshape(-1, 1280)
    return float(np.quantile(np.sqrt((x ** 2).mean(1)), .15)) if len(x) else 1.0


def person_heard(vad, x: np.ndarray) -> float:
    """How sure the talk detector (Silero) is that somebody talks in this sound, 0 to 1."""
    return float(vad(np.pad(x, (0, -len(x) % 512))).max())


def just_the_phrase(x: np.ndarray) -> np.ndarray:
    """The last stretch of speech (0.35 to 1.2 s) in the sound around the wake, without what was said before it."""
    step = 320                                                            # 20 ms
    x = x[-int(1.7 * 16000):]
    e = np.sqrt((x[: len(x) // step * step].reshape(-1, step) ** 2).mean(1))
    loud = e > max(0.15 * e.max(), 1e-4)
    k = np.flatnonzero(loud)
    if not len(k):
        return x
    end = start = k[-1]
    for i in range(end, -1, -1):
        if loud[i]:
            start = i
        elif start - i >= 7 and end - start >= 17:                        # a 0.14 s gap, with enough speech after it
            break
        if end - i >= 60:
            break
    return x[max(0, start * step - 4800):]


def load_judge(whisper, models):
    """The judge, or None where its file isn't there: a small network on what Bolt's own speech model (small.en, taught with real people in
    noisy rooms) hears in the same 2 seconds. That model is in memory anyway, and two seconds take it 70 ms (i5-13450HX)."""
    from ear import Ear
    f = models / "hey_bolt_judge.onnx"
    return Ear(whisper, f) if f.exists() else None


class WakeCheck:
    @classmethod
    def load(cls, models, threads=0):
        """With Whisper base: about 146 MB, and 3 times faster than Bolt's own small.en."""
        from faster_whisper import WhisperModel
        return cls(WhisperModel(str(models / "whisper-base"), device="cpu", compute_type="int8", cpu_threads=threads))

    def __init__(self, whisper, frames=800):
        """frames: how much sound Whisper is given, in 10 ms; the rest is silence. It always got 30 s, for a phrase of one second. With 8 s
        it tells calls from other talk as well as before (192 sounds: 99.9% and 83.4% in a crowd, against 100% and 83.3%), 8 times faster."""
        self.w, tk, self.frames = whisper, whisper.hf_tokenizer, frames
        self.words = [tk.encode(s, add_special_tokens=False).ids for s in SOUNDS]
        self.start = [tk.token_to_id("<|startoftranscript|>"), tk.token_to_id("<|notimestamps|>")]
        if whisper.model.is_multilingual:
            self.start[1:1] = [tk.token_to_id("<|en|>"), tk.token_to_id("<|transcribe|>")]

    def score(self, pcm: np.ndarray) -> float:
        """Log probability of the best-fitting way of saying it: about -1 (certain) to -30 (nothing like it)."""
        import ctranslate2
        x = np.asarray(pcm, np.float32)
        x = x / (np.abs(x).max() + 1e-6) * 0.5
        n = min(len(x), self.frames * 160)
        f = self.w.feature_extractor(np.pad(x[:n], (0, self.frames * 160 - n)))[:, : self.frames]
        e = np.asarray(self.w.encode(f))
        r = self.w.model.align(ctranslate2.StorageView.from_array(np.ascontiguousarray(np.repeat(e, len(self.words), 0))),
                               self.start, self.words, max(2, n // 160))
        return max(float(np.log(np.asarray(a.text_token_probs)[: len(w)] + 1e-9).sum()) for a, w in zip(r, self.words))
