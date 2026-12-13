"""Evaluate onset-only CTC calibration. Leave line starts and word ends intact."""
import math
from statistics import median


def estimate_shift(rows):
    residuals = []
    for row in rows:
        positions = dict(zip(row["offsets"][1:], row["ref"][1:], strict=True))
        for word in row["ctcRaw"]:
            if word["start"] in positions and not word.get("estimated"):
                delta = positions[word["start"]] - word["seconds"]
                if math.isfinite(delta):
                    residuals.append(delta)
    return max(-.08, min(.08, median(residuals))) if len(residuals) >= 30 else 0.


def adjust(words, shift):
    if not math.isfinite(shift) or abs(shift) > .08:
        raise ValueError("invalid CTC onset shift")
    result = []
    for word in words:
        current = dict(word)
        if word["start"] and not word.get("estimated"):
            start = round(word["seconds"] + shift, 3)
            lower = result[-1]["endSeconds"] if result else word["seconds"]
            if lower <= start <= word["endSeconds"] - .015 and word["endSeconds"] - start <= 4:
                current["seconds"] = start
        result.append(current)
    return result


def quiet_references(samples, references, rate=16000):
    """Flag suspect annotations for review only. Never filter scoring data."""
    import numpy as np
    if rate < 100 or not len(samples):
        raise ValueError("invalid input audio")
    width = rate // 100
    frames = np.asarray(samples, dtype=float)
    if frames.ndim != 1 or not np.isfinite(frames).all():
        raise ValueError("expected finite mono PCM")
    frames = np.pad(frames, (0, -len(frames) % width)).reshape(-1, width)
    energy = np.mean(frames**2, axis=1)
    reference = np.percentile(energy, 90)
    flagged = []
    for i, t in enumerate(references):
        start = int(t*rate/width)
        region = energy[start:start+12]
        if t < 0 or not len(region) or max(region) <= reference * .001:
            flagged.append(i)
    return flagged


def evaluate(training, validation):
    from spectral_onsets import score_inside
    from word_policy import interpolate
    if {r["key"] for r in training}.intersection(r["key"] for r in validation):
        raise ValueError("recording present in both splits")
    shift = estimate_shift(training)
    before, after = [], []
    for row in validation:
        words = interpolate(row["line"], row["ctcRaw"])
        for group, marks in ((before, words), (after, adjust(words, shift))):
            lookup = {w["start"]: w["seconds"] for w in marks}
            group.append((row["ref"], [lookup.get(i) for i in row["offsets"]]))
    return dict(shift=shift, original=score_inside(before), adjusted=score_inside(after))


if __name__ == "__main__":
    import argparse
    import json
    from pathlib import Path
    parser = argparse.ArgumentParser()
    parser.add_argument("training", type=Path)
    parser.add_argument("validation", type=Path)
    args = parser.parse_args()
    def read(path):
        return [r for r in json.loads(path.read_text("utf-8-sig")) if r["lang"] == "ru"]
    print(json.dumps(evaluate(read(args.training), read(args.validation)), allow_nan=False))
