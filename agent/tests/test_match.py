r"""Accuracy check for the meaning matcher (command_match.py). Phrases here are NOT in the catalogue.

    .venv\Scripts\python.exe -I tests\test_match.py            # report at the current cutoff
    .venv\Scripts\python.exe -I tests\test_match.py --sweep    # try other cutoffs
"""
import sys, time
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
import command_match as cm

SHOULD = [  # (said, expected canonical)
    ("could you close this tab for me", "close tab"), ("shut down this tab", "close tab"),
    ("close that tab", "close tab"), ("I'm done with this tab", "close tab"),
    ("open up a fresh tab", "new tab"), ("I need a new tab", "new tab"),
    ("oops bring that tab back", "reopen tab"), ("restore closed tab", "reopen tab"),
    ("switch tabs to the right", "next tab"), ("go one tab back", "previous tab"),
    ("refresh the website", "reload page"), ("reload it", "reload page"),
    ("skip to the next one", "next song"), ("next please", "next song"), ("change this track", "next song"),
    ("play the song before", "previous song"),
    ("pause it", "pause"), ("stop the song", "pause"), ("keep playing", "play"), ("resume", "play"),
    ("mute everything", "mute"), ("turn the volume up a bit", "volume up"), ("it's too quiet", "volume up"),
    ("lower it", "volume down"), ("too loud", "volume down"),
    ("I want to focus", "do not disturb"), ("stop notifications", "do not disturb"),
    ("show me my clipboard", "show clipboard"), ("what's using my cpu", "show system monitor"),
    ("grab my screen", "take a screenshot"), ("what's the time", "what time is it"),
    ("what is today", "what's the date"), ("open youtube for me", "open youtube"),
    ("go to my channel on youtube", "open my youtube page"), ("show my youtube channel", "open my youtube page"),
    ("youtube history please", "open youtube history"), ("open my email", "open gmail"),
    ("show me my inbox", "open gmail"),
]
SHOULD_NOT = [
    "what's the weather tomorrow", "write an email to my boss", "tell me a joke", "how far is the moon",
    "book a flight to delhi", "who won the match yesterday", "send a message to mom", "delete all my files",
    "order pizza", "what is the capital of france", "translate hello to hindi", "I love you", "thank you",
    "open the door", "turn on the lights", "call rahul", "how are you", "set an alarm for 7 am",
    "close the window", "shut down the computer", "restart my laptop", "buy a new phone",
]


def run(m, show=True):
    hit = wrong = miss = fp = 0
    for said, want in SHOULD:
        r = m.match(said)
        if r["phrase"] == want: hit += 1
        elif r["phrase"]: wrong += 1; show and print(f"  WRONG  {said!r} -> {r['phrase']!r} (want {want!r}) {r['score']}")
        else: miss += 1; show and print(f"  miss   {said!r} best {r['best']!r} {r['score']} / {r['second']}")
    for said in SHOULD_NOT:
        r = m.match(said)
        if r["phrase"]: fp += 1; show and print(f"  FALSE  {said!r} -> {r['phrase']!r} {r['score']}")
    return hit, wrong, miss, fp


if __name__ == "__main__":
    t0 = time.perf_counter(); m = cm.Matcher(ROOT / "models" / "minilm"); load = time.perf_counter() - t0
    t0 = time.perf_counter()
    for _ in range(20): m.match("could you close this tab for me")
    per = (time.perf_counter() - t0) / 20 * 1000
    print(f"load {load:.2f}s, match {per:.1f} ms each, {len(m.labels)} catalogue phrases")
    if "--sweep" in sys.argv:
        for s in [0.5, 0.55, 0.6, 0.62, 0.65, 0.7, 0.75]:
            for g in [0.0, 0.02, 0.04, 0.06]:
                cm.MIN_SCORE, cm.MIN_MARGIN = s, g
                h, w, mi, f = run(m, show=False)
                print(f"cutoff {s:.2f} margin {g:.2f}: right {h}/{len(SHOULD)}  wrong {w}  missed {mi}  false {f}/{len(SHOULD_NOT)}")
    else:
        h, w, mi, f = run(m)
        print(f"cutoff {cm.MIN_SCORE} margin {cm.MIN_MARGIN}: right {h}/{len(SHOULD)}  wrong {w}  missed {mi}  false matches {f}/{len(SHOULD_NOT)}")
