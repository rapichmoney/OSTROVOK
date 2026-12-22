"""Conservative text-to-vocal agreement scores for candidate lyric editions."""
import re
from functools import lru_cache
import unicodedata


_STOP = frozenset("и в на с а но я ты он она мы вы они это что как не да о по к из за от до для".split())


def _tokens(text):
    text = unicodedata.normalize("NFKC", str(text or "")).casefold().replace("ё", "е")
    return [word for word in re.findall(r"[^\W_]+", text, flags=re.UNICODE) if any(ch.isalpha() for ch in word)]


def _weight(word):
    if word in _STOP or len(word) < 3:
        return .2
    return 1.0 if len(word) >= 5 else .7


@lru_cache(maxsize=16384)
def _similarity(left, right):
    if left == right:
        return 1.0
    if min(len(left), len(right)) < 5:
        return 0.0
    # ASR often loses an ending or mistakes one consonant in singing.
    if left.startswith(right) or right.startswith(left):
        return .68
    if abs(len(left) - len(right)) > 1:
        return 0.0
    prior = list(range(len(right) + 1))
    for i, a in enumerate(left, 1):
        row = [i]
        for j, b in enumerate(right, 1):
            row.append(min(row[-1] + 1, prior[j] + 1, prior[j - 1] + (a != b)))
        prior = row
    distance = prior[-1]
    return .55 if distance == 1 and max(len(left), len(right)) >= 6 else 0.0


def _score(windows, candidate):
    target = _tokens(candidate)
    denominator = sum(_weight(word) for window in windows for word in window)
    if not target or denominator == 0:
        return 0.0, 0
    total = 0.0
    evidence = 0
    for observed in windows:
        if not observed:
            continue
        # Weighted LCS preserves word order. It lets unrelated speech/music be
        # skipped while preventing one repeated lyric token matching many times.
        previous = [0.0] * (len(target) + 1)
        for word in observed:
            current = [0.0]
            weight = _weight(word)
            for j, expected in enumerate(target, 1):
                matched = _similarity(word, expected)
                current.append(max(previous[j], current[-1], previous[j - 1] + weight * matched))
            previous = current
        matched_weight = previous[-1]
        total += matched_weight
        evidence += sum(1 for word in observed if _weight(word) >= .7 and any(_similarity(word, expected) for expected in target))
    return min(1.0, total / denominator), evidence


def decide(windows: list[str], texts: list[str]) -> dict:
    """Compare ASR windows against text alternatives, abstaining on weak input."""
    safe_windows = [_tokens(window) for window in windows if _tokens(window)]
    pairs = [_score(safe_windows,text) for text in texts]
    measured = [pair[0] for pair in pairs]
    score = [round(value, 4) for value in measured]
    matches = [pair[1] for pair in pairs]
    evidence = len({word for window in safe_windows for word in window if _weight(word) >= .7})
    if not texts or not safe_windows or evidence < 5:
        return {"status": "uncertain", "index": 0, "scores": score, "evidence": evidence}
    ranked = sorted(range(len(score)), key=lambda index: score[index], reverse=True)
    winner = ranked[0]
    runner_up = score[ranked[1]] if len(ranked) > 1 else 0
    margin = score[winner] - runner_up
    if winner == 0 and score[winner] >= .48 and margin >= .14 and evidence >= 8 and matches[winner] >= 7:
        status = "match"
    elif winner > 0 and score[winner] >= .52 and margin >= .16 and evidence >= 8 and matches[winner] >= 7:
        status = "replace"
    elif score[winner] < .16 and evidence >= 8:
        status = "suspect"
    else:
        status = "uncertain"
    return {"status": status, "index": winner, "scores": score, "evidence": evidence}
