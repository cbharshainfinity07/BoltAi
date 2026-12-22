"""The strict second check on "Hey Bolt".

The wake word model is tiny and always on, so it has to be easily excited. When it fires, this asks Bolt's speech-to-text
model one question about the same sound: how likely is it that someone said "Hey Bolt"? (Whisper's own probability of
those words, not what it would have written.) Real "Hey Bolt"s score far above ordinary talk, even when a soft "l" makes
Whisper write "Hey Burt". It runs while the user is still talking.
"""
import numpy as np

SOUNDS = [" Hey Bolt", " Hey, Bolt", " Hey Bort", " Hey Burt", " Hey board", " A bolt"]     # ways Whisper writes a real one


PASS = -10.0       # chosen from the hard voice test; see docs/DEVLOG.md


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
    def __init__(self, whisper, frames=3000):
        self.w, tk, self.frames = whisper, whisper.hf_tokenizer, frames
        self.words = [tk.encode(s, add_special_tokens=False).ids for s in SOUNDS]
        self.start = [tk.token_to_id("<|startoftranscript|>"), tk.token_to_id("<|notimestamps|>")]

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
