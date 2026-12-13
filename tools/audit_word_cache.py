"""Read-only coverage report. Never print lyrics, names, IDs or file paths."""
import argparse
from collections import Counter
import json
import math
from pathlib import Path


def seconds(value):
    if type(value) not in (int, float) or not math.isfinite(value) or value < 0:
        raise ValueError
    return value


def inspect_entry(entry):
    lines = entry["Lines"]
    if not isinstance(lines, list):
        raise ValueError
    totals = Counter(files=1, complete=int(entry.get("ServerWordsComplete") is True))
    for line in lines:
        if not any(char.isalnum() for char in line["Text"]):
            continue
        totals["lines"] += 1
        words = line.get("Words") or []
        if not words:
            totals["lines_without_words"] += 1
            continue
        last = -1
        for word in words:
            totals["words"] += 1
            totals["estimated"] += int(word.get("Estimated") is True)
            start = seconds(word["Seconds"])
            if start < last:
                totals["backwards"] += 1
            last = start
            end = word.get("EndSeconds")
            if end is not None and seconds(end) <= start:
                totals["nonpositive_intervals"] += 1
    if totals["lines_without_words"]:
        totals["files_with_gaps"] += 1
        totals["complete_with_gaps"] += totals["complete"]
    return totals


def audit(folder):
    totals = Counter()
    for path in folder.glob("*.json"):
        try:
            totals.update(inspect_entry(json.loads(path.read_text(encoding="utf-8-sig"))))
        except (OSError, ValueError, TypeError, KeyError, AttributeError, OverflowError):
            totals["unreadable"] += 1
    return totals


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder", type=Path)
    args = parser.parse_args()
    if not args.folder.is_dir():
        parser.error("Cache directory unavailable")
    print(json.dumps(audit(args.folder), sort_keys=True))
