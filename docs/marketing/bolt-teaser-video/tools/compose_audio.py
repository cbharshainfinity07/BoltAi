r"""Original music + sound effects for the Bolt teaser, made from scratch with numpy (no samples, no downloads).

    python tools/compose_audio.py            (run from the project folder)

Writes assets/audio/bolt-music.wav and assets/audio/bolt-sfx.wav (44.1 kHz stereo, 15 s).
Grid: 100 BPM, one beat = 0.6 s, eighth = 0.3 s, so the drop (3.0 s), the iris hit (9.6 s) and the end card
(12.0 s) all land exactly on the beat. Sound effects are placed on the video's own event times.
Chords (C major): intro Am-F, then C | G | Am | F from the drop, end card on a bright Cmaj9.
"""
import os
import numpy as np
from scipy.signal import butter, sosfilt, sawtooth, fftconvolve

SR = 44100
DUR = 15.0
N = int(SR * DUR)
rng = np.random.default_rng(7)          # seeded: same file every run
BEAT, EIGHTH, SIX = 0.6, 0.3, 0.15


def t_(d): return np.arange(int(d * SR)) / SR
def hz(m): return 440.0 * 2 ** ((m - 69) / 12)
def env_exp(d, k): return np.exp(-t_(d) * k)


def filt(x, kind, f):
    f = np.clip(np.atleast_1d(np.asarray(f, float)), 20, SR / 2 - 100)
    wn = float(f[0]) / (SR / 2) if kind != "band" else [float(f[0]) / (SR / 2), float(f[1]) / (SR / 2)]
    sos = butter(2, wn, btype=kind, output="sos")
    return sosfilt(sos, x)


class Bus:
    def __init__(self): self.L = np.zeros(N + SR * 3); self.R = np.zeros(N + SR * 3)
    def add(self, x, at, gain=1.0, pan=0.0):
        i = int(at * SR)
        if i >= N: return
        x = x[: len(self.L) - i] * gain
        self.L[i:i + len(x)] += x * np.sqrt(0.5 * (1 - pan))
        self.R[i:i + len(x)] += x * np.sqrt(0.5 * (1 + pan))


# ---------------------------------------------------------------- instruments
def kick():
    t = t_(0.45)
    f = 45 + 110 * np.exp(-t * 38)
    body = np.sin(2 * np.pi * np.cumsum(f) / SR) * np.exp(-t * 7.5)
    click = filt(rng.standard_normal(len(t)), "high", 3000) * np.exp(-t * 300) * 0.3
    return np.tanh((body + click) * 1.6)


def clap():
    t = t_(0.35)
    n = filt(rng.standard_normal(len(t)), "band", [900, 4200])
    e = np.zeros(len(t))
    for d in (0.0, 0.011, 0.022):
        i = int(d * SR); e[i:] += np.exp(-(t[: len(t) - i]) * (40 if d < 0.02 else 14))
    return n * e * 0.8


def hat(open_=False):
    d = 0.22 if open_ else 0.05
    t = t_(d)
    return filt(rng.standard_normal(len(t)), "high", 7500) * np.exp(-t * (14 if open_ else 90)) * 0.5


def supersaw(m, d, voices=5, spread=0.18):
    t = t_(d)
    out = np.zeros(len(t))
    for v in range(voices):
        det = (v - (voices - 1) / 2) * spread / voices
        out += sawtooth(2 * np.pi * hz(m + det) * t + rng.uniform(0, 6.28))
    return out / voices


def pluck(m, d=0.35, bright=4000):
    t = t_(d)
    x = sawtooth(2 * np.pi * hz(m) * t) * 0.6 + np.sin(2 * np.pi * hz(m + 12) * t) * 0.4
    sos = butter(2, bright / (SR / 2), output="sos")
    return sosfilt(sos, x) * np.exp(-t * 9)


def stab(notes, d=0.28):
    t = t_(d)
    x = sum(supersaw(n, d) for n in notes) / len(notes)
    x = filt(x, "low", 5200)
    a = np.minimum(1, t / 0.004) * np.exp(-t * 7)
    return x * a


def pad(notes, d, cutoff=2600):
    t = t_(d)
    x = sum(supersaw(n, d, 7, 0.25) for n in notes) / len(notes)
    x = filt(x, "low", cutoff)
    a = np.minimum(1, t / 0.25) * np.minimum(1, (d - t) / 0.6)
    return x * a


