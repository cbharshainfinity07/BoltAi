"""The strict second check on "Hey Bolt".

The wake word model is tiny and always on, so it has to be easily excited. When it fires, this asks a speech-to-text
model (Whisper base) one question about the same sound: how likely is it that someone said "Hey Bolt"? (Whisper's own probability of
those words, not what it would have written.) Real "Hey Bolt"s score far above ordinary talk, even when a soft "l" makes
Whisper write "Hey Burt". It runs while the user is still talking.
"""
import numpy as np

SOUNDS = [" Hey Bolt", " Hey, Bolt", " Hey Bort", " Hey Burt", " Hey board", " A bolt"]     # ways Whisper writes a real one


PASS, PASS_SMALL = -10.0, -12.0      # the check's pass mark with Whisper base, and with small.en; from the hard voice test, see docs/DEVLOG.md
SURE = 0.5         # the wake word model is sure: open the island at once, and check while the user talks
MAYBE = 0.02       # it noticed something: check quietly first, and only then open the island


class Trigger:
    """Turns the wake word models' scores, one frame (80 ms) at a time, into "sure", "maybe" or nothing."""

    def __init__(self, maybe=MAYBE):
        self.maybe, self.since, self.rest = maybe, None, 0

    def feed(self, top: float) -> str:
        if self.rest:
            self.rest -= 1
            return ""
        if top >= SURE:
            self.since, self.rest = None, 12
            return "sure"
        if self.since is None:
            self.since = 0 if top >= self.maybe else None
            return ""
        self.since += 1
        if self.since < 3:                     # 0.24 s more: the score often starts to rise before "Bolt" is finished
            return ""
        self.since, self.rest = None, 6
        return "maybe"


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


class WakeCheck:
    @classmethod
    def load(cls, models, whisper=None, threads=0):
        """With Whisper base (about 146 MB, 3 times faster), or with Bolt's own small.en if base isn't installed."""
        if (models / "whisper-base" / "model.bin").exists():
            from faster_whisper import WhisperModel
            return cls(WhisperModel(str(models / "whisper-base"), device="cpu", compute_type="int8", cpu_threads=threads))
        c = cls(whisper)
        c.needs = PASS_SMALL
        return c

    needs = PASS

    def __init__(self, whisper, frames=3000):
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
