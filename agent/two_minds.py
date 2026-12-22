"""Two speech models are better than one: Whisper small.en and Parakeet mishear different things.

Parakeet writes the request first, in about 0.2 s. If it is sure, that is the text. If not, Whisper writes it too, and each word they
disagree on is tried both ways ("office bills on the desk" + "office bill is on the desktop"). Both models then say how likely each
version is in the sound, and the version that suits both best wins. Only on PCs with enough memory (bolt_agent.py).
"""
import difflib, itertools, re

import numpy as np

SURE = -0.5        # Parakeet's log chance for its own text: above this, Whisper isn't asked
MOST = 5           # versions that Whisper is asked about (0.15 s each), none of them
WORSE = 8.0        # this much less likely than the best one for Parakeet


def key(word: str) -> str:
    return re.sub(r"[^a-z0-9%]", "", word.lower())


def same(text: str) -> str:
    return " ".join(filter(None, map(key, text.split())))


SMALL = "one two three four five six seven eight nine".split()
TEENS = "ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".split()
TENS = "twenty thirty forty fifty sixty seventy eighty ninety".split()
NUMBER = re.compile(rf"\b(?:({'|'.join(SMALL + TEENS[:3])}) )?(?:({'|'.join(TENS)})(?:[ -]({'|'.join(SMALL)}))?|({'|'.join(TEENS)}))\b(?!,? (?:hundred|thousand|million|{'|'.join(SMALL)}))", re.I)


def digits(text: str) -> str:
    """ "Set a timer for fifteen minutes" -> 15, "six forty five" -> 6:45: Parakeet likes words, Bolt's commands like digits."""
    def one(m):
        hour, tens, unit, teen = (x and x.lower() for x in m.groups())
        n = 10 + TEENS.index(teen) if teen else 20 + 10 * TENS.index(tens) + (SMALL.index(unit) + 1 if unit else 0)
        return str(n) if not hour else f"{(SMALL + TEENS).index(hour) + 1}:{n}" if n < 60 else m[0]
    return NUMBER.sub(one, text)


def mix(a: str, b: str) -> list[str]:
    """Every way to take the words of one text where the two differ. Nothing if they differ in more than 4 places."""
    a, b = a.split(), b.split()
    ops = difflib.SequenceMatcher(None, [key(x) for x in a], [key(x) for x in b], autojunk=False).get_opcodes()
    places = sum(o[0] != "equal" for o in ops)
    if not 0 < places <= 4:
        return []
    out = []
    for pick in itertools.product((False, True), repeat=places):
        p = iter(pick)
        out.append(" ".join(w for kind, i, j, m, n in ops for w in (a[i:j] if kind == "equal" or not next(p) else b[m:n])))
    return out


class Whisper:
    """The same steps as faster_whisper's transcribe, but it hears the sound only once, and gives several texts and opinions."""

    def __init__(self, whisper):
        self.w, self.tk = whisper, whisper.hf_tokenizer

    def ids(self, text):
        return self.tk.encode(" " + text.strip(), add_special_tokens=False).ids

    def listen(self, pcm, prompt):
        import ctranslate2
        t = self.tk.token_to_id
        x = pcm[-30 * 16000:]
        f = self.w.feature_extractor(np.pad(x, (0, 30 * 16000 - len(x))))[:, :3000]
        self.e = np.asarray(self.w.encode(f))
        self.view = ctranslate2.StorageView.from_array
        self.start = [t("<|startofprev|>"), *self.ids(prompt), t("<|startoftranscript|>"), t("<|notimestamps|>")]

    def write(self, texts=3):
        r = self.w.model.generate(self.view(self.e), [self.start], beam_size=max(3, texts), num_hypotheses=texts, max_length=len(self.start) + 48,
                                  return_scores=True, return_no_speech_prob=True)[0]
        if r.no_speech_prob >= 0.6 and r.scores[0] < -1.0:
            return []
        return [x for x in (self.tk.decode(s).strip() for s in r.sequences_ids) if x]

    def likely(self, texts):
        from second_guess import opinions
        return opinions(self.w, self.e, self.start, [self.ids(x) for x in texts], 60)


def speech_only(pcm):
    """Without long silences, and nothing at all if nobody spoke: Whisper makes up words for noise."""
    from faster_whisper.vad import VadOptions, collect_chunks, get_speech_timestamps
    parts = get_speech_timestamps(pcm, VadOptions(min_silence_duration_ms=300, speech_pad_ms=200))
    return np.concatenate(collect_chunks(pcm, parts)[0]) if parts else pcm[:0]


def understand(whisper, parakeet, pcm: np.ndarray, prompt: str) -> tuple[str, str]:
    """The request as text, and how it was decided (for the log)."""
    x = speech_only(pcm)
    if not len(x):
        return "", "no speech"
    e = parakeet.listen(pcm)
    fast = parakeet.write(e, 5)
    if fast and parakeet.likely(e, [fast[0][0]])[0] >= SURE:
        return digits(fast[0][0]), "Parakeet was sure"
    w = Whisper(whisper)
    w.listen(x, prompt)
    slow = w.write()
    if not slow:
        return "", "Whisper heard no words"
    if not fast:
        return slow[0], "only Whisper heard words"
    if same(digits(slow[0])) == same(digits(fast[0][0])):
        return slow[0], "both the same"
    texts = [t for t in dict.fromkeys([slow[0], fast[0][0], *slow, *(t for t, _ in fast), *mix(slow[0], fast[0][0])]) if t]
    unique = {}
    for p, t in sorted(zip(parakeet.likely(e, texts), texts), reverse=True):
        unique.setdefault(same(t), (p, t))
    first = [(p, t) for p, t in list(unique.values())[:MOST] if p >= next(iter(unique.values()))[0] - WORSE]
    if (mine := unique[same(slow[0])]) not in first:
        first.append(mine)
    both = [(p + q + 0.25 * len(t.split()), t) for (p, t), q in zip(first, w.likely([t for _, t in first]))]
    return digits(max(both)[1]), f"Whisper {slow[0]!r}, Parakeet {fast[0][0]!r}"
