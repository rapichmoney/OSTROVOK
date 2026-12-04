"""Align known lyric lines against 16 kHz PCM, preserving the original text."""
import hashlib
import json
import math
import re
import unicodedata

MODEL_REVISION = "whisper-base-ct2-stable-ts-2.19.1-v2"
_threads_configured = False


def configure_threads():
    global _threads_configured
    if _threads_configured:return
    import torch
    torch.set_num_threads(2)
    if torch.get_num_interop_threads()!=1:
        try:torch.set_num_interop_threads(1)
        except RuntimeError as error:
            if "cannot set number of interop threads" not in str(error):raise
    _threads_configured=True


def canonical(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, separators=(",", ":"))


def edition_key(track, lines):
    if not isinstance(track, dict) or not isinstance(lines, list) or not 1 <= len(lines) <= 500:
        raise ValueError("invalid track or lines")
    duration = float(track["duration"])
    if not math.isfinite(duration) or not 1 <= duration <= 1800:
        raise ValueError("invalid duration")
    identity = {k: str(track.get(k, "")).strip()[:300] for k in ("provider", "id", "title", "artist")}
    if not identity["title"] or not identity["artist"]:
        raise ValueError("track title and artist required")
    identity["duration"] = round(duration, 2)
    if 'source' in track:identity['source']=track['source']
    for line in lines:
        start, end = float(line["start"]), float(line["end"])
        if not math.isfinite(start + end) or not 0 <= start < end <= duration + .5 or not isinstance(line["text"], str) or not 0 < len(line["text"]) <= 1000:
            raise ValueError("invalid line")
    return hashlib.sha256(canonical([MODEL_REVISION, identity, lines]).encode()).hexdigest()


def normalized(text):
    return "".join(c for c in unicodedata.normalize("NFKC", text).casefold() if c.isalnum())


def validated_line(line, output, offset):
    """Reject missing, reordered, zero-length or out-of-segment words."""
    words = output.get("words", [])
    tokens = list(re.finditer(r"\S+", line["text"]))
    if len(words) != len(tokens):
        return None
    result, previous = [], float(line["start"]) - .15
    for token, word in zip(tokens, words):
        start, end = float(word["start"]) + offset, float(word["end"]) + offset
        if normalized(token.group()) != normalized(word["word"]) or not math.isfinite(start + end) or start < previous - .02 or not .025 <= end - start <= 4 or start < line["start"] - .15 or end > line["end"] + .15:
            return None
        previous = end
        # .NET indexes UTF-16 code units rather than Python Unicode scalars.
        char_start = len(line["text"][:token.start()].encode("utf-16-le")) // 2
        char_length = len(token.group().encode("utf-16-le")) // 2
        result.append({"seconds": round(start, 3), "endSeconds": round(end, 3), "start": char_start, "length": char_length})
    return result


class Aligner:
    def __init__(self, model_folder, engine="ct2"):
        import torch
        import stable_whisper
        configure_threads()
        if engine=="ct2":
            from model_cache import cached_snapshot
            cached=cached_snapshot(model_folder/'ct2','Systran/faster-whisper-base',('config.json','tokenizer.json'),('model.bin',),required_any=(('vocabulary.json','vocabulary.txt'),))
            self.model=stable_whisper.load_faster_whisper(cached or "base",device="cpu",compute_type="int8",cpu_threads=2,num_workers=1,download_root=str(model_folder/"ct2"))
        else:
            self.model = stable_whisper.load_model("base", device="cpu", dq=True, download_root=str(model_folder))

    def align(self, samples, lines, offset, language):
        segments = [{"start": float(line["start"]) - offset, "end": float(line["end"]) - offset, "text": line["text"]} for line in lines]
        result = self.model.align_words(samples, segments, language, verbose=None, suppress_silence=False, regroup=False)
        aligned = result.to_dict()["segments"]
        if len(aligned) != len(lines):
            raise ValueError("alignment changed line count")
        output = []
        for line, segment in zip(lines, aligned):
            from word_policy import accepted_words
            words = accepted_words(line, segment, offset)
            if words:
                output.append({**line, "words": words})
        return output
