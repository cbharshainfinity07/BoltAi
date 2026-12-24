r"""Does Bolt understand more when the other voices were taken out first? The same sounds for every way (lock_clean.py).

    python -I tests/voice/lock_test.py <folder of cleaned sounds> <condition> <out>
"""
import json, re, sys
from pathlib import Path

sys.path[:0] = [str(Path(__file__).resolve().parent)]
import hard_test as H
from pick_test import ASK


def main(folder, cond, out):
    import bolt_agent as B
    from run_voice_tests import heard_score
    import soundfile, two_minds as T
    out.mkdir(parents=True, exist_ok=True)
    ag, rows = H.listener().agent, []
    for f in sorted(folder.rglob(f"pick-{cond}-*.flac")):
        text = ASK[int(re.search(r"(\d+)\.flac", f.name)[1]) % len(ASK)]
        pcm = soundfile.read(f, dtype="float32")[0]
        row = {"file": f.name, "say": text, "alone": ag.whisper_alone(pcm), "alone unsure": bool(ag.unsure)}
        row["both"], row["how"] = T.understand(ag.whisper, ag.parakeet, pcm, ag.prompt())
        for k in ("alone", "both"):
            row[k + " right"] = heard_score(text, B.without_wake(row[k])) if row[k] else 0
        rows.append(row)
        if len(rows) % 50 == 0:
            print(len(rows), "alone", sum(r["alone right"] >= .85 for r in rows), "both", sum(r["both right"] >= .85 for r in rows), flush=True)
    (out / f"lock-{folder.name}-{cond}.json").write_text(json.dumps(rows), encoding="utf-8")


main(Path(sys.argv[1]), sys.argv[2], Path(sys.argv[3]))
