"""Draws the README artwork: hero.svg (moves by itself) and the cards.   python docs/assets/source/render.py [names]   (needs Chrome and ffmpeg)
Illustrations in the app's style, not screenshots; only the phones show Bolt's real page, with made-up music."""
import base64, math, re, subprocess, sys, tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

HERE = Path(__file__).resolve().parent
OUT, ROOT = HERE.parent, HERE.parents[2]
CHROME = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
RING = ["#ffa662", "#ffd8b4", "#fffdf8", "#b4d8ff", "#5a9bff"]
SANS = "'Segoe UI Variable Display','Segoe UI','SF Pro Display',Inter,system-ui,sans-serif"

# ---- the phone page's own dot letters: 5 wide, 7 high, one number per column
src = next(p for p in (ROOT / "phone/page").glob("*.js") if "const FONT" in p.read_text("utf8")).read_text("utf8")
FONT = "".join(re.findall(r'"([^"]*)"', re.search(r"const FONT = (.*?);\n", src, re.S)[1]))
GLYPH = {FONT[i]: [int(FONT[i + 1 + 2 * k:i + 3 + 2 * k], 16) for k in range(5)] for i in range(0, len(FONT) - 10, 11)}


def dots(text, x, y, c, fill="#fff", extra=""):
    """Text as one path of dots, `c` wide each. Returns the path and where it ends."""
    d = []
    for ch in text:
        cols = GLYPH[ch]
        full = [i for i, v in enumerate(cols) if v] or [0, 1]
        for i in range(full[0], full[-1] + 1):
            for j in range(7):
                if cols[i] >> j & 1:
                    d.append(f"M{x + (i - full[0]) * c + .06 * c:.1f} {y + (j + .5) * c:.1f}a{.44 * c:.2f} {.44 * c:.2f} 0 1 0 {.88 * c:.2f} 0a{.44 * c:.2f} {.44 * c:.2f} 0 1 0-{.88 * c:.2f} 0")
        x += (full[-1] - full[0] + 2) * c
    return f'<path fill="{fill}" {extra} d="{"".join(d)}"/>', x - c


def light(k):
    k = min(.9999, max(0, k)) * 4
    a, b = RING[int(k)], RING[int(k) + 1]
    return "#" + "".join(f"{round(int(a[i:i + 2], 16) * (1 - k % 1) + int(b[i:i + 2], 16) * (k % 1)):02x}" for i in (1, 3, 5))


def ball(cx, cy, R, step=11.4, cls=True):
    """Bolt's ball. With classes, rings of dots breathe outwards."""
    n, o = int(step), []
    for y in range(-n, n + 1):
        for x in range(-n, n + 1):
            u, v = x / step, y / step
            p = u * u + v * v
            if p <= 1:
                r = R / step * .43 * (.24 + .9 * max(0, .82 * math.sqrt(1 - p) - .2 * u - .28 * v) ** .8)
                c = f' class="r{round(math.hypot(x, y))}"' if cls else ""
                o.append(f'<circle{c} cx="{cx + u * R:.1f}" cy="{cy + v * R:.1f}" r="{r:.2f}" fill="{light((u * .8 + v * .6 + 1) / 2)}"/>')
    return "".join(o)


def line(i, w, y, amp):
    yy = lambda x: y + i * 17 + (1 - (2 * x / w - 1) ** 2) * (amp + i * 4) + math.sin(x / w * 7 + i * .32) * 12
    return "M" + " L".join(f"{x:.0f} {yy(x):.1f}" for x in range(-20, w + 41, 40))


def lines(w, y, amp, n, a=.12):
    return "".join(f'<path d="{line(i, w, y, amp)}" fill="none" stroke="url(#ring)" stroke-width="1.4" opacity="{a + i * .035:.2f}"/>' for i in range(n))


