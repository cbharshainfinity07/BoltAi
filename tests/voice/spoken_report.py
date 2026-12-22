"""The results page for spoken tests: three marks per test, a summary per kind of sound, and every recording playable."""
import html, json, sys
from datetime import datetime
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))

CSS = """body{font:16px/1.5 'Segoe UI',system-ui,sans-serif;margin:0;background:#f7f6f2;color:#0d0d0f}main{max-width:1080px;margin:auto;padding:40px 20px}
h1{font-size:40px;letter-spacing:-1px;margin:0}h2{margin:40px 0 10px}.sub{color:#5c5c66;margin:4px 0 24px}.big{display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));gap:14px}
.big div{background:#fff;border-radius:18px;padding:18px 22px}.big b{display:block;font-size:34px;letter-spacing:-1px;font-variant-numeric:tabular-nums}.big div:first-child{background:#ffd60a}
.wrap{overflow-x:auto;background:#fff;border-radius:18px}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:11px 14px;border-bottom:1px solid #ecebe6;vertical-align:top}th{font-size:14px;color:#5c5c66}
.y{color:#0b7a4b;font-weight:600}.n{color:#c02617;font-weight:600}.m{color:#8a5a00;font-weight:600}small{color:#5c5c66;display:block}audio{height:32px;width:210px}label{margin-right:14px}
@media(prefers-color-scheme:dark){body{background:#0d0d0f;color:#f4f4f6}.big div,.wrap{background:#1a1a1e}.big div:first-child{color:#0d0d0f}th,td{border-color:#2b2b31}.sub,th,small{color:#a6a6b0}.y{color:#4fd69c}.n{color:#ff8a7a}.m{color:#ffc65c}}"""


def write_report(results: list[dict], out: Path, name="", app=True) -> Path:
    """app=False: the cloud test, which has the voice agent only, so "did it" becomes "woke and heard right"."""
    from spoken import CONDITIONS
    stamp = name or f"{datetime.now():%Y%m%d-%H%M}"
    good = "Did the right thing" if app else "Woke and heard right"
    (out / f"spoken-{stamp}.json").write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    talk = [r for r in results if not r["ignored"]]
    quiet = [r for r in results if r["ignored"]]
    woke = [r for r in talk if r["woke"]]
    right = lambda r: r["heard_score"] is not None and r["heard_score"] >= 0.85
    n = lambda xs, f: f"{sum(map(bool, map(f, xs)))} / {len(xs)}"
    e = html.escape
    rows = []
    for name in dict.fromkeys(r["sound"] for r in talk):
        t = [r for r in talk if r["sound"] == name]
        w = [r for r in t if r["woke"]]
        rows.append(f"<tr><td>{e(CONDITIONS[name][0])}</td><td>{n(t, lambda r: r['woke'] == 1)}</td><td>{n(t, lambda r: r['woke'])}</td><td>{n(w, right)}</td><td>{n(t, lambda r: r['pass'])}</td></tr>")
    tests = []
    for r in results:
        if r["ignored"]:
            w = '<span class="y">stayed quiet</span>' if not r["woke"] else '<span class="n">woke up</span>'
        else:
            w = ('<span class="n">no</span>', '<span class="y">yes</span>', '<span class="m">2nd try</span>')[r["woke"]]
        h = "" if r["heard_score"] is None else f'<span class="{"y" if right(r) else "n"}">{r["heard_score"]:.0%}</span><small>{e(r["heard"])}</small>'
        did = '<span class="y">yes</span>' if r["pass"] else f'<span class="n">no</span><small>{e("; ".join(r["problems"]))}</small>'
        secs = f"{r['total_ms'] / 1000:.1f} s" if r["total_ms"] else ""
        tests.append(f'<tr class="{"p" if r["pass"] else "f"}"><td>{e(r["say"])}<small>{e(CONDITIONS[r["sound"]][0])} · {e(r["voice"])}</small></td><td>{w}</td><td>{h}</td><td>{did}<small>{e(r["answer"][:140])}</small></td><td>{secs}</td>'
                     f'<td><audio controls preload="none" src="{e(Path(r["wav"]).relative_to(out).as_posix())}"></audio></td></tr>')
    page = f"""<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width"><title>Bolt spoken tests</title><style>{CSS}</style><main>
<h1>Bolt spoken tests</h1><p class="sub">{datetime.now():%d %B %Y, %H:%M}. Computer voices spoke to {'the real Bolt app' if app else 'Bolt’s real voice agent, on a free GitHub PC,'} through a pretend microphone.</p>
<div class="big"><div>{good}<b>{n(results, lambda r: r['pass'])}</b></div><div>Woke first time<b>{n(talk, lambda r: r['woke'] == 1)}</b></div><div>Heard right, once awake<b>{n(woke, right)}</b></div><div>Ignored other talk<b>{n(quiet, lambda r: not r['woke'])}</b></div></div>
<h2>By kind of sound</h2><div class="wrap"><table><tr><th>Sound<th>Woke first time<th>Woke in two tries<th>Heard right<th>{good}</tr>{''.join(rows)}</table></div>
<h2>Every test</h2><p><label><input type="checkbox" onchange="document.querySelectorAll('tr.p').forEach(t=>t.hidden=this.checked)"> Show only failures</label></p>
<div class="wrap"><table><tr><th>Said<th>Woke<th>Heard<th>{'Did it' if app else 'Passed'}<th>Time<th>Listen</tr>{''.join(tests)}</table></div></main></html>"""
    p = out / f"spoken-{stamp}.html"
    p.write_text(page, encoding="utf-8")
    return p
