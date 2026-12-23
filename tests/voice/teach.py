r"""Teaches Whisper small.en to follow the person who said "Hey Bolt" while other people talk (LoRA, on a normal processor).

    python -I tests/voice/teach.py learn <sounds> <out> <seed> <minutes> <learning rate>
    python -I tests/voice/teach.py join <sounds> <out> <learned.pt> [<learned.pt> ...]      the average of several, as one model

Sounds: teach_speech.py. Other people and noise are mixed in while learning. .github/workflows/teach.yml runs it on GitHub's free PCs.
One voice in ten (computer voices and readers) is never learned from, only used to check. The hard voice test's voices, sentences
and background talk are not in here at all.
"""
import json, math, random, re, sys, time, zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "agent"), str(ROOT / "tests/voice")]
import numpy as np
import soundfile
import torch
from torch import nn

BASE, RANK, SCALE, SR = "openai/whisper-small.en", 16, 2.0, 16000
ASKS = "Hey Bolt, what time is it? Set a timer for 5 minutes. Open Spotify. Close the tab. Go to my YouTube profile. Volume up."


class Lora(nn.Module):
    """A frozen layer plus a small one that learns."""
    def __init__(self, old):
        super().__init__()
        self.old = old
        self.a = nn.Parameter(torch.randn(RANK, old.in_features) / math.sqrt(old.in_features))
        self.b = nn.Parameter(torch.zeros(old.out_features, RANK))

    def forward(self, x):
        return self.old(x) + (x @ self.a.T) @ self.b.T * SCALE


def add_lora(model):
    model.requires_grad_(False)
    found = [(n, m) for n, m in model.named_modules() if isinstance(m, nn.Linear) and re.search(r"(q_proj|v_proj|fc1|fc2)$", n)]
    layers = {}
    for name, old in found:
        parent, _, last = name.rpartition(".")
        layers[name] = Lora(old)
        setattr(model.get_submodule(parent), last, layers[name])
    return layers


def load():
    from transformers import WhisperForConditionalGeneration
    return WhisperForConditionalGeneration.from_pretrained(BASE, torch_dtype=torch.float32, attn_implementation="sdpa")


def encode(model, mel):
    """The encoder on a short window too: 10 s learns three times as fast as Whisper's 30 s."""
    e = model.model.encoder
    x = nn.functional.gelu(e.conv2(nn.functional.gelu(e.conv1(mel)))).permute(0, 2, 1)
    x = x + e.embed_positions.weight[: x.shape[1]]
    for layer in e.layers:
        x = layer(x, attention_mask=None, layer_head_mask=None)
        x = x[0] if isinstance(x, tuple) else x
    return e.layer_norm(x)


# ---------------------------------------------------------------- sounds
class Sounds:
    def __init__(self, folder):
        self.folder, rows = {}, []
        for j in Path(folder).rglob("*.json"):
            for r in json.loads(j.read_text(encoding="utf-8")):
                self.folder[r["f"]] = j.parent
                rows.append(r)
        rows.sort(key=lambda r: r["f"])
        new = lambda r: zlib.crc32(r["who"].encode()) % 10 == 0            # this voice is only for checking
        ask = [r for r in rows if r["who"].startswith("piper")]
        read = [r for r in rows if r["who"].startswith("libri")]
        self.ask, self.ask_new = [r for r in ask if not new(r)], [r for r in ask if new(r)]
        self.read = [r for r in read if r["text"] and not new(r)]
        self.talk, self.talk_new = [r for r in read if not r["text"] and not new(r)], [r for r in read if not r["text"] and new(r)]
        print({k: len(getattr(self, k)) for k in ("ask", "ask_new", "read", "talk", "talk_new")}, flush=True)

    def get(self, r):
        a, sr = soundfile.read(self.folder[r["f"]] / r["f"], dtype="float32")
        assert sr == SR
        return a


def echo(a, g):
    from scipy.signal import fftconvolve
    rt, t = g.uniform(.15, .8), np.arange(int(.7 * SR)) / SR
    tail = g.normal(0, 1, len(t)) * 10 ** (-3 * t / rt)
    tail[: int(g.uniform(.001, .008) * SR)] = 0
    tail *= math.sqrt(10 ** (-g.uniform(-3, 10) / 10) / np.sum(tail ** 2))
    tail[0] = 1
    return fftconvolve(a, tail)[: len(a)]


def hum(n, g):
    f = np.fft.rfft(g.normal(0, 1, n))
    a = np.fft.irfft(f / (np.arange(len(f)) + 30.0) ** g.uniform(0, 1), n)
    return a * (1 + g.uniform(0, .6) * np.sin(2 * np.pi * g.uniform(.1, 2) * np.arange(n) / SR))


