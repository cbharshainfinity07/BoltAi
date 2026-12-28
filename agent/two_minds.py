"""Two speech models are better than one: Whisper small.en and Parakeet mishear different things.

Parakeet writes the request first, in about 0.2 s. If it is sure, that is the text. If not, Whisper writes it too, and each word they
disagree on is tried both ways ("office bills on the desk" + "office bill is on the desktop"). Both models then say how likely each
version is in the sound, and the version that suits both best wins. Only on PCs with enough memory (bolt_agent.py).
"""
import difflib, itertools, re

import numpy as np

import hearing

SURE = -0.5        # Parakeet's log chance for its own text: above this, Whisper isn't asked
SURE_ANSWER, APART = -2.0, 4.0   # the same for a short answer, and how much likelier than anything that means something else
MOST = 5           # versions that Whisper is asked about (0.15 s each), none of them
STARTS = 6.0       # added for a version that starts the way requests do
CITY, CLEAR = 20.0, 8.0   # added for a real city ("Koeya Mator" -> Coimbatore), if it beats every other city by the second number
WORSE = 8.0        # this much less likely than the best one for Parakeet
# How the two are weighed: Parakeet's word against Whisper's; per word, or short versions would win; Whisper's own first choice. Chosen on
# 2026-12-27 on 878 recordings of nine real people, each in three rooms, together with 1,600 requests in computer voices. Before that only
# computer voices were used (0.5, 1, 3), and real people had fewer words heard right with it than with 0.75, 0.5, 1 from the week before
FAST, WORD, OWN = 0.5, 1.5, 1.0
# In loud noise Whisper makes up a request it knows ("pause the video") and Parakeet heard nothing of the kind. If both doubt it (Parakeet
# below the first, Whisper below the second, per word), Bolt says that it didn't catch it. Counted for the whole sentence (-10, -3) a long
# request looked more doubtful than a short one: in 2,139 loud ones the models disagreed about it was 758 right and 620 wrong, per word 788 and 545 (2026-12-27; with an
# older speech model 649 and 678 against 656 and 589). Parakeet's doubt alone isn't enough: it loses a fast or quiet "close the calculator"
DOUBT = -1.5, -0.4
CALM_DOUBT = -20.0, -3.0      # in a calm room this much for the whole sentence will do as well: people there are nearly always understood
MADE_UP = -20.0, -3.0   # the same for a command Bolt knows, which is right far more often (not measured with -10)


# How Parakeet writes "Hey Bolt". In fast speech it takes it for a name and goes on with a story: "Habold paused the music". So the
# request itself is judged, with whichever of these fits the sound best in front of it.
CLOSE = 4.0         # when the two best versions are closer than this, the others go along, for the AI to choose by what makes sense
FAR = 12.0          # but none that is this much worse than the best
WAKE = ["Hey Bolt,", "Hey Bolt.", "Hey both,", "Habold", "Hable", "A bolt", "He bolts", "Hey bowl,"]
HEY = re.compile(r"hey,? bolt\W+(?=\w)", re.I)
JUST_WAKE = re.compile(r"\W*(?:hey|hi|he|a)?\W*bolt[sz]?\W*", re.I)


def key(word: str) -> str:
    return re.sub(r"[^a-z0-9%]", "", word.lower())


def same(text: str) -> str:
    return " ".join(filter(None, map(key, text.split())))


def alike(a: str, b: str) -> bool:
    """The same words; "6.30", "6:30" and "6 30" are one time (that alone cost two seconds of weighing up, 2026-12-26)."""
    return re.sub(r"(?<=\d) (?=\d)", "", same(digits(a))) == re.sub(r"(?<=\d) (?=\d)", "", same(digits(b)))


SMALL = "one two three four five six seven eight nine".split()
TEENS = "ten eleven twelve thirteen fourteen fifteen sixteen seventeen eighteen nineteen".split()
TENS = "twenty thirty forty fifty sixty seventy eighty ninety".split()
NUMBER = re.compile(rf"\b(?:({'|'.join(SMALL + TEENS[:3])}) )?(?:({'|'.join(TENS)})(?:[ -]({'|'.join(SMALL)}))?|({'|'.join(TEENS)}))\b(?!,? (?:hundred|thousand|million|{'|'.join(SMALL)}))", re.I)