def bass_note(m, d):
    t = t_(d)
    x = sawtooth(2 * np.pi * hz(m) * t) * 0.7 + np.sin(2 * np.pi * hz(m) * t) * 0.6
    x = filt(x, "low", 650)
    return np.tanh(x * 1.4) * np.minimum(1, t / 0.005) * np.minimum(1, (d - t) / 0.02)


def riser(d, f0=300, f1=6000):
    t = t_(d)
    n = rng.standard_normal(len(t))
    out = np.zeros(len(t)); seg = 2048
    for i in range(0, len(t), seg):
        f = f0 * (f1 / f0) ** (i / len(t))
        out[i:i + seg] = filt(n[i:i + seg], "band", [f * 0.7, min(f * 1.4, 19000)])
    tone = np.sin(2 * np.pi * np.cumsum(200 * (8 ** (t / d))) / SR) * 0.25
    return (out + tone) * (t / d) ** 2


def impact(d=1.8):
    t = t_(d)
    sub = np.sin(2 * np.pi * np.cumsum(40 + 60 * np.exp(-t * 18)) / SR) * np.exp(-t * 2.6)
    crash = filt(rng.standard_normal(len(t)), "high", 3500) * np.exp(-t * 2.2) * 0.45
    return np.tanh(sub * 1.5) + crash


def whoosh(d=0.35, up=True):
    t = t_(d)
    n = rng.standard_normal(len(t))
    out = np.zeros(len(t)); seg = 512
    for i in range(0, len(t), seg):
        p = i / len(t); p = p if up else 1 - p
        f = 400 * (12 ** p)
        out[i:i + seg] = filt(n[i:i + seg], "band", [f * 0.6, min(f * 1.6, 19000)])
    return out * np.sin(np.pi * t / d) ** 2 * 0.9


def pop(f0=900, f1=280, d=0.09):
    t = t_(d)
    f = f1 + (f0 - f1) * np.exp(-t * 60)
    return np.sin(2 * np.pi * np.cumsum(f) / SR) * np.exp(-t * 40)


def swish(d=0.22):                       # island morph: a quick filtered "fwip" + a soft blip
    w = whoosh(d, True) * 0.8
    b = np.concatenate([np.zeros(int(0.12 * SR)), pop(1400, 700, 0.08) * 0.5])
    out = np.zeros(max(len(w), len(b))); out[:len(w)] += w; out[:len(b)] += b
    return out


def tick(f=2600): return pop(f, f * 0.7, 0.03) * 0.6


def sparkle(d=0.6):
    out = np.zeros(int(d * SR))
    for k in range(9):
        p = pop(2000 + k * 300, 1800 + k * 300, 0.05) * (1 - k / 10)
        i = int(k * 0.045 * SR); out[i:i + len(p)] += p
    return out


def reverb(x, secs=1.4, mix=0.25):
    ir_t = t_(secs)
    irL = rng.standard_normal(len(ir_t)) * np.exp(-ir_t * 4.5)
    irR = rng.standard_normal(len(ir_t)) * np.exp(-ir_t * 4.5)
    irL[:200] = 0; irR[:200] = 0
    wl = fftconvolve(x, irL)[: len(x)]; wr = fftconvolve(x, irR)[: len(x)]
    s = np.max(np.abs(wl)) + 1e-9
    return wl / s * mix * np.max(np.abs(x)), wr / s * mix * np.max(np.abs(x))


# ---------------------------------------------------------------- music
C, G, A, F = 48, 43, 45, 41          # bass roots
CH = {"C": [60, 64, 67, 71], "G": [59, 62, 67, 69], "Am": [57, 60, 64, 67], "F": [57, 60, 65, 69],
      "Cmaj9": [60, 64, 67, 71, 74]}
music = Bus(); send = Bus()

# intro 0-3.0: plucked arpeggio over Am then F, filter opening, riser into the drop
arp = [0, 7, 12, 16, 12, 7]
for k in range(20):
    t0 = k * SIX
    chord = CH["Am"] if t0 < 1.2 else CH["F"]
    m = chord[0] + arp[k % len(arp)] - 12 + 12
    p = pluck(m, 0.3, 1500 + 3500 * t0 / 3.0)
    music.add(p, t0, 0.32 * (0.5 + t0 / 6), pan=0.35 if k % 2 else -0.35)
    send.add(p, t0, 0.2)
for t0 in (0.0, 1.2):                      # soft heartbeat kicks
    music.add(kick(), t0, 0.45)
