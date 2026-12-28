r"""Does Bolt write the names it was taught, and leave everything else alone?   python -I tests/voice/names_test.py <out.json> [part of]

Bolt's own natural voices say sentences with taught names, with other names that sound alike, and with none. Bolt's own listening writes them
down, and what Whisper thinks of each possible name is saved, so the limits in agent/names.py can be chosen from it. Computer voices with an
American or British accent: real people say Indian names better than these do, and differently."""
import json, os, sys, time
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
import hard_test as H
import numpy as np
from scipy.signal import resample_poly

TAUGHT = [["Sahaj", "Priya", "Naveen", "Kavya", "Bhargav"], ["Harish", "Ishaan", "Meghana", "Chethan", "Anvitha"], ["Tejas", "Shreya", "Pranav", "Aarohi", "Vismaya"]]
WITH = ["Who is {}?", "Call {}.", "Send a message to {} saying I'll be late.", "Remind me to call {} at 6.", "Hey Bolt, open {}'s folder.", "When is {}'s birthday?"]
OTHERS = ["Sanjay", "Suraj", "Sarah", "Nathan", "Kevin", "Harris", "Megan", "Ethan", "Ivan", "Sharon", "Pranay", "Tom", "Maria", "Riya", "Navya", "Barbara"]      # people who weren't taught, some very close
PLAIN = [s[0].upper() + s[1:] + "." for s in H.SAY] + ["Who is the president of India?", "Say hello in Hindi.", "Search for private jets.", "Open the kitchen photos.", "Play some Arijit Singh songs.",
         "What is a harsh winter?", "Show me a nation of islands.", "Read the news from China.", "Find the chapter on nouns.", "What does envy mean?", "Is it raining in Harihar?", "Prepare a table of prices."]


def main():
    out, part, of = Path(sys.argv[1]), *(map(int, sys.argv[2:4]) if len(sys.argv) > 3 else (0, 1))
    from natural_voice import NaturalVoice, voices
    import names as N
    d = H.AGENT / "models" / "kokoro"
    v, who, ag, g, rows, t0 = NaturalVoice(d), voices(d), H.listener().agent, np.random.default_rng(part), [], time.time()
    todo = [(k, "taught", w.format(n), n) for k, ns in enumerate(TAUGHT) for n in ns for w in WITH]
    closest = lambda n: max(range(3), key=lambda k: max(N.near(n, x) for x in TAUGHT[k]))
    todo += [(closest(n), "other", WITH[i % len(WITH)].format(n), n) for i, n in enumerate(o for o in OTHERS for _ in range(3))] + [(k, "plain", s, "") for s in PLAIN for k in range(3)]
    for i, (k, kind, said, name) in list(enumerate(todo))[part::of]:
        a = np.asarray(v.speak(said, who[i % len(who)], float(g.uniform(.85, 1.2))), np.float32)
        a = resample_poly(a, 2, 3).astype(np.float32); a = np.concatenate([np.zeros(4000, np.float32), a / np.abs(a).max() * .3, np.zeros(8000, np.float32)]) + g.normal(0, .001, len(a) + 12000).astype(np.float32)
        ag.names = []
        text = ag.transcribe(a); near = N.with_names(text, TAUGHT[k]); t = time.perf_counter()
        c = N.chances(ag.whisper, a, [text, *(o[0] for o in near)], TAUGHT[k]) if near else []
        rows.append(dict(kind=kind, said=said, name=name, taught=k, text=text, near=near, chances=[round(x, 2) for x in c], ms=round((time.perf_counter() - t) * 1000), final=N.put_names(ag.whisper, a, text, TAUGHT[k]) if near else text))
    out.write_text(json.dumps(rows), encoding="utf-8")
    L = H.functools.partial(lambda s: "".join(ch for ch in s.lower() if ch.isalnum()))
    has = lambda r, t: L(r["name"]) in L(t)
    for kind in ("taught", "other", "plain"):
        q = [r for r in rows if r["kind"] == kind]
        changed = [r for r in q if r["final"] != r["text"]]
        print(f"{kind}: {len(q)}", *([f"name right before {sum(has(r, r['text']) for r in q)}, after {sum(has(r, r['final']) for r in q)}"] if kind != "plain" else []), f"changed {len(changed)}", f"asked {sum(bool(r['near']) for r in q)}")
    print(f"{time.time() - t0:.0f} s")


if __name__ == "__main__":
    main()
