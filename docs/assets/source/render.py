"""Renders the README artwork from art.html with headless Chrome.   python docs/assets/source/render.py"""
import subprocess, tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
CHROME = r"C:\Program Files\Google\Chrome\Application\chrome.exe"
CARDS = {"hero": (1280, 560), **{n: (800, 470) for n in ("media", "voice", "watch", "alerts", "safe", "focus")}}

with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as profile:
    for name, (w, h) in CARDS.items():
        out = HERE.parent / f"{name}.png"
        subprocess.run([CHROME, "--headless=new", f"--user-data-dir={profile}", "--hide-scrollbars", "--force-device-scale-factor=2",
                        "--default-background-color=00000000", "--virtual-time-budget=6000", f"--window-size={w},{h}",
                        f"--screenshot={out}", (HERE / "art.html").as_uri() + "#" + name], check=True, capture_output=True)
        print(name, out.stat().st_size // 1024, "KB")