def scene(a, talk, g, people, snr, noise=None, room=False):
    """The request with other people (each an own voice, starting anywhere) and noise, as loud as microphones get it."""
    before, after = int(g.uniform(0, .8) * SR), int(g.uniform(.2, 2) * SR)
    a = np.concatenate([np.zeros(before), a, np.zeros(after)])[: 30 * SR]
    voice = a[np.abs(a) > .05 * np.abs(a).max()].std()
    if room:
        a = echo(a, g)
    rest = np.zeros(len(a))
    for t in talk[:people]:
        t = np.resize(t, len(a) + SR)
        t = np.roll(t, g.integers(len(t)))[: len(a)]
        if g.random() < .3:                                                   # somebody who starts or stops halfway
            k = g.integers(len(t)); t = t.copy(); t[:k] *= (g.random() < .5); t[k:] *= (g.random() < .7)
        rest += (echo(t, g) if g.random() < .5 else t) / (t.std() + 1e-3) * g.uniform(.4, 1)
    if people and rest.std() > 1e-6:
        a = a + rest / rest.std() * voice / 10 ** (snr / 20)
    if noise is not None:
        h = hum(len(a), g)
        a = a + h / h.std() * voice / 10 ** (noise / 20)
    return (a / (np.abs(a).max() + 1e-9) * 10 ** g.uniform(-2, -.1) + g.normal(0, .0004, len(a))).astype(np.float32)


def write_all(whisper, sounds, prompt):
    """What a model writes, with Bolt's own code (two_minds.py)."""
    from two_minds import Whisper
    w, out = Whisper(whisper), []
    for x in sounds:
        w.listen(x, prompt)
        out.append((w.write() or [""])[0])
    return out


def to_bolt(model, layers, out):
    """The layers melted into the model, in the small format Bolt uses."""
    import copy, shutil
    from ctranslate2.converters import TransformersConverter
    from huggingface_hub import hf_hub_download
    from transformers import WhisperTokenizerFast, WhisperFeatureExtractor
    plain, tmp = load(), out.parent / "plain"
    with torch.no_grad():
        for n, l in layers.items():
            plain.get_submodule(n).weight += (l.b @ l.a) * SCALE
    plain.save_pretrained(tmp)
    WhisperTokenizerFast.from_pretrained(BASE).save_pretrained(tmp)
    WhisperFeatureExtractor.from_pretrained(BASE).save_pretrained(tmp)
    TransformersConverter(str(tmp), copy_files=["tokenizer.json", "preprocessor_config.json"]).convert(str(out), quantization="int8", force=True)
    shutil.rmtree(tmp)


def check(sounds, models):
    import types
    sys.modules["sounddevice"] = types.ModuleType("sounddevice")               # GitHub's PCs have no sound card, and nothing is played
    from faster_whisper import WhisperModel
    from run_voice_tests import heard_score
    from bolt_agent import without_wake
    r, tests = random.Random(1), {}
    pick = r.sample(sounds.ask_new, 90)
    for name, n, people, snr, noise, room in (("quiet", 60, 0, 0, None, False), ("noise 5 dB", 60, 0, 0, 5, False), ("people 5 dB", 90, 3, 5, None, False),
                                              ("one person 0 dB", 90, 1, 0, None, False), ("far, people 8 dB", 60, 3, 8, None, True)):
        tests[name] = [(x["text"], scene(sounds.get(x), [sounds.get(t) for t in r.sample(sounds.talk_new, 3)], np.random.default_rng(100 + i), people, snr, noise, room)) for i, x in enumerate(pick[:n])]
    out = {}
    for label, path in models.items():
        w = WhisperModel(str(path), device="cpu", compute_type="int8", cpu_threads=4)
        for name, some in tests.items():
            got = write_all(w, [a for _, a in some], ASKS)
            ok = [heard_score(without_wake(t), without_wake(g)) >= .85 for (t, _), g in zip(some, got)]
            out[f"{label} | {name}"] = [sum(ok), len(ok)]
            print(f"CHECK {label:9s} {name:18s} {sum(ok)}/{len(ok)}", [g for g, k in zip(got, ok) if not k][:3], flush=True)
    return out


