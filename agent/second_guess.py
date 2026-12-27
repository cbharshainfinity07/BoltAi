"""A second look at a short request that speech to text wrote as something odd.

"What time is it" came back as "But I miss it" or "Then I miss it" for about a third of the voices in the hard voice test. This
takes the commands Bolt knows (command_match.py) that look a little like what was written, and asks the same speech model how
likely each of them is in that sound. A real one scores about -3 to -7 (log probability), a wrong one -12 or worse; what was
written has to be nearly beaten too. It takes about as long as writing the text, so it runs only when the text doesn't start the
way requests do ("open", "what", "set"...) and a known command looks similar.
"""
import difflib, re
from pathlib import Path

import numpy as np

import hearing

LIKELY = -9.0        # a known command must be at least this likely in the sound
LIKELY_CITY = -12.0  # a city's sentence is longer
CLOSE = 8.0          # and at most this much less likely than what was written: Bolt hears commands far more often than odd remarks
ONE_WORD, SPLIT = 0.45, 1.05   # the same for a city, for each letter of its name. "Hyder about" is no place, so a name in pieces gets
                               # more room than a single word, which may be a small town: Athani sounds a lot like Athens
PIECES = 0.78        # how alike a name in pieces and a city must be; 0.7 if one piece is a small word, which real names don't have
SMALL = re.compile(r"\b(about|a|an|or|by|my|her|his|and|to|at|i|you|we|it|is|what|bad|bud|but|are|our)\b", re.I)
USUAL = set("""open close play pause stop start set turn make create put move rename copy delete remove send search find show tell remind
take lock mute unmute skip next previous go switch translate call add cancel what what's whats who who's how how's where which is are
can could will would please don't do does write read type press click scroll undo save download convert calculate volume brightness
restart shut sleep connect disconnect minimize maximize hide resume give check run launch quit exit increase decrease raise lower wake warn watch list pin unpin empty record""".split())


def _letters(s: str) -> str:
    return re.sub(r"[^a-z0-9]", "", s.lower())


BY_SOUND = True


def _sound(s: str) -> str:
    """Roughly as it sounds: "Heider" and "Hyder" are the same, and so are "Coie Batur" and "Koimbatur" but for an m."""
    s = _letters(s)
    for a, b in (("ph", "f"), ("ck", "k"), ("sh", "s"), ("ch", "c"), ("gh", "g"), ("th", "t"), ("dh", "d"), ("bh", "b"), ("kh", "k"), ("jh", "j"),
                 ("ee", "i"), ("ea", "i"), ("ei", "i"), ("ie", "i"), ("ai", "i"), ("ay", "i"), ("ey", "i"), ("oo", "u"), ("ou", "u"), ("ow", "u"), ("au", "o"), ("aw", "o"),
                 ("c", "k"), ("q", "k"), ("w", "v"), ("y", "i"), ("z", "s")):
        s = s.replace(a, b)
    return re.sub(r"(.)\1+", r"\1", s)


def known() -> list[str]:
    from command_match import CATALOG
    return sorted({p for main, others in CATALOG.items() for p in (main, *others)})


def similar(text: str, phrases, most=8, least=0.45, strict=True) -> list[str]:
    """Known commands whose letters look a bit like the text; none if it is a known command, or long."""
    t = _letters(text)
    if not t or len(text.split()) > 7 or strict and text.lower().split()[0].strip(".,!?") in USUAL or any(_letters(p) == t for p in phrases):
        return []
    near = sorted(((difflib.SequenceMatcher(None, t, _letters(p)).ratio(), p) for p in phrases), reverse=True)
    return [p for r, p in near[:most] if r >= least]


def opinions(whisper, e: np.ndarray, start: list[int], ids: list[list[int]], frames: int) -> list[float]:
    """Whisper's log chance for each text. Two at a time: with 12 texts and 8 threads, ctranslate2 ends the whole program with a
    stack overflow (2026-12-22), and more at once isn't faster."""
    import ctranslate2
    out = []
    for i in range(0, len(ids), 2):
        some = ids[i:i + 2]
        r = whisper.model.align(ctranslate2.StorageView.from_array(np.ascontiguousarray(np.repeat(e, len(some), 0))), start, some, frames)
        out += [float(np.log(np.asarray(a.text_token_probs)[: len(t)] + 1e-9).sum()) for a, t in zip(r, some)]
    return out


