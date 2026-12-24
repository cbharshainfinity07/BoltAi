"""Hush as one ONNX file for agent/clean.py, and a check that both give the same sound (.github/workflows/hush-model.yml).

    python export.py <Hush folder> <out.onnx> <folder of .flac>
"""
import json, sys, time
from pathlib import Path

import numpy as np
import onnx, soundfile, torch

hush, out, sounds = map(Path, sys.argv[1:4])
sys.path[:0] = [str(hush), str(hush / "scripts"), str(Path(__file__).resolve().parents[2] / "agent")]
from infer_single import DfNetSE, enhance, get_config
from clean import Cleaner
from libdf import DF

c = get_config()
m = DfNetSE(c)
s = torch.load(hush / "deployment/models/model_best.ckpt", map_location="cpu", weights_only=True)
s = s.get("state_dict", s)
try:
    m.model.load_state_dict(s)
except RuntimeError:
    m.load_state_dict(s)
m.eval()
net = m.model


class One(torch.nn.Module):
    """DfNet.forward without what ONNX has no word for (unfold, writing into a slice) and without the training extras."""
    def __init__(self):
        super().__init__()
        self.n = net

    def forward(self, spec, bands, low):
        n, k = self.n, c.nb_df
        e0, e1, e2, e3, emb, c0, _ = n.enc(bands, low.squeeze(1).permute(0, 3, 1, 2))
        high = n.mask(spec, n.erb_dec(emb, e3, e2, e1, e0))[..., k:, :]
        w = n.df_out_transform(n.df_dec(emb, c0))                                   # [B, order, T, F, 2]
        x = torch.nn.functional.pad(spec[:, 0, :, :k], (0, 0, 0, 0, c.df_order - 1, 0))
        t = spec.shape[2]
        x = torch.stack([x[:, i: i + t] for i in range(c.df_order)], 1)
        re = (x[..., 0] * w[..., 0] - x[..., 1] * w[..., 1]).sum(1)
        im = (x[..., 1] * w[..., 0] + x[..., 0] * w[..., 1]).sum(1)
        return torch.cat([torch.stack([re, im], -1)[:, None], high], -2)


t = 300
torch.onnx.export(One().eval(), (torch.randn(1, 1, t, 161, 2), torch.randn(1, 1, t, c.nb_erb), torch.randn(1, 1, t, c.nb_df, 2)), str(out),
                  input_names=["spec", "bands", "low"], output_names=["clean"], opset_version=17, dynamo=False,
                  dynamic_axes={k: {2: "t"} for k in ("spec", "bands", "low", "clean")})
p = onnx.load(str(out))
p.metadata_props.add(key="widths", value=json.dumps([int(w) for w in DF(sr=16000, fft_size=320, hop_size=160, nb_bands=c.nb_erb, min_nb_erb_freqs=c.min_nb_freqs).erb_widths()]))
onnx.save(p, str(out))
assert not net.training
print("MB", round(out.stat().st_size / 1e6, 2))
mine, worst, spent, secs = Cleaner(out), 999.0, 0.0, 0.0
for f in sorted(sounds.rglob("*.flac"))[:40]:
    a = soundfile.read(f, dtype="float32")[0]
    was = enhance(m, torch.from_numpy(a)[None])[0].numpy()
    t0 = time.perf_counter()
    now = mine.only_voice(a)
    spent, secs = spent + time.perf_counter() - t0, secs + len(a) / 16000
    n = min(len(was), len(now)) - 320
    worst = min(worst, 10 * np.log10(np.sum(was[:n] ** 2) / (np.sum((was[:n] - now[:n]) ** 2) + 1e-20)))
print(f"least alike of {secs:.0f} s of sound: the difference is {worst:.1f} dB below the sound; {spent / secs * 1000:.1f} ms per second of sound")
assert worst > 40
