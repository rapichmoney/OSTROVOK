"""Collect paired CPU timings on a prepare_evaluation corpus, with local models."""
import argparse
import hashlib
import json
import time
from pathlib import Path

from alignment import Aligner, configure_threads
from evaluate_alignment import decode, reference_rows
from word_policy import spans


def collect(folder, base, tiny, limit):
    configure_threads()
    import stable_whisper
    models = {}
    for name, snapshot in (("base", base), ("tiny", tiny)):
        if not (snapshot / "model.bin").is_file():
            raise FileNotFoundError(snapshot)
        engine = Aligner.__new__(Aligner)
        engine.model = stable_whisper.load_faster_whisper(
            str(snapshot), device="cpu", compute_type="int8", cpu_threads=2, num_workers=1)
        models[name] = engine
    rows = []
    for track in json.loads((folder / "corpus.json").read_text(encoding="utf-8-sig"))["tracks"]:
        path = folder / track["audio"]
        if hashlib.sha256(path.read_bytes()).hexdigest() != track["sha256"]:
            raise ValueError("audio digest mismatch")
        audio = decode(path)
        for i, (line, gold) in enumerate(reference_rows(track, limit)):
            left = max(0, line["start"] - .25)
            samples = audio[int(left*16000):int((line["end"]+.25)*16000)]
            offsets = [start for _, start, _ in spans(line)]
            if len(offsets) != len(gold):
                raise ValueError("word boundaries differ")
            row = dict(key=track["sha256"][:12], lang=track["language"], i=i, line=line,
                       offsets=offsets, ref=[w["start"] for w in gold])
            for name in (("tiny", "base") if i % 2 else ("base", "tiny")):
                start = time.perf_counter()
                result = models[name].align(samples, [line], left, track["language"])
                row[name+"Time"] = time.perf_counter() - start
                row[name+"Raw"] = result[0]["words"] if result else []
            rows.append(row)
    return rows


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    for key in ("corpus", "base", "tiny", "output"):
        parser.add_argument("--"+key, required=True, type=Path)
    parser.add_argument("--lines", type=int, default=6)
    args = parser.parse_args()
    data = collect(args.corpus, args.base, args.tiny, args.lines)
    args.output.write_text(json.dumps(data, allow_nan=False), encoding="utf-8")