DEFS = f'''<linearGradient id="ring">{"".join(f'<stop offset="{i / 4}" stop-color="{c}"/>' for i, c in enumerate(RING))}</linearGradient>
<radialGradient id="warm"><stop stop-color="#ffa662" stop-opacity=".34"/><stop offset="1" stop-color="#ffa662" stop-opacity="0"/></radialGradient>
<radialGradient id="cold"><stop stop-color="#5a9bff" stop-opacity=".38"/><stop offset="1" stop-color="#5a9bff" stop-opacity="0"/></radialGradient>'''


def hero():
    w, h = 1280, 560
    name, _ = dots("Bolt", 84, 118, 21)
    pulses = "".join(f'<circle r="3.6" fill="{RING[(i * 2) % 5]}"><animateMotion dur="{7 + i * 1.3}s" begin="-{i * 2.1}s" repeatCount="indefinite" path="{line(i * 2 + 1, w, 392, 60)}"/></circle>' for i in range(5))
    rings = "".join(f".r{i}{{animation-delay:{-3.2 + i * .16:.2f}s}}" for i in range(13))
    chip = lambda x, wd, s: f'<g><rect x="{x}" y="428" width="{wd}" height="44" rx="22" fill="#12141a" stroke="#fff" stroke-opacity=".22"/><text x="{x + wd / 2}" y="456" text-anchor="middle" font-size="18" font-weight="600" fill="#fff">{s}</text></g>'
    return f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" role="img" aria-label="Bolt. Say it, and your PC does it.">
