"""Second-pass onset refinement for three aligned views of one lyric row."""
from math import isfinite

from alignment import normalized
from word_policy import interpolate, spans


def refine_onsets(line, primary, secondary, phones, *, fill_only=False):
    """Inputs must describe the same recording, row and tokenization.

    Keep original ends unless the following onset moves earlier. Only direct
    model marks vote. With two sources, require agreement to fill a gap.
    """
    tokens = [(start, size) for token, start, size in spans(line) if normalized(token.group())]
    if len(phones) != len(tokens):
        return primary
    first, other = [{(w["start"], w["length"]): w for w in words
                     if not w.get("estimated")} for words in (primary, secondary)]
    if any(not (isfinite(w["seconds"]) and isfinite(w["endSeconds"]) and
                line["start"] - .15 <= w["seconds"] < w["endSeconds"] <= line["end"] + .15)
           for w in other.values()):
        return primary
    selected = []
    for key, phone in zip(tokens, phones):
        a, b = first.get(key), other.get(key)
        valid = (isinstance(phone, (int, float)) and isfinite(phone)
                 and line["start"] - .15 <= phone <= line["end"] + .15)
        if a is not None:
            word = dict(a)
            if b and valid and not fill_only:
                median = sorted([a["seconds"], b["seconds"], phone])[1]
                if .015 <= a["endSeconds"] - median <= 4:
                    word["seconds"] = round(median, 3)
        elif b and valid and abs(b["seconds"] - phone) <= .1:
            word = dict(b)
        else:
            continue
        selected.append(word)
    for left, right in zip(selected, selected[1:]):
        if fill_only and left["endSeconds"] > right["seconds"]:
            return primary
        left["endSeconds"] = min(left["endSeconds"], right["seconds"])
        if left["endSeconds"] - left["seconds"] < .015:
            return primary
    if fill_only and len(selected) == len(first):
        return primary
    refined = interpolate(line, selected)
    if not {w["start"] for w in primary}.issubset({w["start"] for w in refined}):
        return primary
    return refined
