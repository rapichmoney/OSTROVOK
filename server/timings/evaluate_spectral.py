"""Evaluate acoustic corrections on paired model exports and independent references."""
import argparse
import hashlib
import json
import time
from pathlib import Path

import numpy as np

from alignment import normalized
from evaluate_alignment import decode
from onset_consensus import refine_onsets
from spectral_onsets import correct, envelope, features, score_inside, train_excluding
from word_policy import interpolate, spans


def prepare(audio, row, phone):
    line = row["line"]
    tokens = spans(line)
    offsets = row["offsets"]
    if ([pos for _, pos, _ in tokens] != offsets or len(phone) != len(offsets)
            or len(row["ref"]) != len(offsets)):
        raise ValueError("inconsistent word boundaries")
    direct = [v for (token, _, _), v in zip(tokens, phone) if normalized(token.group())]
    passes = [interpolate(line, row[k+"Raw"]) for k in ("base", "tiny")]
    words = refine_onsets(line, passes[0], row["tinyRaw"], direct)
    by_offset = [{w["start"]: w["seconds"] for w in ws} for ws in passes]
    start = max(0, line["start"] - .4)
    env = envelope(audio[int(start*16000):int((line["end"]+.4)*16000)])
    vectors = []
    for j, w in enumerate(words):
        i = offsets.index(w["start"])
        votes = [lookup.get(w["start"]) for lookup in by_offset] + [phone[i]]
        vectors.append(features(env, w["seconds"]-start,
                                 [None if v is None else v-start for v in votes],
                                 w["endSeconds"]-w["seconds"],
                                 w["seconds"]-words[j-1]["seconds"] if j else 0))
    return words, np.asarray(vectors)


def evaluate(corpora, pairs, phones, split, checkpoint=lambda: None):
    cases, training = [], []
    elapsed = 0.
    by_key = {}
    seen = set()
    for r in pairs:
        identity = r["key"], r["i"]
        if identity in seen:
            raise ValueError("duplicate recording and line")
        seen.add(identity)
        by_key.setdefault(r["key"], []).append(r)
    for folder in corpora:
        for track in json.loads((folder/"corpus.json").read_text("utf8"))["tracks"]:
            key = track["sha256"][:12]
            if key not in by_key:
                continue
            checkpoint()
            path = folder / track["audio"]
            if hashlib.sha256(path.read_bytes()).hexdigest() != track["sha256"]:
                raise ValueError("audio digest mismatch")
            audio = decode(path)
            for row in by_key.pop(key):
                before = time.perf_counter()
                words, x = prepare(audio, row, phones[key, row["i"]])
                elapsed += time.perf_counter()-before
                if row["i"] >= split:
                    cases.append((row, words, x))
                    continue
                for j, w in enumerate(words):
                    i = row["offsets"].index(w["start"])
                    if i and not w.get("estimated"):
                        training.append((key, x[j], row["ref"][i]-w["seconds"]))
    if by_key:
        raise ValueError("missing recording")
    weights = {k: train_excluding(training, k) for k in {r["key"] for r, _, _ in cases}}
    before, after = [], []
    for row, words, x in cases:
        for output, marks in ((before, words), (after, correct(words, x @ weights[row["key"]]) if words else [])):
            lookup = {w["start"]: w["seconds"] for w in marks}
            output.append((row["ref"], [lookup.get(pos) for pos in row["offsets"]]))
    return dict(lines=len(cases), recordings=len(weights), preparationSeconds=elapsed,
                original=score_inside(before), corrected=score_inside(after))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    for key in ("corpora", "pairs", "phones"):
        parser.add_argument("--"+key, nargs="+", required=True, type=Path)
    parser.add_argument("--split", type=int, default=12)
    args = parser.parse_args()
    def read(paths):
        return [r for f in paths for r in json.loads(f.read_text("utf-8-sig"))]
    votes = {(r["key"], r["i"]): r["values"] for r in read(args.phones) if r["kind"] == "mix"}
    print(json.dumps(evaluate(args.corpora, read(args.pairs), votes, args.split)))
