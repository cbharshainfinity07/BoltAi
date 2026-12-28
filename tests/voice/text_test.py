"""What Bolt does with the words after speech to text wrote them down: numbers, dates and the usual slips. No model needed.

    python -I tests/voice/text_test.py
"""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "agent"), str(ROOT / "tests/voice")]
from second_guess import second_guess  # noqa: E402
from two_minds import digits  # noqa: E402

DIGITS = {
    "What day of the week is the twenty second of March": "What day of the week is the 22nd of March",
    "Remind me on the twenty third": "Remind me on the 23rd",
    "My exam is on June twenty first": "My exam is on June 21st",
    "Is the thirty-first a holiday?": "Is the 31st a holiday?",
    "Set a twenty second timer": "Set a 20 second timer",
    "Cancel the thirty second timer": "Cancel the 30 second timer",
    "Set a timer for fifteen minutes": "Set a timer for 15 minutes",
    "Wake me at six forty five": "Wake me at 6:45",
    "Volume twenty five": "Volume 25",
    "Will it rain to morrow": "Will it rain tomorrow",
}
SLIPS = {                                                       # the text comes back as it was, unless it's one of the usual slips
    "But I miss it.": "what time is it",
    "How did I miss it?": "what time is it",
    "That I am is it.": "what time is it",
    "When I'm is it?": "what time is it",
    "So that I miss it.": "what time is it",
    "Thime is it.": "what time is it",
    "When I am home, remind me.": "When I am home, remind me.",
    "Where'd I miss it?": "what time is it",
    "Did I miss it?": "what time is it",
    "Did I miss a call?": "Did I miss a call?",
    "How did I miss the call?": "How did I miss the call?",
    "Who's the calculator?": "close the calculator",
    "How is the weather?": "How is the weather?",
    "Time now.": "Time now.",
    "Lower the volume.": "Lower the volume.",
}

def two(whisper: list, parakeet: list, sure: dict) -> str:
    """What Bolt makes of it when the two speech models write these texts; sure: how likely each text is to both of them (-1 if not in it)."""
    import numpy as np
    import two_minds as T
    class W:
        def __init__(self, _): pass
        def listen(self, *_): pass
        def write(self): return whisper
        def likely(self, texts): return [sure.get(t, -1.0) for t in texts]
    class P:
        def listen(self, _): return None
        def write(self, *_): return [(t, sure.get(t, -1.0)) for t in parakeet]
        def likely(self, _, texts): return [sure.get(t, -1.0) for t in texts]
    T.Whisper, T.speech_only = W, lambda pcm: pcm
    maybe = []                                                  # as Bolt itself asks: without it, 0.2.1's crash here went unseen
    text = T.understand(None, P(), np.zeros(16000, np.float32), "", loud=False, maybe=maybe)[0]
    assert text not in maybe
    return text


TWO = [                                                         # Whisper's texts, Parakeet's, how likely; what Bolt should make of it
    (["Hey Bolt."], ["Tell me when my battery is low."], {"Tell me when my battery is low.": -2.0}, "Tell me when my battery is low."),
    (["Hey Bolt.", "Hey Bolt, stop."], ["Habold."], {}, "Hey Bolt."),                             # nobody asked for anything
    (["Hey Bolt.", "Hey Bolt, stop."], ["Stop the music."], {"Stop the music.": -25.0}, "Hey Bolt."),        # Parakeet doesn't believe it itself
    (["Hey Bolt, what did I copy earlier?", "Hey Bolt,"], ["Hey Bolt, what did I coffee earlier?"], {"Hey Bolt,": -0.1, "Hey Bolt, what did I copy earlier?": -10.0, "Hey Bolt, what did I coffee earlier?": -14.0}, "Hey Bolt, what did I copy earlier?"),
]

SURE = [                                                        # Parakeet's log chance, Whisper's, the text, a loud room? sure enough to act on it?
    (-14.0, -4.5, "Hey Bolt, rename the report file to final report.", True, True),               # long, so -14 isn't much
    (-14.0, -4.5, "Pause the video.", True, False),              # short, and both doubt it
    (-99.0, -1.0, "Pause the video.", True, True),
    (-99.0, -6.0, "Hey Bolt, how much is 18% of 4200?", True, False),
    (-19.0, -8.0, "Hey Bolt, stop.", False, True),               # nobody else is talking
    (-40.0, -9.0, "Hey Bolt, stop.", False, False),
]

FAIR = [                                                        # what a real person said, what Bolt wrote; is that all right? (run_voice_tests.py, real_score)
    ("what is the weather in beijing", "What's the weather in Beijing?", True),
    ("what is elvis favorite ride", "What is Elvis' favourite ride?", True),
    ("i want to listen to up beat music", "I want to listen to upbeat music.", True),
    ("wake me at seven a m", "Wake me at 7:00 a.m.", True),
    ("i can't hear it", "I cannot hear it.", True),
    ("dont wake me", "Don't wake me.", True),
    ("olly play it", "Bolt, play it.", True),
    ("play it again", "Play Italian.", False),
    ("turn on the light", "Turn off the light.", False),
    ("i can hear it", "I can't hear it.", False),
    ("whats on my list", "What was on my list?", False),
    ("make it brighter", "Make its brighter.", False),
    ("set it for seven", "Set it for eleven.", False),
]

OTHERS = [                                                      # versions as (Parakeet's log chance, Whisper's, text), what Bolt wrote, what goes along
    ([(-6, -5, "Hey Bolt, tolerate at present."), (-7, -5.5, "Hey Bolt, dollar rate at present.")], "Hey Bolt, tolerate at present.", ["dollar rate at present."]),
    ([(-6, -5, "Hey Bolt, open the door."), (-30, -25, "Hey Bolt, open the drawer.")], "Hey Bolt, open the door.", []),              # it was clear
    ([(-6, -5, "Hey Bolt, play jazz."), (-6.2, -5, "Hey, Bolt. Play jazz!")], "Hey Bolt, play jazz.", []),                           # the same words
    ([(-6, -5, "Hey Bolt, play a."), (-6.5, -5, "Hey Bolt, play b."), (-7, -5, "Hey Bolt, play c."), (-7.2, -5, "Hey Bolt, play d.")], "Hey Bolt, play a.", ["play b.", "play c."]),
    ([(-6, -5, "Hey Bolt, play a."), (-6.5, -5, "Hey Bolt, play b.")], "Hey Bolt, play b.", ["play a."]),                            # the second was chosen
]

if __name__ == "__main__":
    wrong = [(t, digits(t), want) for t, want in DIGITS.items() if digits(t) != want]
    wrong += [(t, got, want) for t, want in SLIPS.items() if (got := second_guess(None, None, t, cities=False)) != want]
    wrong += [(w, got, want) for w, p, sure, want in TWO if (got := two(w, p, sure)) != want]
    from run_voice_tests import real_score
    from two_minds import sure_of
    wrong += [(t, got, want) for p, q, t, loud, want in SURE if (got := sure_of(p, q, t, loud)) != want]
    wrong += [(f"{said} / {heard}", got, want) for said, heard, want in FAIR if (got := real_score(said, heard) == 1) != want]
    from two_minds import others
    wrong += [(text, got, want) for v, text, want in OTHERS if (got := others([(p, t) for p, _, t in v], [q for _, q, _ in v], v[0][2], text)) != want]
    for t, got, want in wrong:
        print(f"WRONG: {t!r} became {got!r}, not {want!r}")
    n = sum(map(len, (DIGITS, SLIPS, TWO, FAIR, SURE, OTHERS)))
    print(f"{n - len(wrong)} of {n} right")
    sys.exit(bool(wrong))
