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
    # With the judge (load_judge) every wake is decided on three scores added up: the ear, the judge, and how likely Bolt's own speech model
    # finds the words "Hey Bolt". The strict check is no longer asked. Numbers and where they come from: docs/DEVLOG.md, 2027-01-02
    JUDGED, PLAIN = (0.5, 1.9, 0.7), (0.7, 0.6)                            # ear, judge, words; then "Hey, Bolt." and the best other words (plain)
    LEAST, LEAST_CALM = -16.0, -14.0                                       # what they must add up to; below CALM_ROOM more: nobody minds a false wake more
    LOST, CLEAR = 2.0, 14.0                                                # the first three alone, so far from LEAST: "no" and "yes" without asking plain
    CERTAIN, ASK_JUDGED = 8.0, -1.5                                        # an ear sure enough alone; below this nobody is asked
    UNSURE = 2.0                                                           # so little above LEAST is a doubtful wake (bolt_agent.py, DOUBT)
    # A slow PC (an ARM laptop that has to translate Bolt's code: 2.9 s from "Hey Bolt" to waking): without the plain model, which would double the wait,
    # and the ear alone is enough sooner, which wakes half the calls at once. Hears 93.3 instead of 93.5% of 3,000 strangers' calls, with 17 instead of 8
    # false wakes in 285 h of talk (0.2.5: 92.1%, 34). 2027-01-02
    SLOW_MS, JUDGED_SLOW, LEAST_SLOW, CALM_SLOW, CERTAIN_SLOW = 450, (0.5, 2.0, 1.0), -8.2, -7.2, 4.0
    judged = False                                                         # there is a judge
    slow = 0                                                               # how often in a row the judge took long; 2 or more: a slow PC
    vad = None                                                             # the talk detector: with it, the ear only works while somebody talks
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

    def someone(self, sound) -> bool:
        """Is anybody talking? Asked before the ear is, as that costs 5 ms against 40 and more: fans, music and keys make the first listener
        jump too, and without a voice Bolt never wakes anyway. In the user's room 91% of the ear's alarms were of that kind (2027-01-02)."""
        return self.vad is None or person_heard(self.vad, sound()) >= self.PERSON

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
        s = self.look(sound) if self.near and self.someone(sound) else -99.0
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

    def passes(self, ear: float, check: float, room: float = 1.0) -> bool:
        return self.surely(ear, room) or check + self.SLOPE * ear >= (
            self.TOGETHER_STILL if room < self.STILL_ROOM else self.TOGETHER_CALM if room < self.CALM_ROOM else self.TOGETHER)

    def margin(self, ear: float, judge: float, words: float, room: float, plain=None) -> float:
        """With the judge: 0 or more is "Hey Bolt". plain(): what a speech model that never learned about Bolt thinks; it takes 130 ms and is
        only asked where it can still change the answer."""
        if self.slow >= 2:
            a, b, c = self.JUDGED_SLOW
            return a * ear + b * judge + c * words - (self.CALM_SLOW if room < self.CALM_ROOM else self.LEAST_SLOW)
        a, b, c = self.JUDGED
        m = a * ear + b * judge + c * words - (self.LEAST_CALM if room < self.CALM_ROOM else self.LEAST)
        if not plain or not self.PLAIN[0]:
            return m
        return m - self.LOST if m < self.LOST else m if m >= self.CLEAR else m + plain()

    def surely(self, ear: float, room: float) -> bool:
        """Sure enough to wake without the strict check."""
        if self.judged:
            return ear >= (self.CERTAIN_SLOW if self.slow >= 2 else self.CERTAIN)
        return ear >= (self.YES_STILL if room < self.STILL_ROOM else self.YES)

    def took(self, ms: float, times: int = 1):
        """How long the judge needed. Once may be a busy moment; a PC that is fast again is soon treated as one."""
        self.slow = min(3, self.slow + times) if ms >= self.SLOW_MS else max(0, self.slow - 1)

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
    """The judge, or None where its file isn't there, or where the speech model is a plain Whisper: that one can't listen to only 2 seconds."""
    f = models / "hey_bolt_judge.onnx"
    return Judge(whisper, f) if f.exists() and getattr(whisper, "short", False) else None