def likelihoods(whisper, pcm: np.ndarray, texts: list[str]) -> list[float]:
    tk = whisper.hf_tokenizer
    start = [tk.token_to_id("<|startoftranscript|>"), tk.token_to_id("<|notimestamps|>")]      # the English-only model
    x = pcm[-30 * 16000:]
    e = hearing.encode(whisper, x)
    ids = [tk.encode(" " + t[:1].upper() + t[1:], add_special_tokens=False).ids for t in texts]
    return opinions(whisper, e, start, ids, max(2, len(x) // 160))


ABOUT = re.compile(r"(.*\b(?:weather|temperature|forecast|rain|raining|time|hot|cold)\b.{0,20}?)\b(in|and|of|at|for|with)\s+(.+)", re.I)
# The time at the end isn't part of the place: "in Mysore this evening" lost its evening, and "in Puna on Sunday" was taken for Nalgonda
_TIME = (r"(?:right now|now|today|tonight|tomorrow|outside|later|at the moment|(?:(?:on|this|next|by|until) )?(?:mon|tues|wednes|thurs|fri|satur|sun)day"
         r"|(?:(?:this|next|in the|late|early|at|by|over the) )?(?:weekend|morning|afternoon|evening|night|noon|midnight)|(?:this|next) (?:week|month)"
         r"|(?:at|by|around|after|before) (?:\d{1,2}|one|two|three|four|five|six|seven|eight|nine|ten|eleven|twelve)(?:[:. ][0-5]\d)?(?: ?[ap]\.?m\b\.?| o'?clock)?"
         r"|in (?:the next )?(?:\d{1,2}|an?|one|two|three|four|five|six|seven) (?:hours?|days?|weeks?))")
WHEN = re.compile(rf"[\s,.]*\b({_TIME}(?:[\s,]+{_TIME})*)\W*$", re.I)


def places() -> list[str]:
    lines = Path(__file__).with_name("places.txt").read_text(encoding="utf-8").splitlines()
    return [p.strip() for line in lines if not line.startswith("#") for p in line.split(",") if p.strip()]


def with_places(text: str, most=6, least=0.45) -> dict[str, float]:
    """ "What's the weather in Hyder about tomorrow?" -> the same with Hyderabad, and any other city that looks similar, each with
    how much less likely than the text it may be."""
    m = ABOUT.fullmatch(text.strip())
    if not m or len(m[3].split()) > 6:
        return {}
    when = WHEN.search(m[3])
    place, rest = m[3][: when.start()] if when else m[3], f" {when[1]}" if when else ""
    said, cities = _letters(place), places()
    if len(said) < 3 or re.match(r"(my|the|a|an|this|here)\b", m[3], re.I):
        return {}
    if exact := [c for c in cities if _letters(c) == said]:                      # "man galore" is Mangalore, no need to look further
        return {} if any(c.lower() in text.lower() for c in exact) else {f"{m[1]}in {exact[0]}{rest}": 99.0}
    near = sorted(((difflib.SequenceMatcher(None, said, _letters(c)).ratio(), c) for c in cities), reverse=True)
    room = SPLIT if len(place.split()) > 1 else ONE_WORD
    return {f"{m[1]}in {c}{rest}": room * len(_letters(c)) for r, c in near[:most] if r >= least}


# "What time is it", said fast, is nearly the same sound as these, and nobody tells a PC them as a whole request. "Did I miss it?" stays.
SLIP = re.compile(r"(but|would|will|then|what'?d|don't|what|when|did|if|can|could|that|with|they) (i )?(miss|dismiss) it|(but |what )?the (name|blame|time) is it|what( a)? miss it"
                  r"|(when|where|should|that|watch|was) (time is it|i miss(ed)? it|i missed)", re.I)


# Names of things on a PC, written as words that make no sense there. Each was heard in the hard test.
SMALL_SLIPS = [(re.compile(a, re.I), b) for a, b in (
    (r" (?:and|in|an|the|to) (?:the )?occ?uments\b", " in documents"),
    (r"(\bfolder\b.*) (?:and|in|an|&|int)[ -]occupants\b", r"\1 in documents"),   # "College Notes and Occupants"
    (r"\b(make|create) a full(?:er)? (?:recall|call|cold|cord)(?: of)?\b", r"\1 a folder called"),
    (r"\b(?:no|note|not) pad\b", "Notepad"),
    (r"\b(?:wifey|wi-?fey|wife eye|why[ -]fi)\b", "wifi"),        # "Is my wifey on?" with music playing (2026-12-24)
    (r"\b(?:twitch|stitch|pitch|which) to (dark|light) mode\b", r"switch to \1 mode"),
    (r"\bopen (?:i|i |eye |the i )downloads\b", "open my downloads"),
    (r"\bscreen shot(s?)\b", r"screenshot\1"), (r"\bshutdown (the|my|this)\b", r"shut down \1"),
    (r"^\W*((?:shut down|restart|close|lock|turn off|delete) .*\byet)\b(?=\W*$)", r"don't \1"),   # nobody says "shut down the laptop yet": the "don't" got lost
    (r"^\W*(?:we|re|he|she) ?named (the|my) (.+? to )", r"rename \1 \2"),            # "We named the report file to final report"
    (r"^\W*(?:watch|was|what|once|wants) the (weather|forecast|temperature)\b", r"what's the \1"),
)]


# "In Hyderabad" -> "in Hyder about", "and height of about". Nobody says "in Highland about".
HYDERABAD = re.compile(r"(?:(?<=weather)|(?<=raining)|(?<=forecast)|(?<=time is it)|(?<=temperature)|(?<=hot is it)|(?<=cold is it)) (?:in|and|for|at) (?:h[iy][a-z]*|hei?[dgt][a-z]*)(?: (?:of|a|the|or))? (?:about|a bad|abad)\b(?=[.?!]*$| (?:to|now|right|this|next|on|at)\w*\b)", re.I)


# "Close the calculator" -> "Who's the calculator?". Closing always asks first, so a wrong guess does no harm.
NOT_CLOSE = re.compile(r"(?:who's|whose|who is|post|posts|clothes|cloth|those|lose|goes|hose|pose|clothe|chose|cause)\s+(the|a|my)\s+(calculator|browser|window|tab|notepad|"
                       r"terminal|camera|settings|calendar|app|folder|file explorer|task manager|chrome|spotify|excel|word|paint|edge|firefox)", re.I)


def spelled_like(text: str, least: float) -> str:
    """ "Is it raining in Bagelkot now?" -> Bagalkot, when the place is written almost like one city and clearly less like any other."""
    m = ABOUT.fullmatch(text.strip(" .?!,"))
    if not m or m[2].lower() != "in" or re.match(r"(my|the|a|an|this|here|general)\b", m[3], re.I):
        return text
    when = WHEN.search(m[3])
    place = (m[3][: when.start()] if when else m[3]).strip(" .?!,")
    alike = lambda a, b: max(difflib.SequenceMatcher(None, _letters(a), _letters(b)).ratio(), difflib.SequenceMatcher(None, _sound(a), _sound(b)).ratio() if BY_SOUND else 0)
    if len(place.split()) > 1:                   # a name in pieces ("Hyder about") is seldom a real town, even if both models wrote it
        least = min(least, 0.7 if SMALL.search(place) else PIECES)
    (score, city), *others = sorted(((alike(place, c), c) for c in places()), reverse=True)
    if _letters(city) == _letters(place) or score < least:
        return text
    rival = next((r for r, c in others if alike(c, city) < 0.85), 0.0)            # Bagalkote isn't a rival of Bagalkot
    return text if score - rival < 0.1 else text.replace(place, city)


def second_guess(whisper, pcm: np.ndarray, text: str, cities=True) -> str:
    """The text, or the known command (or city) that was more likely said."""
    for wrong, right in SMALL_SLIPS:
        text = wrong.sub(right, text)
    text = HYDERABAD.sub(" in Hyderabad", text)
    if SLIP.fullmatch(text.strip(" .?!,")):
        return "what time is it"
    if m := NOT_CLOSE.fullmatch(text.strip(" .?!,")):
        return f"close {m[1]} {m[2]}".lower()
    said, least = text.strip(" .?!,"), LIKELY_CITY
    if not (near := with_places(said) if cities else {}):
        near, least = dict.fromkeys(similar(said, known()), CLOSE), LIKELY
    if not near:
        return text
    mine, *others = likelihoods(whisper, pcm, [said, *near])
    score, best = max(zip(others, near))
    if score >= least and score >= mine - near[best]:
        return best
    return spelled_like(text, 0.85) if cities else text
