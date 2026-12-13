"""Replay paired first-pass measurements. No service access or cache writes."""
import argparse
import json
import math
from collections import defaultdict
from pathlib import Path

from evaluate_alignment import score
from word_policy import interpolate, merge_retry, spans
from alignment import normalized


def choose(line, primary, fallback):
    # A fallback must not erase a better partial result. Incompatible
    # repetitions are rejected by merge_retry before any interpolation.
    merged = merge_retry(line, fallback, primary)
    options = (interpolate(line, anchors) for anchors in (merged, fallback, primary))
    return max(options, key=lambda words: (len(words), sum(not w.get("estimated") for w in words)))


def predict(row, mode):
    line = row["line"]
    count = sum(bool(normalized(t.group())) for t, _, _ in spans(line))
    if mode == "base":
        return interpolate(line, row["baseRaw"]), row["baseTime"]
    tiny = row["tinyRaw"]
    if len(tiny) == count:
        return interpolate(line, tiny), row["tinyTime"]
    cost = row["tinyTime"] + row["baseTime"]
    if mode == "retry":
        return interpolate(line, row["baseRaw"]), cost
    return choose(line, tiny, row["baseRaw"]), cost


def metrics(rows, mode):
    refs, predictions, direct = [], [], []
    seconds = 0
    for row in rows:
        words, cost = predict(row, mode)
        seconds += cost
        lookup = {w["start"]: w for w in words}
        refs.extend(row["ref"])
        for offset in row["offsets"]:
            word = lookup.get(offset, {})
            predictions.append(word.get("seconds"))
            direct.append(None if word.get("estimated") else word.get("seconds"))
    mixed = score(refs, predictions)
    raw = score(refs, direct)
    return dict(words=len(refs), direct=raw["matched"], directHits=round(raw["within100ms"]*len(refs)),
                estimated=mixed["matched"]-raw["matched"], missing=len(refs)-mixed["matched"],
                hits=round(mixed["within100ms"]*len(refs)), maeMs=mixed["maeMs"],
                p90Ms=mixed["p90Ms"], replaySeconds=round(seconds, 4))


def compare(rows):
    groups = defaultdict(list)
    seen = set()
    for r in rows:
        identity = r["key"], r["i"]
        offsets = [start for _, start, _ in spans(r["line"])]
        if (identity in seen or not offsets or offsets != r["offsets"] or
                len(offsets) != len(r["ref"]) or not all(map(math.isfinite, r["ref"]))):
            raise ValueError("invalid or duplicate reference row")
        for model in ("tiny", "base"):
            duration = r[model+"Time"]
            if not math.isfinite(duration) or duration < 0:
                raise ValueError("invalid inference duration")
        seen.add(identity)
        groups[r["key"]].append(r)
    if not groups:
        raise ValueError("empty evaluation")
    def summary(items):
        return {k: metrics(items, k) for k in ("base", "retry", "candidate")}
    tracks = {key: summary(items) for key, items in groups.items()}
    return dict(total=summary(rows), tracks=tracks,
                regressions=[k for k, v in tracks.items() if v["candidate"]["hits"] < v["base"]["hits"]])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("inputs", nargs="+", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    rows = [r for f in args.inputs for r in json.loads(f.read_text(encoding="utf-8-sig"))]
    result = compare(rows)
    args.output.write_text(json.dumps(result, indent=2, allow_nan=False), encoding="utf-8")
    print(json.dumps(result["total"]))