NTH = "first second third fourth fifth sixth seventh eighth ninth".split()
DATE = re.compile(rf"\b({'|'.join(TENS)})[ -]({'|'.join(NTH)})\b", re.I)
MONTH = "(?:january|february|march|april|may|june|july|august|september|october|november|december)"


def _nth(m) -> str:
    """ "the twenty second of March" -> 22nd; "a twenty second timer" lasts 20 seconds."""
    tens, unit = 20 + 10 * TENS.index(m[1].lower()), NTH.index(m[2].lower()) + 1
    before, after = m.string[: m.start()], m.string[m.end():]
    if unit == 2 and (re.match(r"[ -](?:timer|alarm|countdown|break|delay|clip|video|pause|rest)", after, re.I) or not (
            re.match(rf"\W+(?:of|{MONTH})\b", after, re.I) or re.search(rf"\b(?:the|on|by|until|till|before|{MONTH})\W+$", before, re.I))):
        return m[0]
    return f"{tens + unit}{ {1: 'st', 2: 'nd', 3: 'rd'}.get(unit, 'th') }"


def digits(text: str) -> str:
    """ "Set a timer for fifteen minutes" -> 15, "six forty five" -> 6:45: Parakeet likes words, Bolt's commands like digits."""
    def one(m):
        hour, tens, unit, teen = (x and x.lower() for x in m.groups())
        n = 10 + TEENS.index(teen) if teen else 20 + 10 * TENS.index(tens) + (SMALL.index(unit) + 1 if unit else 0)
        return str(n) if not hour else f"{(SMALL + TEENS).index(hour) + 1}:{n}" if n < 60 else m[0]
    return re.sub(r"\bto morrow\b", "tomorrow", re.sub(r"\bper cent\b", "percent", NUMBER.sub(one, DATE.sub(_nth, text))))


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
        self.e = hearing.encode(self.w, pcm)
        self.view = ctranslate2.StorageView.from_array
        self.start = [t("<|startofprev|>"), *self.ids(prompt), t("<|startoftranscript|>"), t("<|notimestamps|>")]

    def write(self, texts=3):
        r = self.w.model.generate(self.view(self.e), [self.start], beam_size=max(3, texts), num_hypotheses=texts, max_length=len(self.start) + 48,
                                  return_scores=True, return_no_speech_prob=True)[0]
        self.scores = [round(float(x) * len(y), 2) for x, y in zip(r.scores, r.sequences_ids)]      # how likely each one is, for the exams
        self.sure = r.scores[0] * len(r.sequences_ids[0]) / (len(r.sequences_ids[0]) + 1)          # as faster_whisper counts it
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


def starts_well(text: str) -> bool:
    """The way requests start. "At a timer for 10 minutes" doesn't, however sure Parakeet is."""
    from bolt_agent import without_wake
    from second_guess import USUAL
    words = without_wake(text).lower().split()
    return bool(words) and words[0].strip(".,!?") in USUAL


CLOCK = r"(?:(?:half past|quarter past|quarter to) )?(?:\d{1,2}|one|two|three|four|five|six|seven|eight|nine)(?:[:. ][0-5]\d)?(?: ?[ap]\.?m\.?| o'?clock)?|noon|midnight"
PART = r"(?: (?:in the |at |this )?(?:morning|afternoon|evening|night|tonight|today|tomorrow))*"
ANSWER = re.compile(rf"""(?:no|nope|cancel|cancel it|never ?mind|not now)(?:,? (?:thanks|thank you|bolt|cancel|cancel it|don't))*
    |(?:(?:today|tomorrow|tonight){PART} )?(?:at |around |by )?(?:{CLOCK}){PART}
    |in (?:\d{{1,3}}|an?|half an|one|two|three|four|five|six|seven|eight|nine) (?:minutes?|hours?|days?|weeks?)
    |(?:on )?(?:tomorrow|tonight|(?:mon|tues|wednes|thurs|fri|satur|sun)day){PART}(?: at (?:{CLOCK}){PART})?""".replace("\n    ", ""), re.I)


