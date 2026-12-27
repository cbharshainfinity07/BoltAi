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
    return T.understand(None, P(), np.zeros(16000, np.float32), "", loud=False)[0]


TWO = [                                                         # Whisper's texts, Parakeet's, how likely; what Bolt should make of it
    (["Hey Bolt."], ["Tell me when my battery is low."], {"Tell me when my battery is low.": -2.0}, "Tell me when my battery is low."),
    (["Hey Bolt.", "Hey Bolt, stop."], ["Habold."], {}, "Hey Bolt."),                             # nobody asked for anything
    (["Hey Bolt.", "Hey Bolt, stop."], ["Stop the music."], {"Stop the music.": -25.0}, "Hey Bolt."),        # Parakeet doesn't believe it itself
    (["Hey Bolt, what did I copy earlier?", "Hey Bolt,"], ["Hey Bolt, what did I coffee earlier?"], {"Hey Bolt,": -0.1, "Hey Bolt, what did I copy earlier?": -10.0, "Hey Bolt, what did I coffee earlier?": -14.0}, "Hey Bolt, what did I copy earlier?"),
]

if __name__ == "__main__":
    wrong = [(t, digits(t), want) for t, want in DIGITS.items() if digits(t) != want]
    wrong += [(t, got, want) for t, want in SLIPS.items() if (got := second_guess(None, None, t, cities=False)) != want]
    wrong += [(w, got, want) for w, p, sure, want in TWO if (got := two(w, p, sure)) != want]
    for t, got, want in wrong:
        print(f"WRONG: {t!r} became {got!r}, not {want!r}")
    print(f"{len(DIGITS) + len(SLIPS) + len(TWO) - len(wrong)} of {len(DIGITS) + len(SLIPS) + len(TWO)} right")
    sys.exit(bool(wrong))