music.add(kick(), 1.8, 0.5); music.add(kick(), 2.1, 0.5); music.add(kick(), 2.4, 0.6); music.add(kick(), 2.7, 0.6)
music.add(riser(1.5), 1.5, 0.45)
music.add(pad(CH["F"], 1.6, 1400), 1.4, 0.18)
music.add(impact(1.6), 3.0, 0.6)           # the drop: the island comes alive

# main groove 3.0-12.0 (C | G | Am | F, two bars each of 2.4 s)
prog = [("C", C), ("G", G), ("Am", A), ("F", F)]
start, end = 3.0, 12.0
sc = np.ones(N + SR * 3)                   # sidechain envelope (ducks bass/stabs on each kick)
t = start
step = 0
while t < end - 1e-6:
    bar = int((t - start) / 2.4)
    name, root = prog[bar % 4]
    beat_i = int(round((t - start) / BEAT))
    # drums on the beat grid
    if step % 2 == 0:
        music.add(kick(), t, 0.95)
        i = int(t * SR); dk = int(0.22 * SR)
        sc[i:i + dk] = np.minimum(sc[i:i + dk], 0.25 + 0.75 * (np.arange(dk) / dk) ** 0.6)
        if beat_i % 2 == 1:
            music.add(clap(), t, 0.7); send.add(clap(), t, 0.5)
    if step % 8 == 5:                      # syncopated ghost kick
        music.add(kick(), t, 0.55)
    # hats every 16th, open hat on the off-beat 8th
    for s in range(2):
        th = t + s * SIX
        if th < end: music.add(hat(open_=(s == 1 and step % 2 == 1)), th, 0.35 if s == 0 else 0.45, pan=0.25)
    # bass: 8th notes, octave jump on the "and"
    bn = bass_note(root + (12 if step % 4 == 3 else 0), EIGHTH * 0.92)
    music.add(bn, t, 0.55)
    # chord stabs on a syncopated pattern
    if step % 8 in (0, 3, 6):
        s_ = stab(CH[name]); music.add(s_, t, 0.32, pan=-0.2); send.add(s_, t, 0.35)
    t = round(t + EIGHTH, 6); step += 1

# lead hook (bright pluck melody) over bars 2-6
melody = [(0, 72), (0.3, 76), (0.6, 79), (0.9, 76), (1.2, 74), (1.5, 72), (1.8, 74), (2.1, 79)]
for bar0 in (4.2, 6.6, 9.6):
    for dt, m in melody:
        p = pluck(m + (0 if bar0 < 9 else -3), 0.28, 6000)
        music.add(p, bar0 + dt, 0.22, pan=0.3); send.add(p, bar0 + dt, 0.3)

# build into the iris hit 9.6: snare roll + riser
for k in range(8):
    tr = 8.4 + k * SIX * (1 if k < 4 else 0.5) + (0 if k < 4 else 0.3)
    music.add(clap(), tr, 0.25 + k * 0.06)
music.add(riser(1.2, 500, 9000), 8.4, 0.4)
music.add(impact(1.6), 9.6, 0.55)
# build into the end card 12.0
music.add(riser(0.9, 400, 8000), 11.1, 0.5)

# end card 12.0-15.0: big hit, bright pad, half-time kick, tail
music.add(impact(2.4), 12.0, 0.9)
pd = pad(CH["Cmaj9"], 3.0, 3800); music.add(pd, 12.0, 0.4); send.add(pd, 12.0, 0.3)
music.add(bass_note(36, 1.4), 12.0, 0.6)
for k, tt in enumerate((12.0, 12.6, 13.2)):
    music.add(kick(), tt, 0.7 - k * 0.15)
for k, m in enumerate([72, 76, 79, 84]):
    p = pluck(m, 0.5, 7000); music.add(p, 12.3 + k * 0.15, 0.22); send.add(p, 12.3 + k * 0.15, 0.4)

# sidechain on the music bus (not on the end-card pad)
duck = sc.copy(); duck[int(12.0 * SR):] = 1.0
music.L *= duck; music.R *= duck

# ---------------------------------------------------------------- sound effects (video event times)
fx = Bus(); fsend = Bus()
def F_(x, at, g, pan=0.0, wet=0.25): fx.add(x, at, g, pan); fsend.add(x, at, g * wet)

