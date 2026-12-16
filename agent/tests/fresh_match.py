r"""Third set, written after all tuning and not used to change anything. Its number is the one to quote.
    .venv\Scripts\python.exe -I tests\fresh_match.py
"""
import sys
from pathlib import Path
ROOT = Path(__file__).resolve().parents[1]; sys.path.insert(0, str(ROOT))
import command_match as cm
SHOULD = [
    ("get rid of this tab", "close tab"), ("kill the tab", "close tab"), ("give me another tab", "new tab"),
    ("bring back the tab I closed", "reopen tab"), ("go to the tab on the right", "next tab"),
    ("previous tab please", "previous tab"), ("refresh this", "reload page"), ("play the next one", "next song"),
    ("play that last song again", "previous song"), ("hold the music", "pause"), ("continue the song", "play"),
    ("louder please", "volume up"), ("make it quieter", "volume down"), ("silence the sound", "mute"),
    ("sound back on", "unmute"), ("don't bother me with notifications", "do not disturb"),
    ("let notifications through again", "turn off do not disturb"), ("what did I copy", "show clipboard"),
    ("open my notes", "show notes"), ("how busy is my computer", "show system monitor"),
    ("capture the screen", "take a screenshot"), ("tell me the time", "what time is it"),
    ("what day is today", "what's the date"), ("start timing", "start a stopwatch"),
    ("open my youtube history", "open youtube history"), ("youtube watch later", "open youtube watch later"),
    ("go to my inbox", "open gmail"), ("open youtube", "open youtube"),
]
SHOULD_NOT = [
    "close the door", "open the window", "play football tomorrow", "next week's schedule", "turn down the offer",
    "who sang this song", "how loud is a jet engine", "take a picture of me", "send a message to mom",
    "what time does the shop close", "copy that", "my notes from class were good", "refresh your knowledge",
    "the tab at the restaurant", "youtube is down", "is google a good company", "pause and reflect", "volume two of the book",
]
hit=wrong=miss=fp=0
m=cm.Matcher(ROOT/"models"/"minilm")
for s,w in SHOULD:
    r=m.match(s)
    if r["phrase"]==w: hit+=1
    elif r["phrase"]: wrong+=1; print(f"  WRONG {s!r} -> {r['phrase']!r} (want {w!r}) {r['score']}")
    else: miss+=1; print(f"  miss  {s!r} best {r['best']!r} {r['score']}/{r['second']}")
for s in SHOULD_NOT:
    r=m.match(s)
    if r["phrase"]: fp+=1; print(f"  FALSE {s!r} -> {r['phrase']!r} {r['score']}")
print(f"cutoff {cm.MIN_SCORE} margin {cm.MIN_MARGIN}: right {hit}/{len(SHOULD)} wrong {wrong} missed {miss} false {fp}/{len(SHOULD_NOT)}")
