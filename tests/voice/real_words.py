"""Real people saying "hey", "bolt" and words that sound like them, out of the Multilingual Spoken Words Corpus (MLCommons, CC BY 4.0, cut from
Mozilla Common Voice). The ear learned "Hey Bolt" from computer voices only, and that shows with a real voice (2026-12-26, docs/DEVLOG.md).

    python -I tests/voice/real_words.py <out> <part> <of>             the word collection
    python -I tests/voice/real_words.py <out> <part> <of> books       "bolt" (also out of "bolts", "bolted", "thunderbolt") and "hey" from audiobooks:
                                                                      LibriSpeech with the place of every sound (CC BY 4.0, gilkeyio/librispeech-alignments)

Reads its share of the 115 English archives as they come in (nothing is kept but the words below) and writes one .flac per word, a second for each
time somebody said it, with the speakers next to it.
"""
import csv
import io
import json
import sys
import tarfile
import urllib.request
from collections import Counter
from pathlib import Path

import numpy as np
import soundfile
from scipy.signal import resample_poly

URL = "https://huggingface.co/datasets/MLCommons/ml_spoken_words/resolve/main/data/"
FILES = [f"opus/en/{s}/audio/{i}.tar.gz" for s, n in (("train", 88), ("dev", 12), ("test", 12)) for i in range(n)]
CALL = {"hey", "hay", "bolt"}                                    # all of them
NEAR = set("""bolts bolted bolton bold bowl boat boats both ball bald built belt build bottle bought boulder boss bob bill bull bell
    hold cold told old gold sold volt volts colt jolt salt fault vault coal goal robot about but butt bit bet bat boot
    they day say okay stay hate hail hell hello high hi here head hair happy heavy they're wait way play may a""".split())
MOST = 40                                                        # of each of the others, from each archive


def archive(path):
    return tarfile.open(fileobj=urllib.request.urlopen(URL + path, timeout=120), mode="r|gz")


def speakers() -> dict:
    who = {}
    for m in (t := archive("splits/en/splits.tar.gz")):
        if m.isfile() and m.name.endswith(".csv"):
            for row in csv.reader(line.decode("utf-8") for line in t.extractfile(m)):
                if len(row) >= 5 and "/" in row[-5]:             # link, word, valid, speaker, gender (one file has the set in front)
                    link = row[-5].replace("/", "_")
                    if link.split("_common")[0] in CALL | NEAR:
                        who[link.rsplit(".", 1)[0]] = (row[-2], row[-1])
    return who


def books(out, part, of):
    import re

    import pyarrow.parquet as pq
    from teach_more import Far
    site = "https://huggingface.co/datasets/gilkeyio/librispeech-alignments/resolve/main/data/"
    files = [f"{s}-{i:05d}-of-{n:05d}.parquet" for s, n in (("train_clean_100", 14), ("train_clean_360", 49), ("train_other_500", 66)) for i in range(n)]
    sounds, rows, full = {}, {}, lambda p: re.sub(r"\d", "", p)
    for f in files[part::of]:
        try:
            q, n = pq.ParquetFile(io.BufferedReader(Far(site + f), 1 << 20)), Counter()
            for k in range(q.num_row_groups):
                said = q.read_row_group(k, columns=["transcript"]).column(0).to_pylist()
                hits = [i for i, t in enumerate(said) if re.search(r"\b(hey|hay|\w*bolt(s|ed)?)\b", t.lower())]
                if not hits:
                    continue
                for r in q.read_row_group(k, columns=["id", "audio", "words", "phonemes", "sex"]).take(hits).to_pylist():
                    a, sr = soundfile.read(io.BytesIO(r["audio"]["bytes"]), dtype="float32")
                    for w in r["words"]:
                        name = w["word"].lower()
                        if not re.fullmatch(r"hey|hay|\w*bolt(s|ed)?", name):
                            continue
                        p = [x for x in r["phonemes"] if x["start"] >= w["start"] - .005 and x["end"] <= w["end"] + .005]
                        if "bolt" in name:                       # only B OW L T of it
                            at = [i for i in range(len(p) - 3) if [full(x["phoneme"]) for x in p[i:i + 4]] == ["B", "OW", "L", "T"]]
                            if not at:
                                continue
                            p, name = p[at[0]:at[0] + 4], "bolt"
                        if not p:
                            continue
                        x = a[max(0, int((p[0]["start"] - .015) * sr)): int((p[-1]["end"] + .03) * sr)][:15000]
                        if len(x) < 1600:
                            continue
                        x = x * np.minimum(1, np.minimum(np.arange(len(x)), np.arange(len(x))[::-1]) / 160)
                        lead = (16000 - len(x)) // 2
                        sounds.setdefault(name, []).append(np.pad(x, (lead, 16000 - len(x) - lead)))
                        rows.setdefault(name, []).append([f"libri{r['id'].split('-')[0]}", str(r["sex"])])
                        n[w["word"].lower()] += 1
            print(f, dict(n), flush=True)
        except Exception as e:
            print(f, "failed:", type(e).__name__, e, flush=True)
        for word in sounds:
            soundfile.write(out / f"{word}-b{part}.flac", (np.clip(np.concatenate(sounds[word]), -1, 1) * 32767).astype(np.int16), 16000)
        (out / f"words-b{part}.json").write_text(json.dumps(rows), encoding="utf-8")


def main():
    out, part, of = Path(sys.argv[1]), int(sys.argv[2]), int(sys.argv[3])
    out.mkdir(parents=True, exist_ok=True)
    if sys.argv[4:] == ["books"]:
        sys.path.insert(0, str(Path(__file__).parent))
        return books(out, part, of)
    who = speakers()
    print(len(who), "times one of the words, by", len({w for w, _ in who.values()}), "people", flush=True)
    sounds, rows = {}, {}
    for f in FILES[part::of]:
        for go in range(3):                                      # a download that breaks off starts again
            try:
                new, seen = [], Counter()
                for m in (t := archive(f)):
                    name = m.name.rsplit("/", 1)[-1]
                    word = name.split("_common")[0]
                    if word in CALL or word in NEAR and seen[word] < MOST:
                        x, sr = soundfile.read(io.BytesIO(t.extractfile(m).read()), dtype="float32", always_2d=True)
                        x = resample_poly(x.mean(1), 16000, sr)[:16000]
                        seen[word] += 1
                        new.append((word, name.rsplit(".", 1)[0], np.pad(x, (0, 16000 - len(x)))))
                break
            except Exception as e:
                print(f, "again:", type(e).__name__, e, flush=True)
        else:
            continue
        for word, name, x in new:
            sounds.setdefault(word, []).append(np.clip(x, -1, 1))
            speaker, gender = who.get(name, (name, ""))
            rows.setdefault(word, []).append([speaker[:16], gender])          # Common Voice's own random letters for a person
        print(f, {w: n for w, n in seen.items() if w in CALL}, len(new), flush=True)
        for word in sounds:
            soundfile.write(out / f"{word.replace(chr(39), '')}-{part}.flac", (np.concatenate(sounds[word]) * 32767).astype(np.int16), 16000)
        (out / f"words-{part}.json").write_text(json.dumps(rows), encoding="utf-8")


main()
