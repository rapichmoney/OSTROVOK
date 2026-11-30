"""Retain acoustic anchors and explicitly label interpolation between them."""
import math
import re
from alignment import normalized

WORD_POLICY = "partial-anchors-v2"


def spans(line):
    return [(match, len(line["text"][:match.start()].encode("utf-16-le")) // 2,
             len(match.group().encode("utf-16-le")) // 2)
            for match in re.finditer(r"\S+", line["text"])]


def accepted_words(line, output, offset=0, minimum_confidence=0):
    tokens = [(token,start,length) for token,start,length in spans(line) if normalized(token.group())]
    raw = [word for word in output.get("words", []) if normalized(str(word.get("word","")))]
    # A changed token count can move repeated words to another occurrence.
    if len(raw) != len(tokens):
        return []
    candidates = []
    for (token, start, length), word in zip(tokens, raw):
        try:
            a, b = float(word["start"]) + offset, float(word["end"]) + offset
            confidence = float(word.get("probability", 1))
            if (not normalized(token.group()) or normalized(token.group()) != normalized(word["word"])
                    or not math.isfinite(a + b + confidence) or confidence < minimum_confidence
                    or not .015 <= b-a <= 4 or a < line["start"]-.15 or b > line["end"]+.15):
                continue
            candidates.append({"seconds": round(a, 3), "endSeconds": round(b, 3), "start": start, "length": length})
        except (KeyError, ValueError, TypeError, OverflowError):
            continue
    # Keep the largest compatible set, so an early outlier cannot poison later words.
    chains = []
    for i, word in enumerate(candidates):
        prefix = max((chains[j] for j in range(i) if candidates[j]["endSeconds"] <= word["seconds"]), key=len, default=[])
        chains.append(prefix + [i])
    chosen = max(chains, key=len, default=[])
    return [candidates[i] for i in chosen]


def missing_words(line, words):
    present = {word["start"] for word in words if not word.get("estimated", False)}
    return sum(bool(normalized(token.group())) and start not in present for token, start, _ in spans(line))


def merge_retry(line, anchors, retry):
    """Never move accepted anchors; retry may only fill compatible holes."""
    if not anchors:
        return retry
    known = {word["start"]: word for word in anchors}
    overlaps = [abs(word["seconds"]-known[word["start"]]["seconds"]) for word in retry if word["start"] in known]
    # Different context sometimes chooses another repetition of the phrase.
    if not overlaps or max(overlaps) > .2:
        return anchors
    candidates = list(anchors)
    for word in retry:
        if word["start"] in known:
            continue
        before = max((w["endSeconds"] for w in anchors if w["start"] < word["start"]), default=line["start"]-.15)
        after = min((w["seconds"] for w in anchors if w["start"] > word["start"]), default=line["end"]+.15)
        if before <= word["seconds"] < word["endSeconds"] <= after:
            candidates.append(word)
    candidates.sort(key=lambda word: word["start"])
    # Retry output itself is monotone; original anchors bracket each insertion.
    return candidates


def retry_gap(line, anchors):
    """A missing run is bounded by fixed words, not a guess of its syllable times."""
    tokens = spans(line)
    known = {word["start"]:word for word in anchors}
    for i,(token,start,_) in enumerate(tokens):
        if start in known or not normalized(token.group()):continue
        last=i+1
        while last<len(tokens) and tokens[last][1] not in known:last+=1
        a=max((word["endSeconds"] for word in anchors if word["start"]<start),default=line["start"])
        b=min((word["seconds"] for word in anchors if word["start"]>start),default=line["end"])
        if b-a < .1:continue
        end=tokens[last-1][0].end()
        return {"start":a,"end":b,"text":line["text"][token.start():end]},start
    return None


def weight(text):
    vowels = sum(c.casefold() in "аеёиоуыэюяaeiouy" for c in text)
    letters = sum(c.isalnum() for c in text)
    return max(.45, vowels + min(letters, 10)*.12)


def interpolate(line, anchors):
    if not anchors:
        return []  # A line with no acoustic evidence keeps the existing client fallback.
    tokens = [(token, start, length) for token, start, length in spans(line) if normalized(token.group())]
    known = {word["start"]: word for word in anchors}
    result = []
    i = 0
    while i < len(tokens):
        if tokens[i][1] in known:
            result.append(known[tokens[i][1]]); i += 1
            continue
        first = i
        while i < len(tokens) and tokens[i][1] not in known:
            i += 1
        a = result[-1]["endSeconds"] if result else float(line["start"])
        b = known[tokens[i][1]]["seconds"] if i < len(tokens) else float(line["end"])
        weights = [weight(token.group()) for token, _, _ in tokens[first:i]]
        # Do not invent room by moving an anchor or producing zero-length words.
        if b-a < .02*len(weights):
            continue
        total, cursor = sum(weights), a
        slack = b-a-.02*len(weights)
        for (token, start, length), amount in zip(tokens[first:i], weights):
            finish = cursor + .02 + slack*amount/total
            result.append({"seconds": round(cursor, 3), "endSeconds": round(finish, 3), "start": start, "length": length, "estimated": True})
            cursor = finish
    return result


def statistics(lines):
    words = [word for line in lines for word in line.get("words", [])]
    return {"modelWords": sum(not w.get("estimated", False) for w in words),
            "estimatedWords": sum(w.get("estimated", False) for w in words),
            "unmeasuredWords": sum(missing_words(line, line.get("words", [])) for line in lines),
            "missingWords": sum(missing_words(line, [{**word,"estimated":False} for word in line.get("words", [])]) for line in lines)}
