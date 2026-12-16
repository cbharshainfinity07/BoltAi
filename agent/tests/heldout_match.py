r"""Held-out check: written after the guards were tuned on test_match.py, and not used to tune anything.
    .venv\Scripts\python.exe -I tests\heldout_match.py
"""
import sys
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]; sys.path.insert(0, str(ROOT))
import command_match as cm
SHOULD = [
    ("please close the tab I'm on", "close tab"), ("this tab can go", "close tab"), ("new browser tab", "new tab"),
    ("undo closing that tab", "reopen tab"), ("jump to the next tab", "next tab"), ("back one tab", "previous tab"),
    ("hit refresh", "reload page"), ("skip this", "next song"), ("go back to the last track", "previous song"),
    ("pause the song", "pause"), ("start playing again", "play"), ("crank it up", "volume up"),
    ("bring the volume down", "volume down"), ("I can barely hear this", "volume up"), ("way too loud", "volume down"),
    ("turn off all sound", "mute"), ("put focus mode on", "do not disturb"), ("turn focus mode off", "turn off do not disturb"),
    ("what's on my clipboard", "show clipboard"), ("is my cpu maxed out", "show system monitor"),
    ("screenshot please", "take a screenshot"), ("what's the time right now", "what time is it"),
    ("which date is it", "what's the date"), ("take me to my youtube channel", "open my youtube page"),
    ("show my youtube subscriptions", "open youtube subscriptions"), ("open youtube liked list", "open youtube liked videos"),
    ("any new emails", "open gmail"), ("google home page", "open google"),
]
SHOULD_NOT = [
    "play some jazz on spotify", "close all windows", "turn up the heat", "skip breakfast", "refresh my memory",
    "what's my battery", "open a new document", "new message from john", "go back home", "pause for a second and think",
    "what's the news", "show me pictures of cats", "lock my computer", "is it going to rain", "volume of a sphere",
    "how do I focus better", "my mail hasn't arrived", "mute rahul in the group",
]
def run(m):
    hit=wrong=miss=fp=0
    for s,w in SHOULD:
        r=m.match(s)
        if r["phrase"]==w: hit+=1
        elif r["phrase"]: wrong+=1; print(f"  WRONG {s!r} -> {r['phrase']!r} (want {w!r}) {r['score']}")
        else: miss+=1; print(f"  miss  {s!r} best {r['best']!r} {r['score']}/{r['second']}")
    for s in SHOULD_NOT:
        r=m.match(s)
        if r["phrase"]: fp+=1; print(f"  FALSE {s!r} -> {r['phrase']!r} {r['score']}")
    print(f"cutoff {cm.MIN_SCORE} margin {cm.MIN_MARGIN}: right {hit}/{len(SHOULD)} wrong {wrong} missed {miss} false {fp}/{len(SHOULD_NOT)}")
m=cm.Matcher(ROOT/"models"/"minilm")
for s,g in [(0.62,0.04),(0.55,0.0)]:
    cm.MIN_SCORE, cm.MIN_MARGIN = s,g; run(m)