def is_answer(text: str) -> bool:
    """ "No.", "At 6.30 in the evening.": what people say when Bolt asked something. The whole text, so "At a timer for 10 minutes" isn't
    one. Not "Yes": that can delete a file, so both models have to hear it."""
    return ANSWER.fullmatch(digits(text).strip(" .,!?")) is not None


def clear_answer(parakeet, e, fast) -> bool:
    """Parakeet only wavers between ways to write the same answer ("6:30", "6.30")."""
    best, p = fast[0]
    return is_answer(best) and parakeet.likely(e, [best])[0] >= SURE_ANSWER and all(p - q >= APART for t, q in fast[1:] if t and not alike(t, best))


def fair(parakeet, e, texts: list[str], most=14) -> list[tuple[float, str]]:
    """Parakeet's log chance for each text, the likeliest first, without minding how it spells "Hey Bolt"."""
    out = []
    for p, t in sorted(zip(parakeet.likely(e, texts), texts), reverse=True)[:most]:
        m = HEY.match(t)
        out.append((max(parakeet.likely(e, [f"{w} {t[m.end():]}" for w in WAKE])) if m else p, t))
    return sorted(out, reverse=True)


def is_command(text: str) -> bool:
    """Word for word one of the commands in command_match.py."""
    from bolt_agent import without_wake
    from second_guess import _letters, known
    return _letters(without_wake(digits(text))) in {_letters(p) for p in known()}


def where(text: str) -> str:
    """The end of the sentence after "in", letters only."""
    return same(digits(text)).rpartition(" in ")[2]


def other_cities(text: str) -> list[str]:
    """ "What's the weather in Hyder about?" with the real cities that look like it; nothing if it names one already."""
    from bolt_agent import without_wake
    from second_guess import with_places
    return ["Hey Bolt, " + t for t in with_places(without_wake(digits(text)).strip(" .?!,"))]


def sure_of(p: float, q: float, text: str, loud: bool = True, doubt=None) -> bool:
    """Is Parakeet (its log chance p) or Whisper (q) sure enough of this text?"""
    n, low = len(text.split()) + 1, doubt or DOUBT
    return p / n >= low[0] or q / n >= low[1] or not loud and (p >= CALM_DOUBT[0] or q >= CALM_DOUBT[1])


def points(p: float, q: float, text: str, wrote: str, weights=None) -> float:
    """How good a version is: Parakeet's log chance p, Whisper's q, and whether it starts like a request. wrote: Whisper's own first choice."""
    fast, word, own = weights or (FAST, WORD, OWN)
    return fast * p + q + word * len(text.split()) + STARTS * starts_well(text) + own * (text == wrote)


def others(asked: list, heard: list, wrote: str, text: str) -> list[str]:
    """Up to two other versions if the choice was close. By sound nothing tells them apart any more, but the AI can: "Tolerate at present" or
    "Dollar rate at present"? Of 321 such requests by real people in a calm room it got 197 right, the sound alone 183 (2026-12-28)."""
    from bolt_agent import without_wake
    ranked, seen = [], set()
    for score, t in sorted(((points(p, q, t, wrote), t) for (p, t), q in zip(asked, heard)), reverse=True):
        t = without_wake(digits(t)).strip()
        if same(t) and same(t) not in seen:
            seen.add(same(t))
            ranked.append((score, t))
    if len(ranked) < 2 or ranked[0][0] - ranked[1][0] >= CLOSE:
        return []
    mine = same(without_wake(text))
    return [t for score, t in ranked if ranked[0][0] - score < FAR and same(t) != mine][:2]


def choose(asked: list, heard: list, named: int, wrote: str, loud: bool = True, weights=None, doubt=None) -> str | None:
    """The best of the versions, or None if neither model is sure of it. asked: (Parakeet's log chance, text), heard: Whisper's; the last
    `named` of them name a real city; wrote: Whisper's own first choice; loud: the room."""
    both = [(points(p, q, t, wrote, weights), t) for (p, t), q in zip(asked, heard)]
    sure = {t: sure_of(p, q, t, loud, doubt) for (p, t), q in zip(asked, heard)}
    n = len(both) - named
    both, cities = both[:n], sorted(both[n:], reverse=True)
    if cities and (len(cities) == 1 or cities[0][0] - cities[1][0] >= CLEAR):
        both.append((cities[0][0] + CITY, cities[0][1]))
    best = max(both)[1]
    if not sure[best] and not loud:                              # nobody else is talking here: the best of those that one of them is sure of
        best = max((b for b in both if sure[b[1]]), default=(0, best))[1]
    return best if sure[best] else None