<style>text{{font-family:{SANS}}}circle[class]{{transform-box:fill-box;transform-origin:center;animation:b 3.2s ease-in-out infinite}}@keyframes b{{0%,60%,100%{{transform:scale(1)}}25%{{transform:scale(1.2)}}}}{rings}@media(prefers-reduced-motion:reduce){{circle[class]{{animation:none}}}}</style>
<defs>{DEFS}<clipPath id="c"><rect width="{w}" height="{h}" rx="36"/></clipPath></defs>
<g clip-path="url(#c)"><rect width="{w}" height="{h}" fill="#050608"/><circle cx="780" cy="430" r="420" fill="url(#warm)"/><circle cx="1150" cy="250" r="460" fill="url(#cold)"/>
{lines(w, 392, 60, 11)}{pulses}{ball(1000, 262, 192)}{name}
<text x="84" y="334" font-size="40" font-weight="700" fill="#fff" letter-spacing="-.6">Say it, and your PC does it.</text>
<text x="84" y="380" font-size="25" fill="#c3c7d1">A small island for Windows that listens, acts and keeps watch.</text>
{chip(84, 148, "“Hey Bolt”")}{chip(244, 214, "Works from your phone")}{chip(470, 214, "Voice stays on your PC")}</g>
<rect x=".75" y=".75" width="{w - 1.5}" height="{h - 1.5}" rx="35.5" fill="none" stroke="url(#ring)" stroke-opacity=".55" stroke-width="1.5"/></svg>'''


# ---- the cards: 800 x 470
pic = lambda n: "data:image/webp;base64," + base64.b64encode((HERE / n).read_bytes()).decode()
WAVE = '<div class="wv">' + "".join(f'<i style="height:{h}px;background:{light(k / 8)}"></i>' for k, h in enumerate([18, 34, 52, 30, 46, 60, 40, 54, 24])) + "</div>"
ORB = f'<svg class="orb" viewBox="0 0 76 76">{ball(38, 38, 37, 7.4, False)}</svg>'
isl = lambda left, t, s, right="", c="": f'<div class="isl {c}">{left}<div class="tx"><div class="t">{t}</div><div class="s">{s}</div></div>{right}</div>'
ico = lambda body, bg: f'<div class="ic" style="background:{bg}">{body}</div>'
EYE = '<svg width="42" height="42" viewBox="0 0 24 24" fill="none" stroke="#0b0c10" stroke-width="2"><path d="M2 12s3.6-6.500 10-6.500S22 12 22 12s-3.600 6.500-10 6.500S2 12 2 12z"/><circle cx="12" cy="12" r="2.800"/></svg>'
phone = lambda n, st: f'<div class="ph" style="{st}"><img src="{pic(n)}"></div>'
CARDS = {
    "voice": ("Just say it", "Apps, files, windows, settings and the web, by voice.", lambda: isl(ORB, "“Dim the screen”", "Brightness 40%", WAVE)),
    "watch": ("Bolt Watch", "“When a PDF finishes downloading, move it to Documents.”", lambda: isl(ico(EYE, "#b4d8ff"), "Download finished", "Moved notes.pdf to Documents", '<div class="s">now</div>')),
    "phone": ("In your pocket", "Talk to your PC, see its screen and use it, from anywhere.", lambda: phone("home-dark.webp", "left:206px;top:28px;transform:rotate(-7deg)") + phone("home-light.webp", "left:412px;top:44px;transform:rotate(6deg)")),
    "black": ("Screen off", "The PC looks switched off. Your phone still sees everything.", lambda: '<div class="lap"><div class="lid"></div><div class="base"></div></div>' + phone("control.webp", "left:500px;top:30px;transform:rotate(5deg)")),
    "media": ("Now playing", "Spotify, YouTube and VLC, with a live waveform.", lambda: isl('<div class="art"></div>', "Night Drive", "Aurora Lane<div class='bar'><b></b></div>", WAVE)),
    "safe": ("Asks first", "Risky things wait for your yes. After that, just say “undo”.", lambda: isl(ico("?", "#ffa662"), "Delete old resume?", "To the Recycle Bin", '<div class="btn no">Cancel</div><div class="btn">Allow</div>')),
    "alerts": ("Never miss it", "Messages, battery, Wi-Fi, Bluetooth, downloads, calendar.", lambda: isl(ico("R", "#ffd8b4"), "Riya", "Lunch at 1?", '<div class="s">now</div>')),
    "focus": ("Everyday tools", "Timers, notes, clipboard history, file shelf, system monitor.", lambda: isl('<svg width="76" height="76" viewBox="0 0 76 76" fill="none" stroke-width="9"><circle cx="38" cy="38" r="31" stroke="#ffffff24"/><circle cx="38" cy="38" r="31" stroke="#ffa662" stroke-linecap="round" stroke-dasharray="146 195" transform="rotate(-90 38 38)"/></svg>', "Focus", "Timer", '<div class="big">20:00</div>', "sm")),
}
CSS = f'''*{{margin:0;box-sizing:border-box}}html,body{{background:transparent;width:800px;height:470px;overflow:hidden;font-family:{SANS};color:#fff}}
.card{{position:relative;width:800px;height:470px;border-radius:32px;overflow:hidden;background:#050608}}.card>svg.bg,.card>svg.top{{position:absolute;inset:0}}
.sub{{position:absolute;left:44px;right:30px;bottom:34px;font-size:23px;color:#c3c7d1;font-weight:500}}
.isl{{position:absolute;left:95px;top:88px;width:610px;height:112px;border-radius:60px;display:flex;align-items:center;gap:20px;padding:0 34px 0 18px;background:linear-gradient(#000,#000) padding-box,linear-gradient(90deg,{",".join(RING)}) border-box;border:2.5px solid transparent;box-shadow:0 0 60px #5a9bff40,0 0 60px #ffa66230}}
.isl.sm{{left:150px;width:500px}}.tx{{flex:1;min-width:0;white-space:nowrap}}.t{{font-size:29px;font-weight:700;letter-spacing:-.4px}}.s{{font-size:21px;color:#a3a7b1;margin-top:2px}}
.orb,.ic,.art{{flex:none;width:76px;height:76px;border-radius:50%}}.ic{{display:grid;place-items:center;font-size:36px;font-weight:800;color:#0b0c10}}
.art{{border-radius:20px;background:radial-gradient(circle at 26% 24%,#ffa662,transparent 58%),radial-gradient(circle at 80% 80%,#5a9bff,transparent 62%),#12151f}}
.wv{{display:flex;gap:6px;align-items:center}}.wv i{{width:7px;border-radius:4px}}.bar{{height:5px;border-radius:3px;background:#ffffff26;margin-top:9px;width:300px}}.bar b{{display:block;width:44%;height:5px;border-radius:3px;background:#fff}}
.btn{{border-radius:99px;padding:11px 22px;font-size:20px;font-weight:700;background:#fff;color:#000}}.btn.no{{background:#26282f;color:#fff}}.isl:has(.btn){{left:60px;width:680px;padding-right:22px;gap:14px}}.big{{font-size:46px;font-weight:700;color:#ffa662;letter-spacing:-1px}}
.ph{{position:absolute;width:182px;height:380px;border-radius:30px;background:#000;border:5px solid #15171c;box-shadow:0 0 0 2px #7f8593,0 30px 60px #000c;overflow:hidden}}.ph img{{width:100%;height:100%;display:block}}
.card:after{{content:"";position:absolute;left:0;right:0;bottom:0;height:215px;background:linear-gradient(transparent,#050608e0 45%)}}.card.p:after{{background:linear-gradient(transparent,#050608 45%)}}.card .sub,.card .top{{z-index:2}}
.lap{{position:absolute;left:84px;top:52px}}.lid{{width:390px;height:226px;border-radius:16px 16px 3px 3px;background:#000;box-shadow:inset 0 0 0 2px #6b7180}}.base{{margin-left:-30px;width:450px;height:14px;background:linear-gradient(#dfe3ea,#7b818d 35%,#2f323a);border-radius:2px 2px 14px 14px}}'''


def card(name, profile):
    title, sub, body = CARDS[name]
    art, _ = dots(title, 44, 336, 6.6)
    k = "p" if name in ("phone", "black") else ""
    page = Path(profile) / f"{name}.html"
    page.write_text(f'''<!doctype html><meta charset="utf-8"><style>{CSS}</style><div class="card {k}"><svg class="bg" viewBox="0 0 800 470"><defs>{DEFS}</defs><circle cx="150" cy="330" r="330" fill="url(#warm)"/><circle cx="690" cy="190" r="360" fill="url(#cold)"/>{lines(800, 215, 45, 13, .1)}</svg>{body()}
<svg class="top" viewBox="0 0 800 470">{art}<rect x="1" y="1" width="798" height="468" rx="31" fill="none" stroke="#fff" stroke-opacity=".16" stroke-width="2"/></svg><div class="sub">{sub}</div></div>''', "utf8")
    shot, out = Path(profile) / f"{name}.png", OUT / f"{name}.webp"
    subprocess.run([CHROME, "--headless=new", f"--user-data-dir={profile}/{name}", "--hide-scrollbars", "--force-device-scale-factor=2", "--default-background-color=00000000",
                    "--virtual-time-budget=2000", "--window-size=800,470", f"--screenshot={shot}", page.as_uri()], check=True, capture_output=True, timeout=60)
    subprocess.run(["ffmpeg", "-v", "error", "-y", "-i", str(shot), "-c:v", "libwebp", "-quality", "92", str(out)], check=True)
    return f"{name} {out.stat().st_size // 1024} KB"


if __name__ == "__main__":
    names = sys.argv[1:] or ["hero", *CARDS]
    if "hero" in names:
        (OUT / "hero.svg").write_text(hero(), "utf8")
        print("hero", (OUT / "hero.svg").stat().st_size // 1024, "KB")
    with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile, ThreadPoolExecutor(2) as pool:
        print(*pool.map(lambda n: card(n, profile), [n for n in names if n != "hero"]), sep="\n")
