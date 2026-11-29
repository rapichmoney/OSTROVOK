"""Music acquisition happens on the server, with its own authorized account."""
import io
import json
import re
from pathlib import Path
from alignment import Aligner, normalized, validated_line


class SourceUnavailable(Exception):
    pass


def parse_lrc(content, duration):
    lines = []
    for raw in content.splitlines():
        stamps = re.findall(r"\[(\d+):(\d+(?:\.\d+)?)\]", raw)
        text = re.sub(r"\[[^\]]*\]", "", raw).strip()
        if not text:
            continue
        for minutes, seconds in stamps:
            start = int(minutes) * 60 + float(seconds)
            if 0 <= start < duration:
                lines.append({"start": start, "text": text})
    lines.sort(key=lambda line: line["start"])
    for i, line in enumerate(lines):
        line["end"] = lines[i+1]["start"] if i+1 < len(lines) else duration
    return [line for line in lines if line["end"] > line["start"]]


class YandexSource:
    def __init__(self, root, progress=lambda phase: None):
        self.root = Path(root)
        self.progress=progress

    @property
    def authorized(self):
        return (self.root / "data/yandex-auth.json").is_file()

    def fetch(self, requested):
        if not self.authorized:
            raise SourceUnavailable("yandex-login-required")
        import av
        import numpy as np
        from yandex_music import Client
        from yandex_music.exceptions import NotFoundError
        auth = json.loads((self.root / "data/yandex-auth.json").read_text(encoding="utf-8"))
        self.progress("account")
        client = Client(auth["access_token"]).init(timeout=15)
        self.progress("metadata")
        candidates = client.tracks(requested["id"],timeout=15)
        if len(candidates) != 1:
            raise SourceUnavailable("track-not-found")
        track = candidates[0]
        duration = track.duration_ms / 1000
        if abs(duration - requested["duration"]) > .75 or str(track.real_id or track.id).split(":")[0] != requested["id"]:
            raise SourceUnavailable("different-recording")
        self.progress("lyrics")
        try:
            lyric=track.get_lyrics(format_="LRC",timeout=15)
            lyric_content=client.request.retrieve(lyric.download_url,timeout=15).decode("utf-8") if lyric else ""
        except NotFoundError:
            lyric_content=""
        lines = parse_lrc(lyric_content, duration)
        plain = ""
        if not lines:
            lyric=track.get_lyrics(format_="TEXT",timeout=15)
            plain=client.request.retrieve(lyric.download_url,timeout=15).decode("utf-8").strip() if lyric else ""
            if not plain:
                raise SourceUnavailable("lyrics-unavailable")
        self.progress("audio")
        infos = track.get_download_info(timeout=15)
        options = sorted((item for item in infos if item.codec == "mp3" and not item.preview), key=lambda item: item.bitrate_in_kbps)
        if not options:
            raise SourceUnavailable("full-recording-unavailable")
        audio = track.download_bytes(codec="mp3", bitrate_in_kbps=options[0].bitrate_in_kbps, timeout=30)
        if len(audio) > 40_000_000:
            raise SourceUnavailable("audio-size-limit")
        self.progress("decode")
        frames = []
        with av.open(io.BytesIO(audio)) as container:
            resampler = av.AudioResampler(format="s16", layout="mono", rate=16000)
            for frame in container.decode(audio=0):
                for converted in resampler.resample(frame):
                    frames.append(converted.to_ndarray().reshape(-1))
                    if sum(len(part) for part in frames) > 16000 * 900:
                        raise SourceUnavailable("duration-limit")
            for converted in resampler.resample(None):
                frames.append(converted.to_ndarray().reshape(-1))
        samples = np.concatenate(frames).astype(np.float32) / 32768
        if abs(len(samples)/16000 - duration) > 1.0:
            raise SourceUnavailable("incomplete-recording")
        text = " ".join(line["text"] for line in lines) if lines else plain
        language = "ru" if len(re.findall(r"[а-яё]", text, re.I)) > len(re.findall(r"[a-z]", text, re.I)) else "en"
        return samples, lines, plain, language


class TrackProcessor:
    def __init__(self, root, progress=lambda phase: None):
        self.root = Path(root)
        self.progress=progress
        self.source = YandexSource(root,progress)
        self.aligner = None

    def resolve(self, track, publish=lambda result: None):
        samples, lines, plain, language = self.source.fetch(track)
        self.progress("model")
        if self.aligner is None:
            self.aligner = Aligner(self.root / "models")
        if lines:
            # Keep working memory bounded: align complete source lines in windows of at most 30 seconds.
            output = []
            accepted = {}
            for index, line in enumerate(lines):
                self.progress("align")
                start, end = max(0, line["start"]-.25), min(len(samples)/16000, line["end"]+.25)
                if end-start > 30:
                    continue
                aligned = self.aligner.align(samples[int(start*16000):int(end*16000)], [line], start, language)
                output.extend(aligned)
                if aligned:
                    accepted[index] = aligned[0]
                if output and (index + 1) % 2 == 0:
                    publish({"lines": [accepted.get(i, {**source, "words": []}) for i, source in enumerate(lines)], "coverage": len(output)/len(lines), "language": language})
            if output:
                # Keep the entire source grid, including lines whose words were rejected.
                output = [accepted.get(i, {**source, "words": []}) for i, source in enumerate(lines)]
        else:
            result = self.aligner.model.align(samples, plain, language=language, original_split=True, verbose=None, suppress_silence=False)
            output = []
            for segment in result.to_dict()["segments"]:
                line = {"start": segment["start"], "end": segment["end"], "text": segment["text"].strip()}
                words = validated_line(line, segment, 0)
                if words:
                    output.append({**line, "words": words})
        if not output:
            raise SourceUnavailable("alignment-not-accepted")
        return {"lines": output, "coverage": len(accepted)/len(lines) if lines else None, "language": language}