F_(pop(700, 260), 0.25, 0.5); F_(pop(800, 300), 0.9, 0.5)          # dot bounces
F_(whoosh(0.4, True), 1.25, 0.55); F_(sparkle(), 1.33, 0.35, wet=0.5)  # dot stretches into the island, shapes burst
F_(whoosh(0.3, True), 2.3, 0.5, pan=-0.2)                           # title whips up
F_(pop(1100, 500), 3.22, 0.45)                                      # album art springs in
for tt, pan in ((3.35, -0.4), (5.05, 0.4), (6.6, -0.4), (8.2, 0.4)): # chips
    F_(pop(1500, 900, 0.07), tt, 0.35, pan)
for tt in (4.75, 6.35, 7.95):                                       # island morphs
    F_(swish(), tt - 0.05, 0.6)
F_(tick(2200), 5.55, 0.6); F_(tick(2200), 6.05, 0.6)                # timer digits
F_(pop(600, 1200, 0.12), 6.5, 0.4)                                  # orb appears
for k in range(5): F_(tick(1800 + k * 150), 6.75 + k * 0.1, 0.4)    # spoken words land
F_(pop(500, 900, 0.14), 8.08, 0.5)                                  # avatar
for k in range(3): F_(pop(700 + k * 120, 1100 + k * 120, 0.1), 8.2 + k * 0.12, 0.4, pan=(-0.3, 0.3, 0)[k])  # bubbles
F_(whoosh(0.45, True), 9.15, 0.6)                                   # iris opens
for k in range(4): F_(pop(1200 + k * 160, 500, 0.08), 9.92 + k * 0.09, 0.45, pan=(-0.4, 0.4, -0.4, 0.4)[k])  # tiles
F_(whoosh(0.35, True), 11.5, 0.55)                                  # tiles fly out
F_(whoosh(0.4, False), 12.05, 0.5); F_(pop(260, 90, 0.2), 12.42, 0.7)  # island drops and lands
for k in range(5): F_(tick(1400 + k * 200), 12.32 + k * 0.08, 0.45)   # letters land
F_(pop(900, 1800, 0.12), 12.9, 0.5); F_(sparkle(0.5), 12.95, 0.3, wet=0.6)  # Coming soon


# ---------------------------------------------------------------- duck under the voiceover (tools/make_voice.py)
def voice_duck(depth_db):
    import json
    p = "assets/audio/bolt-voice-lines.json"
    g = np.ones(len(music.L))
    if not os.path.exists(p):
        return g
    low = 10 ** (-depth_db / 20)
    for ln in json.load(open(p, encoding="utf-8")):
        a, b = int((ln["start"] - 0.08) * SR), int((ln["end"] + 0.05) * SR)
        att, rel = int(0.08 * SR), int(0.25 * SR)
        g[a:b] = np.minimum(g[a:b], low)
        g[a - att:a] = np.minimum(g[a - att:a], np.linspace(1, low, att))      # dip just before the word
        g[b:b + rel] = np.minimum(g[b:b + rel], np.linspace(low, 1, rel))      # and recover after it
    return g


vd = voice_duck(9.0)
music.L *= vd; music.R *= vd; send.L *= vd; send.R *= vd
fd = voice_duck(4.0)
fx.L *= fd; fx.R *= fd; fsend.L *= fd; fsend.R *= fd

# ---------------------------------------------------------------- mixdown
def finish(bus, sbus, target_peak):
    wl, wr = reverb(sbus.L + sbus.R, 1.6, 0.6)
    L = bus.L + wl; R = bus.R + wr
    L, R = L[:N], R[:N]
    fade = np.ones(N); nf = int(1.2 * SR); fade[-nf:] = np.linspace(1, 0, nf) ** 1.5
    L *= fade; R *= fade
    L = np.tanh(L * 1.2); R = np.tanh(R * 1.2)
    pk = max(np.max(np.abs(L)), np.max(np.abs(R)))
    return np.stack([L, R], 1) / pk * target_peak


def write(path, x):
    import wave
    os.makedirs(os.path.dirname(path), exist_ok=True)
    pcm = (np.clip(x, -1, 1) * 32767).astype("<i2")
    with wave.open(path, "wb") as w:
        w.setnchannels(2); w.setsampwidth(2); w.setframerate(SR); w.writeframes(pcm.tobytes())


m = finish(music, send, 0.89)
s = finish(fx, fsend, 0.7)
write("assets/audio/bolt-music.wav", m)
write("assets/audio/bolt-sfx.wav", s)
rms = lambda x: 20 * np.log10(np.sqrt(np.mean(x ** 2)) + 1e-12)
print(f"music: peak {20*np.log10(np.max(np.abs(m))):.1f} dBFS, rms {rms(m):.1f} dBFS | sfx: rms {rms(s):.1f} dBFS")
