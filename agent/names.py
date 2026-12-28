"""Names the user has taught Bolt ("learn the name Sahaj"), put where they were said.

Speech to text writes the words it knows: "Who is Sahaj?" came out as "Who is Saj?" and "Who is Sanjay?" (2026-12-28). So where the text has
something that looks or sounds a little like a taught name, Whisper is asked how likely the sentence is with the name in it instead. Without
such a place nothing is asked and nothing is slower. All of it happens on this PC.
"""
import difflib, re

import numpy as np

from second_guess import USUAL, _letters, _sound, opinions

NEAR = 0.5                   # how alike what was written and the name must be, by letters or by sound, before it's worth asking
# How much less likely than what was written the name may be, for each of its letters. The more alike the two are, the more ("Saha" is nearly
# sure to be Sahaj). Chosen on tests/voice/names_test.py: 246 sentences by computer voices, 2026-12-28
ROOM = ((0.86, 1.6), (0.8, 1.0), (0.0, 0.7))
MOST = 3                     # sentences to ask about at most
COMMON = USUAL | set("""a an the and or but if so of in on at to for from by with about is are am was were be been do does did has have had i you he she it
we they me him her us them my your his its our their this that these those here there not no yes ok hey bolt when why today tomorrow tonight now then""".split())


def near(a: str, b: str) -> float:
    ratio = lambda x, y: difflib.SequenceMatcher(None, x, y, autojunk=False).ratio()
    return max(ratio(_letters(a), _letters(b)), ratio(_sound(a), _sound(b)))


def room(alike: float) -> float:
    return next(r for least, r in ROOM if alike >= least)


def with_names(text: str, names: list[str]) -> list[tuple[str, str, float]]:
    """The sentence with a taught name in each place that could be one: (sentence, name, how alike the two are), the likest first."""
    words, out = text.split(), {}
    known = {_letters(n) for n in names}
    for name in names:
        n = len(name.split())
        for size in range(n, n + 2):
            for i in range(len(words) - size + 1):
                part = words[i: i + size]
                bare = [re.sub(r"'s$|’s$", "", w.strip(".,?!")) for w in part]
                said = " ".join(bare)
                if not _letters(said) or _letters(said) in known or all(w.lower() in COMMON for w in bare) or size > n and any(_letters(w) in known for w in bare):
                    continue
                if (r := near(said, name)) < NEAR:
                    continue
                last = part[-1].strip(".,?!")
                tail = ("'s" if last.lower().endswith(("'s", "’s")) else "") + part[-1][len(part[-1].rstrip(".,?!")):]
                t = " ".join([*words[:i], name + tail, *words[i + size:]])
                if r > out.get(t, ("", 0))[1]:
                    out[t] = (name, r)
    return sorted(((t, n, r) for t, (n, r) in out.items()), key=lambda x: -x[2])[:MOST]


def chances(whisper, pcm: np.ndarray, texts: list[str], names: list[str]) -> list[float]:
    """Whisper's log chance for each text, when it has just read the taught names."""
    import hearing
    tk = whisper.hf_tokenizer
    ids = lambda t: tk.encode(" " + t, add_special_tokens=False).ids
    x = pcm[-30 * 16000:]
    start = [tk.token_to_id("<|startofprev|>"), *ids("My friends are " + ", ".join(names[:20]) + "."), tk.token_to_id("<|startoftranscript|>"), tk.token_to_id("<|notimestamps|>")]
    return opinions(whisper, hearing.encode(whisper, x), start, [ids(t) for t in texts], max(2, len(x) // 160))


def put_names(whisper, pcm: np.ndarray, text: str, names: list[str]) -> str:
    """The text with taught names where they were said."""
    for _ in range(2):                                           # "call Sahaj and Priya": one after the other
        if not names or not (options := with_names(text, names)):
            break
        mine, *others = chances(whisper, pcm, [text, *(t for t, _, _ in options)], names)
        score, (t, name, _) = max(((s + room(o[2]) * len(_letters(o[1])), o) for s, o in zip(others, options)), key=lambda x: x[0])
        if score < mine:
            break
        text = t
    return text