def understand(whisper, parakeet, pcm: np.ndarray, prompt: str, loud: bool = True, note: dict | None = None, maybe: list | None = None) -> tuple[str, str]:
    """The request as text, and how it was decided (for the log). loud: a room with noise or other voices (clean.py); note: gets what the
    choice was made from (tests/voice/pick_test.py); maybe: gets the other versions, if it was close (others)."""
    from second_guess import spelled_like
    x = speech_only(pcm)
    if not len(x):
        return "", "no speech"
    e = parakeet.listen(pcm)
    fast = parakeet.write(e, 5)
    cities = other_cities(fast[0][0]) if fast else []
    if fast and not cities and (starts_well(fast[0][0]) and parakeet.likely(e, [fast[0][0]])[0] >= SURE or clear_answer(parakeet, e, fast)):
        return digits(fast[0][0]), "Parakeet was sure"
    w = Whisper(whisper)
    w.listen(x, prompt)
    slow = w.write()
    if not slow:
        return "", "Whisper heard no words"
    if not fast:
        return slow[0], "only Whisper heard words"
    if JUST_WAKE.fullmatch(slow[0]):                              # it stopped after "Hey Bolt". Its second choice would be made up ("Hey Bolt, stop")
        if starts_well(fast[0][0]) and sure_of(parakeet.likely(e, [fast[0][0]])[0], -99, fast[0][0], doubt=(DOUBT[0], 0)):
            return digits(fast[0][0]), "only Parakeet heard a request"
        return slow[0], "only Hey Bolt"
    if is_command(slow[0]):
        if parakeet.likely(e, slow[:1])[0] < MADE_UP[0] and w.likely(slow[:1])[0] < MADE_UP[1]:
            return "", f"Whisper made up {slow[0]!r}, Parakeet heard {fast[0][0]!r}"
        return digits(slow[0]), "Whisper wrote a command Bolt knows"          # right 129 of 147 times, and Parakeet's "He bought up a main box" used to win against "Open my inbox"
    cities = list(dict.fromkeys(cities + other_cities(slow[0])))
    if not cities and alike(slow[0], fast[0][0]):
        return digits(slow[0]), "both the same"
    texts = [t for t in dict.fromkeys([slow[0], fast[0][0], *slow, *(t for t, _ in fast), *mix(slow[0], fast[0][0])]) if t and not JUST_WAKE.fullmatch(t)]      # so few words that it won 4 of 1,800 times
    unique = {}
    for p, t in fair(parakeet, e, texts):
        unique.setdefault(same(t), (p, t))
    if same(slow[0]) not in unique:
        unique[same(slow[0])] = fair(parakeet, e, slow[:1])[0]
    first = [(p, t) for p, t in list(unique.values())[:MOST] if p >= next(iter(unique.values()))[0] - WORSE]
    if (mine := unique[same(slow[0])]) not in first:
        first.append(mine)
    if cities:
        best, *others = fair(parakeet, e, cities)              # Bagalkot and Bagalkote are one place, not rivals
        cities = [best] + [c for c in others if difflib.SequenceMatcher(None, best[1].split(" in ")[-1], c[1].split(" in ")[-1]).ratio() < 0.85][:1]
    asked = first + cities
    heard = w.likely([t for _, t in asked])
    if note is not None:
        note.update(asked=[[round(float(p), 2), t] for p, t in asked], heard=[round(float(q), 2) for q in heard], named=len(cities), wrote=slow[0])
    best = choose(asked, heard, len(cities), slow[0], loud)
    if best is None:
        return "", f"neither is sure: Whisper {slow[0]!r}, Parakeet {fast[0][0]!r}"
    text = digits(best)
    if cities:                       # nearly a city's name: looser if the models disagree, or a real town that isn't on the list would be swapped
        text = spelled_like(text, 0.85 if where(slow[0]) == where(fast[0][0]) else 0.7)
    if maybe is not None:
        maybe += others(asked, heard, slow[0], text)
    return text, f"Whisper {slow[0]!r}, Parakeet {fast[0][0]!r}"
