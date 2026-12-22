"""Offline acoustic evidence for the timing cache. No audio or ASR transcript on disk."""
import hashlib
import itertools
import json
import re
from pathlib import Path
from urllib.parse import urlencode
from urllib.request import Request, urlopen

from provider import normalized, parse_lrc, rejected_lyrics
from vocal_score import decide

MODEL_FILES = {
    "model.int8.onnx": "784d77aaa7a0899a247e72c71d667792087ee4dec985db1f57961767a5f6014f",
    "tokens.txt": "142de7570b3de5b3035ce111a89c228e80e6085273731d944093ddf24fa539cd",
}


class Voice:
    def __init__(self, root):
        import onnxruntime as ort
        import torch
        import torchaudio
        self.root = Path(root)
        folder = self.root / "models/giga-v3"
        for name, digest in MODEL_FILES.items():
            with (folder / name).open("rb") as f:
                if hashlib.file_digest(f, "sha256").hexdigest() != digest:
                    raise ValueError("model digest")
        torch.set_num_threads(1)
        options = ort.SessionOptions()
        options.intra_op_num_threads = 1
        self.session = ort.InferenceSession(str(folder / "model.int8.onnx"), options, providers=["CPUExecutionProvider"])
        self.tokens = [s.rsplit(" ", 1)[0] for s in (folder / "tokens.txt").read_text(encoding="utf-8").splitlines()]
        self.mel = torchaudio.transforms.MelSpectrogram(sample_rate=16000, n_fft=320, hop_length=160, n_mels=64, center=False)
        self.other = None

    def recognize(self, samples):
        import numpy as np
        import torch
        features = self.mel(torch.from_numpy(samples)).clamp(1e-9, 1e9).log().numpy()[None]
        output = self.session.run(None, {"features":features, "feature_lengths":np.array([features.shape[-1]], dtype=np.int64)})[0][0]
        return "".join(self.tokens[k] for k, _ in itertools.groupby(output.argmax(-1)) if k != 256).replace("▁", " ")

    def multilingual(self, samples, language):
        if self.other is None:
            from faster_whisper import WhisperModel
            path = next((self.root / "models/ct2").rglob("model.bin")).parent
            self.other = WhisperModel(str(path), device="cpu", compute_type="int8", cpu_threads=1)
        segments, _ = self.other.transcribe(samples, language=language if language in ("en","de","it","ja","uk") else None,
                                            beam_size=1, condition_on_previous_text=False)
        return " ".join(s.text for s in segments)


def excerpts(duration, rows):
    # Include absolute positions even when source LRC starts too early.
    starts = [float(r["start"]) for r in rows if r.get("text","").strip()]
    if not starts:
        return []
    chosen = []
    for pos in (min(22, duration*.2), min(42, duration*.45), starts[len(starts)*2//3], starts[0], duration*.75):
        pos = max(0, min(pos, duration-16))
        if all(abs(pos-other)>=16 for other in chosen):
            chosen.append(pos)
    return chosen[:4]


def alternatives(track):
    from provider import normalized
    query = urlencode({"artist_name":track["artist"],"track_name":track["title"]})
    req = Request("https://lrclib.net/api/search?"+query, headers={"User-Agent":"OSTROVOK (word timing service)"})
    with urlopen(req, timeout=7) as stream:
        records = json.loads(stream.read(1_000_001))
    for record in records[:60]:
        if not isinstance(record,dict) or record.get("instrumental"):
            continue
        if normalized(str(record.get("artistName"))) != normalized(track["artist"]):
            continue
        if normalized(str(record.get("trackName")).removesuffix(" [NR]")) != normalized(track["title"]):
            continue
        length = record.get("duration")
        if not isinstance(length,(int,float)) or not abs(length-track["duration"])<=1.5:
            continue
        synced = record.get("syncedLyrics")
        if not isinstance(synced,str) or len(synced)>60000:
            continue
        rows = parse_lrc(synced,track["duration"])
        if 2 <= len(rows) <= 500 and not rejected_lyrics(words(rows)):
            yield record["id"],rows


def words(rows):
    return " ".join(row["text"] for row in rows)


def assess(voice, samples, result, checkpoint, candidates=alternatives):
    track, rows = result["track"], result["lines"]
    lang = result.get("language")
    times = excerpts(len(samples)/16000, rows)
    windows = []
    texts = [words(rows)]
    versions = [(None,rows)]
    other = lang != "ru" and len(re.findall("[а-яё]", texts[0].lower())) < len(texts[0])*.25
    for start in times:
        checkpoint()
        chunk = samples[int(16000*start):int(16000*start)+256000]
        if len(chunk)<16000:
            continue
        transcript = voice.recognize(chunk)
        if other:
            checkpoint()
            transcript = voice.multilingual(chunk,lang)
        windows.append(transcript)
        if len(windows)>=2 and decide(windows,texts)["status"]=="match":
            break
    outcome = decide(windows,texts)
    if outcome["status"]!="match" and len(set(re.findall(r"[^\W\d_]{3,}", " ".join(windows).lower())))>=10 and not track.get("source"):
        checkpoint()
        seen = {normalized(texts[0])}
        for ident, lines in candidates(track):
            text = words(lines)
            if normalized(text) not in seen:
                versions.append((ident,lines))
                seen.add(normalized(text))
                texts.append(text)
            if len(texts)>=6:
                break
        outcome = decide(windows,texts)
    idx = outcome["index"]
    ident,selected = versions[idx]
    # Require independent support in at least two non-overlapping time windows,
    # including agreement with the proposed edition's local line times.
    support = 0
    for start, window in zip(times,windows):
        nearby = words([l for l in selected if start-4<=l["start"]<=start+19])
        evidence = decide([window],[nearby])
        if evidence["status"]=="match":
            support+=1
    if outcome["status"]=="replace" and (support<2 or outcome["scores"][0]>.25 or outcome["evidence"]<16):
        outcome["status"]="uncertain"
    outcome.update(engine="giga-v3+whisper" if other else "giga-v3", windows=len(windows),support=support,edition=ident)
    return outcome,selected