# ---------------------------------------------------------------- learning
def learn(folder, out, seed, minutes, rate):
    from transformers import WhisperFeatureExtractor, WhisperTokenizerFast
    out.mkdir(parents=True, exist_ok=True)
    torch.manual_seed(seed); torch.set_num_threads(4)
    r, g, s = random.Random(seed), np.random.default_rng(seed), Sounds(folder)
    mels, tk = WhisperFeatureExtractor.from_pretrained(BASE), WhisperTokenizerFast.from_pretrained(BASE)
    model = load()
    # ordinary reading, in Whisper's own way of writing, so that it doesn't forget everything else
    from two_minds import same
    to_bolt(model, {}, out / "before")
    from faster_whisper import WhisperModel
    old, some = WhisperModel(str(out / "before"), device="cpu", compute_type="int8", cpu_threads=4), r.sample(s.read, 30 if minutes < 10 else 350)
    read = [(x, t) for x, t in zip(some, write_all(old, [s.get(x) for x in some], ASKS)) if __import__("difflib").SequenceMatcher(None, same(t).split(), same(x["text"]).split()).ratio() > .9]
    del old
    print(f"{len(read)} of {len(some)} read sentences used", flush=True)
    from second_guess import places
    layers, cities = add_lora(model), places()
    learned = [p for l in layers.values() for p in (l.a, l.b)]
    torch.manual_seed(12345)                                                  # the same start for all, so that they can be averaged
    with torch.no_grad():
        for l in layers.values(): l.a.copy_(torch.randn_like(l.a) / math.sqrt(l.a.shape[1]))
    torch.manual_seed(seed)
    opt = torch.optim.AdamW(learned, lr=rate, weight_decay=.01)
    sot, notime, prev, eot = (tk.convert_tokens_to_ids(t) for t in ("<|startoftranscript|>", "<|notimestamps|>", "<|startofprev|>", "<|endoftext|>"))
    ids = lambda t: tk.encode(" " + t.strip(), add_special_tokens=False)

    def example(full):
        while True:
            if r.random() < .15:
                x, text = r.choice(read); people, snr = r.choice([0, 0, 1, 2]), g.uniform(8, 20)
            else:
                x = r.choice(s.ask); text = x["text"]; people, snr = r.choice([0, 0, 1, 1, 2, 3, 3]), g.uniform(-1, 14)
            a = s.get(x)
            if full or len(a) < 8.5 * SR: break
        a = scene(a, [s.get(t) for t in r.sample(s.talk, 3)], g, people, snr, g.uniform(0, 20) if r.random() < .3 else None, r.random() < .35)
        a = a[: (30 if full else 10) * SR]
        k = r.random()
        prompt = [] if k < .15 else [prev, *ids(ASKS + (f" What's the weather in {r.choice(cities)}?" if k < .6 else ""))]
        return mels(a, sampling_rate=SR, return_tensors="np").input_features[0][:, : 3000 if full else 1000], [*prompt, sot, notime], [*ids(text), eot]

    t0, step, losses, stop = time.time(), 0, [], minutes * 60
    while (past := (time.time() - t0) / stop) < 1:
        full = step % 5 == 4
        batch = [example(full) for _ in range(3 if full else 8)]
        size = max(len(p) + len(y) for _, p, y in batch) - 1
        inp, lab = torch.full((len(batch), size), eot), torch.full((len(batch), size), -100)
        for i, (_, p, y) in enumerate(batch):
            whole = p + y
            inp[i, : len(whole) - 1] = torch.tensor(whole[:-1])
            lab[i, len(p) - 1: len(whole) - 1] = torch.tensor(y)
        for q in opt.param_groups: q["lr"] = rate * min(1, (step + 1) / 40) * (.5 + .5 * math.cos(math.pi * past))
        e = encode(model, torch.from_numpy(np.stack([m for m, _, _ in batch])))
        logits = model.proj_out(model.model.decoder(input_ids=inp, encoder_hidden_states=e).last_hidden_state)
        loss = nn.functional.cross_entropy(logits.flatten(0, 1), lab.flatten())
        opt.zero_grad(); loss.backward()
        nn.utils.clip_grad_norm_(learned, 1.0)
        opt.step()
        losses.append(loss.item()); step += 1
        if step in (1, 5) or step % 25 == 0:
            print(f"step {step}, {(time.time() - t0) / 60:.0f} min, loss {np.mean(losses[-25:]):.3f}", flush=True)
    torch.save({n: (l.a.data, l.b.data) for n, l in layers.items()}, out / "learned.pt")
    to_bolt(model, layers, out / "after")
    result = check(s, {"before": out / "before", "after": out / "after"})
    (out / "check.json").write_text(json.dumps({"steps": step, "loss": losses, "check": result}), encoding="utf-8")


def join(folder, out, files):
    out.mkdir(parents=True, exist_ok=True)
    parts = [torch.load(f, weights_only=True) for f in files]
    model = load()
    to_bolt(model, {}, out / "before")
    class Mean: pass
    layers = {}
    for n in parts[0]:
        l = Mean(); l.b, l.a = sum((p[n][1] @ p[n][0]) for p in parts) / len(parts), None
        layers[n] = l
    for l in layers.values(): l.a = torch.eye(l.b.shape[1])
    to_bolt(model, layers, out / "after")
    (out / "check.json").write_text(json.dumps(check(Sounds(folder), {"before": out / "before", "joined": out / "after"})), encoding="utf-8")


if __name__ == "__main__":
    what, folder, out = sys.argv[1], sys.argv[2], Path(sys.argv[3])
    learn(folder, out, int(sys.argv[4]), float(sys.argv[5]), float(sys.argv[6])) if what == "learn" else join(folder, out, sys.argv[4:])