class Judge:
    """Bolt's own speech model (small.en, taught with real people in noisy rooms) listens once to the last 2 seconds, and answers twice:
    a small network on what it hears (the judge), and how well the words fit. Called fast, "Hey Bolt" sounds like "Hey board" or "Hey Burt" to
    it, and those tell calls from other talk better than the right spelling; how well a mere "the" fits says how much any word would.
    Together they are far better than the strict check by Whisper base. The model is in memory anyway."""
    SOUNDS, ANY = (" Hey board", " Hey Burt"), " the"

    def __init__(self, whisper, head):
        from ear import Ear
        self.ear, self.w = Ear(whisper, head), whisper
        self.start, self.words = spelled(whisper, [*self.SOUNDS, self.ANY])

    def scores(self, sounds) -> tuple[float, float]:
        """(judge, words), the best of the sounds: -10 (no) to 10 for the judge, about -25 to 5 for the words."""
        heard = self.ear.hear(sounds)
        judge = self.ear.head.run(None, {"heard": heard})[0].max()
        words = -99.0
        for x in heard:
            *ways, other = likely(self.w, x[None], self.start, self.words, heard.shape[1])
            words = max(words, max(ways) - 0.5 * other)
        return float(judge), words


def spelled(whisper, phrases=SOUNDS):
    """What the decoder starts with, and the phrases, as its numbers."""
    tk = whisper.hf_tokenizer
    start = [tk.token_to_id("<|startoftranscript|>"), tk.token_to_id("<|notimestamps|>")]
    if whisper.model.is_multilingual:
        start[1:1] = [tk.token_to_id("<|en|>"), tk.token_to_id("<|transcribe|>")]
    return start, [tk.encode(s, add_special_tokens=False).ids for s in phrases]


def likely(whisper, heard, start, words, steps: int) -> list[float]:
    """Log probability of each phrase: about -1 (certain) to -30 (nothing like it)."""
    import ctranslate2
    r = whisper.model.align(ctranslate2.StorageView.from_array(np.ascontiguousarray(np.repeat(heard, len(words), 0))), start, words, steps)
    return [max(-30.0, float(np.log(np.asarray(a.text_token_probs)[: len(w)] + 1e-9).sum())) for a, w in zip(r, words)]


class WakeCheck:
    @classmethod
    def load(cls, models, threads=0):
        """With Whisper base: about 146 MB, and 3 times faster than Bolt's own small.en."""
        from faster_whisper import WhisperModel
        return cls(WhisperModel(str(models / "whisper-base"), device="cpu", compute_type="int8", cpu_threads=threads))

    def __init__(self, whisper, frames=800):
        """frames: how much sound Whisper is given, in 10 ms; the rest is silence. It always got 30 s, for a phrase of one second. With 8 s
        it tells calls from other talk as well as before (192 sounds: 99.9% and 83.4% in a crowd, against 100% and 83.3%), 8 times faster."""
        self.w, self.frames = whisper, frames
        self.start, self.words = spelled(whisper)
        self.call = spelled(whisper, [" Hey, Bolt."])[1]

    def plain(self, pcm: np.ndarray) -> float:
        """How well "Hey, Bolt." fits, against whatever Whisper base would write down by itself. Bolt's own speech model learned so many "Hey
        Bolt" that it writes that for almost any short word; this one writes "okay, folks" or "is open to people", and so it says what the
        others can't: that something else was said (docs/DEVLOG.md, 2027-01-02)."""
        import ctranslate2
        x = np.asarray(pcm, np.float32)[-32000:]
        x = x / (np.abs(x).max() + 1e-6) * 0.5
        heard = np.asarray(self.w.encode(self.w.feature_extractor(np.pad(x, (0, 128000 - len(x))))[:, :800]))
        own = self.w.model.generate(ctranslate2.StorageView.from_array(np.ascontiguousarray(heard)), [self.start], beam_size=3, num_hypotheses=3,
                                    return_scores=True, max_length=14)[0]
        free = max(float(p) * (len(t) + 1) for p, t in zip(own.scores, own.sequences_ids))
        call, other = Waker.PLAIN
        return call * likely(self.w, heard, self.start, self.call, 200)[0] - other * free

    def score(self, pcm: np.ndarray) -> float:
        x = np.asarray(pcm, np.float32)
        x = x / (np.abs(x).max() + 1e-6) * 0.5
        n = min(len(x), self.frames * 160)
        f = self.w.feature_extractor(np.pad(x[:n], (0, self.frames * 160 - n)))[:, : self.frames]
        return max(likely(self.w, np.asarray(self.w.encode(f)), self.start, self.words, max(2, n // 160)))
