"""Parakeet (NVIDIA, CC BY 4.0): a second speech to text model for PCs with enough memory. It writes text fast, and says how likely
any other text is in the same sound, so its opinion can be weighed against Whisper's (two_minds.py)."""
import re, wave
from pathlib import Path

import numpy as np

BLANK, STEPS = 1024, 5      # each step says a piece of a word (or nothing, BLANK) and how far to move on: 0 to 4 frames of 80 ms


class Parakeet:
    def __init__(self, folder: Path, threads: int, exact=True):
        """`exact`: processors without VNNI (many laptops from before about 2020) add up int8 models wrongly unless told not to.
        On some of GitHub's PCs every request came out as "Yeah." (2026-12-22)."""
        import onnx_asr, onnxruntime as ort
        o = ort.SessionOptions()
        o.intra_op_num_threads, o.inter_op_num_threads = threads, 1
        o.enable_cpu_mem_arena = False                    # else it grows from 700 to 900 MB after a long sound
        if exact:
            o.add_session_config_entry("session.x64quantprecision", "1")
        o.add_session_config_entry("session.intra_op.allow_spinning", "0")
        self.m = onnx_asr.load_model("nemo-parakeet-tdt-0.6b-v2", folder, quantization="int8", sess_options=o, providers=["CPUExecutionProvider"]).asr
        self.dec = self.m._decoder_joint
        self.words = {i: t for i, t in self.m._vocab.items()}
        self.ids = {t.replace("▁", " "): i for i, t in self.words.items()}

    def works(self) -> bool:
        """Does it understand a clear sentence on this PC? Never trusted without this."""
        with wave.open(str(Path(__file__).with_name("parakeet_check.wav"))) as w:
            pcm = np.frombuffer(w.readframes(w.getnframes()), np.int16).astype(np.float32) / 32768
        self.said = self.write(self.listen(pcm))[0][0]
        return re.sub(r"[^a-z]", "", self.said.lower()) == "createafoldercalledholidayphotosonthedesktop"

    def listen(self, pcm: np.ndarray) -> np.ndarray:
        """What the sound looks like to the model, one row for every 80 ms."""
        x = np.asarray(pcm, np.float32)[None]
        f, n = self.m._preprocessor(x, np.array([x.shape[1]], np.int64))
        e, n = self.m._encode(f, n)
        return e[0, : int(n[0])]

    def step(self, e, tokens, states):
        """For each (frame, last token, state): log chance of every next token and of every move, and the new states."""
        out, a, b = self.dec.run(["outputs", "output_states_1", "output_states_2"], {
            "encoder_outputs": e[:, :, None], "targets": np.array(tokens, np.int32)[:, None], "target_length": np.ones(len(tokens), np.int32),
            "input_states_1": states[0], "input_states_2": states[1]})
        out = out[:, 0, 0]
        return log_softmax(out[:, : BLANK + 1]), log_softmax(out[:, BLANK + 1:]), (a, b)

    def write(self, e: np.ndarray, beams=1, most=80) -> list[tuple[str, float]]:
        """The likeliest texts."""
        zero = np.zeros((2, 1, 640), np.float32)
        live, done = [(0.0, 0, (), (zero, zero), 0)], {}          # score, frame, tokens, state, tokens written at this frame
        while live:
            p, d, (a, b) = self.step(np.stack([e[t] for _, t, *_ in live]), [k[-1] if k else BLANK for _, _, k, _, _ in live],
                                     (np.concatenate([s[0] for *_, s, _ in live], 1), np.concatenate([s[1] for *_, s, _ in live], 1)))
            new = {}
            for i, (score, t, k, s, n) in enumerate(live):
                move = int(d[i].argmax())
                for j in np.argpartition(-p[i], beams)[: beams + 1] if beams > 1 else [int(p[i].argmax())]:
                    j = int(j)
                    q, blank = score + float(p[i, j] + d[i, move]), j == BLANK
                    go = max(1, move) if blank or n >= 9 else move
                    h = (q, t + go, k if blank else k + (j,), s if blank else (a[:, i:i + 1], b[:, i:i + 1]), 0 if go else n + 1)
                    if h[1] >= len(e) or len(h[2]) >= most:
                        done[h[2]] = np.logaddexp(done.get(h[2], -1e9), q)
                    else:
                        o = new.get((h[1], h[2]))
                        new[h[1], h[2]] = h if o is None or q > o[0] else o
            live = sorted(new.values(), key=lambda h: -h[0])[:beams]
            if done and live and max(done.values()) > live[0][0] + 6:
                break
        return [("".join(self.words[i] for i in k).replace("▁", " ").strip(), float(v)) for k, v in sorted(done.items(), key=lambda x: -x[1])[:beams]]

    def pieces(self, text: str) -> list[int]:
        """Text as the model's pieces of words: the pair that comes first in its list is joined first."""
        out = []
        for w in re.findall(r"\S+", text):
            p = [" ", *w]
            if len(p) > 1 and " " + p[1] in self.ids:
                p = [" " + p[1], *p[2:]]
            while len(p) > 1:
                i = min(range(len(p) - 1), key=lambda i: self.ids.get(p[i] + p[i + 1], 1e9))
                if p[i] + p[i + 1] not in self.ids:
                    break
                p[i:i + 2] = [p[i] + p[i + 1]]
            out += [self.ids.get(x, 0) for x in p]
        return out

    def likely(self, e: np.ndarray, texts: list[str]) -> list[float]:
        """Log chance of each text in the sound, over all the ways it could be spread out in time."""
        T, res = len(e), []
        for text in texts:
            k = self.pieces(text)
            U = len(k)
            out = self.dec.run(["outputs"], {
                "encoder_outputs": e.T[None], "targets": np.array([[BLANK, *k]], np.int32), "target_length": np.array([U + 1], np.int32),
                "input_states_1": np.zeros((2, 1, 640), np.float32), "input_states_2": np.zeros((2, 1, 640), np.float32)})[0][0]
            p, d = log_softmax(out[..., : BLANK + 1]), log_softmax(out[..., BLANK + 1:])
            say = p[:, np.arange(U), k][:, :, None] + d[:, :U] if U else None              # T, U, moves
            wait = p[:, :, BLANK][:, :, None] + d
            wait[:, :, 1] = np.logaddexp(wait[:, :, 0], wait[:, :, 1])                     # nothing said and no move: goes on anyway
            a = np.full((T + STEPS, U + 1), -1e9)
            a[0, 0] = 0
            for t in range(T):
                for u in range(U):                                                        # said without moving on
                    a[t, u + 1] = np.logaddexp(a[t, u + 1], a[t, u] + say[t, u, 0])
                for m in range(1, STEPS):
                    a[t + m] = np.logaddexp(a[t + m], a[t] + wait[t, :, m])
                    if U:
                        a[t + m, 1:] = np.logaddexp(a[t + m, 1:], a[t, :U] + say[t, :, m])
            res.append(float(np.logaddexp.reduce(a[T:, U])))
        return res


def log_softmax(x):
    x = x - x.max(-1, keepdims=True)
    return x - np.log(np.exp(x).sum(-1, keepdims=True))
