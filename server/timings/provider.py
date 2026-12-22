"""Music acquisition happens on the server, with its own authorized account."""
import io
import json
import re
import math
import hashlib
from urllib.parse import urlencode
from urllib.request import Request, urlopen
from urllib.error import URLError
from pathlib import Path
from alignment import Aligner, normalized, configure_threads
from word_policy import WORD_POLICY, accepted_words, missing_words, merge_retry, retry_gap, interpolate, statistics
from uncensored_source import ExternalRecording, fetch_audio as fetch_uncensored_audio, validate_source


class SourceUnavailable(Exception):
    pass


_language_identifier = None


def has_lyric_words(text):return any(character.isalnum() for character in text)


# Match the client's LyricsIntegrity exclusions by edition, never by track ID.
REJECTED_LYRICS = frozenset({
    "ddad1ca9e3f285fe58cb21ef736d83a242a99ae0d999ce0aed804c65071fc91b",
    "6c526550176f43a5cf51149b76d1d322f8669b737ba88c04aa70ddfa29130dfc",
})
REJECTED_SOURCE = "09f552d989eb5506e7c0ba1b38b6b20e150dd3157b3c832f3511a7eac8b8ce99"


def rejected_lyrics(text):
    compact = ''.join(c for c in text.lower() if c.isalnum())
    return hashlib.sha256(compact.encode()).hexdigest() in REJECTED_LYRICS


def lyric_language(text, classifier=None):
    global _language_identifier
    if classifier is None:
        if _language_identifier is None:
            from langid.langid import LanguageIdentifier, model
            from stable_whisper.whisper_compatibility import LANGUAGES
            _language_identifier = LanguageIdentifier.from_modelstring(model, norm_probs=True)
            _language_identifier.set_languages(sorted(set(_language_identifier.nb_classes) & set(LANGUAGES)))
        classifier = _language_identifier.classify
    language, confidence = classifier(text)
    if confidence < .8:
        raise SourceUnavailable("lyrics-language-uncertain")
    return language


def parse_lrc(content, duration):
    lines = []
    offset_match=re.search(r"\[offset:([+-]?\d+)\]",content,re.I)
    offset=int(offset_match[1])/1000 if offset_match else 0
    for raw in content.splitlines():
        stamps = re.findall(r"\[(\d+):(\d+(?:\.\d+)?)\]", raw)
        text = re.sub(r"\[[^\]]*\]", "", raw).strip()
        if not text:
            continue
        for minutes, seconds in stamps:
            start = max(0,int(minutes) * 60 + float(seconds)-offset)
            if 0 <= start < duration:
                lines.append({"start": start, "text": text})
    lines.sort(key=lambda line: line["start"])
    for i, line in enumerate(lines):
        line["end"] = lines[i+1]["start"] if i+1 < len(lines) else duration
    return [line for line in lines if line["end"] > line["start"]]


# The default LRCLIB hit for this recording has matching metadata but different
# vocals. Bind the audio-audited edition to the recording, not its generic title.
AUDITED_LRC = {
    '54989056': (138.79, 39150364, '86d9d995636b799904a815cae582653704b71d9a01e2216ae149b855ed2977a8'),
}


def audited_lyrics(track, duration, edition):
    seconds, ident, expected = edition
    if abs(duration - seconds) > .75:
        return [], ""
    request = Request(f"https://lrclib.net/api/get/{ident}", headers={"User-Agent":"OSTROVOK (word timing service)"})
    with urlopen(request, timeout=6) as response:
        record = json.loads(response.read(1_000_001))
    if record.get('id') != ident or normalized(record['artistName']) != normalized(track['artist']):
        return [], ""
    rows = parse_lrc(record['syncedLyrics'], duration)
    if hashlib.sha256(' '.join(row['text'] for row in rows).encode()).hexdigest() != expected:
        return [], ""
    return rows, ""


def fallback_lyrics(track, duration, checkpoint=lambda:None, duration_tolerance=3):
    edition = AUDITED_LRC.get(str(track.get('id')))
    if edition and not track.get('source'):
        checkpoint()
        try:
            return audited_lyrics(track, duration, edition)
        except (URLError, OSError, ValueError, KeyError, TypeError, AttributeError):
            return [], ""
        finally:
            checkpoint()
    query=urlencode({"track_name":track["title"],"artist_name":track["artist"],"duration":round(duration)})
    endpoints=("https://lrclib.net/api/get?","https://lrclib.net/api/search?","https://api.lrcmux.dev/compat/lrclib/api/get?")
    for endpoint in endpoints:
        try:
            request=Request(endpoint+query,headers={"User-Agent":"OSTROVOK/1.0.38 (word timing service)"})
            with urlopen(request,timeout=4) as response:raw=response.read(1_000_001)
            if len(raw)>1_000_000:continue
            data=json.loads(raw)
            for candidate in (data if isinstance(data,list) else [data])[:100]:
                if not isinstance(candidate,dict) or candidate.get("instrumental"):continue
                length=candidate.get("duration")
                if not isinstance(length,(int,float)) or not math.isfinite(length) or abs(length-duration)>duration_tolerance:continue
                if normalized(str(candidate.get("trackName","")))!=normalized(track["title"]) or normalized(str(candidate.get("artistName","")))!=normalized(track["artist"]):continue
                synced=candidate.get("syncedLyrics") or "";plain=candidate.get("plainLyrics") or ""
                if not isinstance(synced,str) or not isinstance(plain,str) or len(synced)+len(plain)>200000:continue
                lines=parse_lrc(synced,duration)
                if lines and any(has_lyric_words(line['text']) for line in lines):
                    if not rejected_lyrics(' '.join(line['text'] for line in lines)):return lines,plain.strip()
                if has_lyric_words(plain) and not rejected_lyrics(plain):return [],plain.strip()
        except (URLError,TimeoutError,ValueError,OSError):
            continue
        finally:checkpoint()
    return [],""


class YandexSource:
    def __init__(self, root, progress=lambda phase: None):
        self.root = Path(root)
        self.progress=progress
        self.client=None
        self.client_token=None

    def isolated(self):return YandexSource(self.root,self.progress)

    def close(self):
        if self.client is not None:self.client.request.close()
        self.client=None;self.client_token=None

    def authorized_client(self):
        if not self.authorized:raise SourceUnavailable("yandex-login-required")
        from yandex_transport import make_client
        auth=json.loads((self.root/"data/yandex-auth.json").read_text(encoding="utf-8"))
        token=auth["access_token"]
        if self.client is None or token!=self.client_token:
            if self.client is not None:self.client.request.close()
            self.client=None
            self.client=make_client(token)
            self.client_token=token
        return self.client

    @property
    def authorized(self):
        return (self.root / "data/yandex-auth.json").is_file()

    def fetch(self, requested):
        return self.fetch_checkpointed(requested,lambda:None)

    def fetch_checkpointed(self, requested, checkpoint):
        track,lines,plain,language=self.fetch_text_checkpointed(requested,checkpoint)
        return self.fetch_audio_checkpointed(track,checkpoint),lines,plain,language

    def fetch_text_checkpointed(self, requested, checkpoint):
        if requested.get('source') is not None:
            return self.fetch_uncensored_text(requested,checkpoint)
        if not self.authorized:
            raise SourceUnavailable("yandex-login-required")
        from yandex_music.exceptions import NotFoundError
        self.progress("account")
        client = self.authorized_client()
        self.progress("metadata")
        candidates = client.tracks(requested["id"],timeout=15)
        checkpoint()
        if len(candidates) != 1:
            raise SourceUnavailable("track-not-found")
        track = candidates[0]
        duration = track.duration_ms / 1000
        if abs(duration - requested["duration"]) > .75 or str(track.real_id or track.id).split(":")[0] != requested["id"]:
            raise SourceUnavailable("different-recording")
        self.progress("lyrics")
        try:
            lyric=track.get_lyrics(format_="LRC",timeout=15)
            checkpoint()
            lyric_content=client.request.retrieve(lyric.download_url,timeout=15).decode("utf-8") if lyric else ""
        except NotFoundError:
            lyric_content=""
        checkpoint()
        lines = parse_lrc(lyric_content, duration)
        if lines and not any(has_lyric_words(line['text']) for line in lines):lines=[]
        plain = ""
        if not lines:
            try:
                lyric=track.get_lyrics(format_="TEXT",timeout=15)
                checkpoint()
                plain=client.request.retrieve(lyric.download_url,timeout=15).decode("utf-8").strip() if lyric else ""
            except NotFoundError:
                plain=""
            checkpoint()
            if not has_lyric_words(plain):lines,plain=fallback_lyrics(requested,duration,checkpoint)
            if not lines and not has_lyric_words(plain):raise SourceUnavailable("lyrics-unavailable")
        text = " ".join(line["text"] for line in lines) if lines else plain
        if rejected_lyrics(text):
            lines,plain=fallback_lyrics(requested,duration,checkpoint)
            text = " ".join(line["text"] for line in lines) if lines else plain
            if rejected_lyrics(text):raise SourceUnavailable('lyrics-unavailable')
        if not has_lyric_words(text):raise SourceUnavailable('lyrics-unavailable')
        language = lyric_language(text)
        return track,lines,plain,language

    def fetch_uncensored_text(self,requested,checkpoint):
        validate_source(requested['source'])
        duration=requested['duration'];plain=''
        if self.authorized:
            from yandex_music.exceptions import YandexMusicError
            try:
                client=self.authorized_client()
                candidates=client.tracks(requested['id'],timeout=15);checkpoint()
                track=candidates[0] if len(candidates)==1 else None
                if track is not None and str(track.real_id or track.id).split(':')[0]==requested['id']:
                    for format_ in ('TEXT','LRC'):
                        try:
                            lyric=track.get_lyrics(format_=format_,timeout=15);checkpoint()
                            content=client.request.retrieve(lyric.download_url,timeout=15).decode('utf-8') if lyric else ''
                            plain=content if format_=='TEXT' else '\n'.join(row['text'] for row in parse_lrc(content,max(duration,track.duration_ms/1000)))
                            if has_lyric_words(plain):break
                        except YandexMusicError:continue
            except (YandexMusicError,OSError,ValueError):pass
        checkpoint()
        if not has_lyric_words(plain):
            lines,plain=fallback_lyrics(requested,duration,checkpoint,duration_tolerance=max(15,duration*.05))
            if not has_lyric_words(plain):plain='\n'.join(row['text'] for row in lines)
        if not has_lyric_words(plain):raise SourceUnavailable('lyrics-unavailable')
        # Source line times describe another edition; align its text to the verified audio instead.
        return ExternalRecording(requested),[],plain,lyric_language(plain)

    def fetch_audio_checkpointed(self, track, checkpoint):
        import av
        import numpy as np
        duration=track.duration_ms/1000
        self.progress("audio")
        if isinstance(track,ExternalRecording):
            try:audio=fetch_uncensored_audio(self.root,track.requested['source'],checkpoint)
            except (OSError,ValueError,URLError) as error:raise SourceUnavailable(str(error) if isinstance(error,ValueError) else 'uncensored-source-unavailable') from error
        else:
            infos = track.get_download_info(timeout=15)
            checkpoint()
            options = sorted((item for item in infos if item.codec == "mp3" and not item.preview), key=lambda item: item.bitrate_in_kbps)
            if not options:
                raise SourceUnavailable("full-recording-unavailable")
            audio = track.download_bytes(codec="mp3", bitrate_in_kbps=options[0].bitrate_in_kbps, timeout=30)
        if len(audio) > 40_000_000:
            raise SourceUnavailable("audio-size-limit")
        checkpoint()
        self.progress("decode")
        frames = []
        decoded_samples = 0
        with av.open(io.BytesIO(audio)) as container:
            resampler = av.AudioResampler(format="s16", layout="mono", rate=16000)
            for frame in container.decode(audio=0):
                for converted in resampler.resample(frame):
                    frames.append(converted.to_ndarray().reshape(-1))
                    decoded_samples += len(frames[-1])
                    if decoded_samples > 16000 * 900:
                        raise SourceUnavailable("duration-limit")
            for converted in resampler.resample(None):
                frames.append(converted.to_ndarray().reshape(-1))
        samples = np.concatenate(frames).astype(np.float32) / 32768
        if abs(len(samples)/16000 - duration) > 1.0:
            raise SourceUnavailable("incomplete-recording")
        checkpoint()
        return samples


class TrackProcessor:
    def __init__(self, root, progress=lambda phase: None, retry_allowed=lambda:True, resources=None, checkpoint=lambda:None,refinement_enabled=False,background=lambda:None,playback=lambda:0.,incremental_refinement=False,reuse_refined_rows=True,defer_refinement=False,early_refinement_limit=1,source_call=lambda operation:operation()):
        self.root = Path(root)
        self.progress=progress
        self.retry_allowed=retry_allowed
        self.checkpoint=checkpoint
        self.refinement_enabled=refinement_enabled
        self.background=background
        self.playback=playback
        self.incremental_refinement=incremental_refinement
        self.reuse_refined_rows=reuse_refined_rows
        self.defer_refinement=defer_refinement
        self.early_refinement_limit=early_refinement_limit
        self.source_call=source_call
        self.resources=resources if resources is not None else {}
        if "source" not in self.resources:self.resources["source"]=YandexSource(root,progress)
        self.source = self.resources["source"]
        self.aligner = self.resources.get("aligner")
        self.phonetic_model = self.resources.get("phonetic")
        self.phonetic_rejections = []

    def ensure_aligner(self):
        if self.aligner is None:
            if "aligner" not in self.resources:self.resources["aligner"]=Aligner(self.root/"models")
            self.aligner=self.resources["aligner"]

    def warmup(self):
        if not self.source.authorized:return
        configure_threads()
        self.source.authorized_client()
        lyric_language("Мы остаёмся здесь и продолжаем наш разговор")
        self.ensure_aligner()

    def resolve_cached(self,track,cached,publish=lambda result:None):
        from acoustic_refinement import QUALITY_POLICY,AcousticRefiner,RefinementSession,RefinementContinuation
        from plain_recovery import PLAIN_RECOVERY_POLICY,gaps_from_cached_text
        text_fetch=getattr(self.source,'fetch_text_checkpointed',None)
        audio_fetch=getattr(self.source,'fetch_audio_checkpointed',None)
        eligible=(self.refinement_enabled and self.defer_refinement and cached.get('growingGrid') is True
                  and cached.get('language')=='ru' and cached.get('qualityComplete') is True
                  and cached.get('qualityPolicy')==QUALITY_POLICY and cached.get('wordPolicy')==WORD_POLICY)
        if not eligible or text_fetch is None or audio_fetch is None:return self.resolve(track,publish)
        factory=getattr(self.source,'isolated',None)
        source=factory() if factory else self.source
        def acquire():
            recording,lines,plain,language=source.fetch_text_checkpointed(track,lambda:None)
            gaps=gaps_from_cached_text(plain,cached['lines']) if not lines and language=='ru' else None
            samples=source.fetch_audio_checkpointed(recording,lambda:None) if gaps!=[] else None
            return lines,plain,language,gaps,samples
        try:lines,plain,language,gaps,samples=self.source_call(acquire)
        finally:
            if factory:source.close()
        source_text=' '.join(row['text'] for row in lines) if lines else plain
        source_hash=hashlib.sha256(source_text.encode('utf-8')).hexdigest()
        if source_hash==REJECTED_SOURCE or rejected_lyrics(source_text):
            raise SourceUnavailable('lyrics-unavailable')
        source_words=sum(bool(normalized(word)) for word in source_text.split())
        if gaps==[]:
            return {**cached,'sourceTextSHA256':source_hash,'sourceWordCount':source_words,
                    'plainRecovery':{'policy':PLAIN_RECOVERY_POLICY,'pending':0,'repaired':0,'failed':0},'_cacheReuseKind':'check'}
        if gaps is None:return self.resolve(track,publish,inputs=(samples,lines,plain,language))
        if 'refiner' not in self.resources:self.resources['refiner']=AcousticRefiner(self.root)
        result={**cached,'sourceTextSHA256':source_hash,'sourceWordCount':source_words}
        session=RefinementSession(self.resources['refiner'],samples,self.playback,self.checkpoint)
        # A ready cache already completed its per-row pass. Only the missing
        # contexts need new inference; retained rows must not be recalculated.
        session.attempted={session.key(session.context(result['lines'],i)) for i in range(len(result['lines']))}
        session.started=True
        return RefinementContinuation(session,result,async_model=True,plain_gaps=gaps,plain_checked=True,cache_repair=True)

    def align_german_line(self, samples, line, offset):
        import torch
        if self.phonetic_model is None:self.phonetic_model=self.resources.get("phonetic")
        if self.phonetic_model is None:
            import torchaudio
            import whisperx
            configure_threads()
            model, metadata = whisperx.load_align_model("de", "cpu", model_dir=str(self.root / "models/ctc"))
            self.phonetic_model = model, metadata["dictionary"], torchaudio.pipelines.MMS_FA.get_aligner()
            self.resources["phonetic"]=self.phonetic_model
        model, dictionary, align = self.phonetic_model
        words = re.findall(r"\S+", line["text"])
        characters = [[char for char in word.lower() if char.isalnum()] for word in words]
        supported = [index for index, word in enumerate(characters) if word and all(char in dictionary for char in word)]
        if not supported:
            return []
        tokens = [[dictionary[char] for char in characters[index]] for index in supported]
        waveform = torch.as_tensor(samples).unsqueeze(0)
        with torch.inference_mode():
            emission = model(waveform)[0].log_softmax(-1)
            spans = align(emission[0], tokens)
        step = len(samples) / 16000 / emission.shape[1]
        if len(spans) != len(supported):
            return []
        groups = {index:group for index,group in zip(supported,spans)}
        stamped = [{"word": word, "start": group[0].start * step if group else 0,
                    "end": group[-1].end * step if group else 0,
                    "probability": sum(span.score * (span.end-span.start) for span in group) / max(1, sum(span.end-span.start for span in group))}
                   for index, word in enumerate(words) for group in [groups.get(index,[])]]
        validated = accepted_words(line, {"words": stamped}, offset, minimum_confidence=.03)
        if len(validated) != len(words):self.phonetic_rejections.append({"start":line["start"],"reason":"partial-word-contract","accepted":len(validated),"total":len(words)})
        return [{**line, "words": validated}] if validated else []

    def resolve(self, track, publish=lambda result: None,inputs=None):
        plain_gaps=[]
        self.phonetic_rejections = []
        fetcher=getattr(self.source,"fetch_checkpointed",None)
        samples,lines,plain,language=inputs if inputs is not None else fetcher(track,self.checkpoint) if fetcher else self.source.fetch(track)
        source_text=' '.join(line['text'] for line in lines) if lines else plain
        source_hash=hashlib.sha256(source_text.encode('utf-8')).hexdigest()
        if source_hash==REJECTED_SOURCE or rejected_lyrics(source_text):
            raise SourceUnavailable('lyrics-unavailable')
        self.progress("model")
        phonetic = language == "de" and bool(lines)
        if not phonetic:self.ensure_aligner()
        session=None
        if self.refinement_enabled and self.incremental_refinement and language=='ru':
            from acoustic_refinement import AcousticRefiner,RefinementSession
            if 'refiner' not in self.resources:self.resources['refiner']=AcousticRefiner(self.root)
            session=RefinementSession(self.resources['refiner'],samples,self.playback,self.checkpoint)
        def deliver(partial):
            partial={**partial,'sourceTextSHA256':source_hash}
            publish(session.overlay(partial) if session else partial)
            early_allowed=not self.defer_refinement or self.early_refinement_limit is None or session is not None and len(session.attempted)<self.early_refinement_limit
            # Loading the optional acoustic stack can take longer than a prefix.
            # A cold model must not hold up the remaining first-pass rows.
            early_ready=not self.defer_refinement or session is not None and session.refiner.loaded is not None
            if session and early_ready and early_allowed and self.retry_allowed():
                try:
                    if session.step(partial,upcoming_only=True):publish(session.overlay(partial))
                except (ValueError,RuntimeError,OSError) as error:
                    session.disabled=True;session.error=type(error).__name__
        if lines:
            # Keep working memory bounded: align complete source lines in windows of at most 30 seconds.
            output = []
            accepted = {}
            original_anchors = {}
            retries, retry_seconds, recovered, retry_failures = 0, 0., 0, 0
            retry_limit = min(8, max(1, len(lines)//4))
            published = False
            def emit():
                grid = [accepted.get(i, {**source, "words": []}) for i, source in enumerate(lines)]
                deliver({"lines":grid,"coverage":len(accepted)/len(lines),"language":language,"alignment":"torchaudio-2.5-voxpopuli-de" if phonetic else "stable-ts","wordPolicy":WORD_POLICY,"wordStats":statistics(grid)})
            # Process the current and upcoming rows first, keeping the published grid in source order.
            position = self.playback()
            pivot = next((i for i,row in enumerate(lines) if row["start"]<=position<row["end"]),0) if position>0 else 0
            order = list(range(pivot,len(lines))) + list(range(pivot))
            for step,index in enumerate(order):
                line = lines[index]
                ready=session.reusable_row(lines,index) if session and self.reuse_refined_rows else None
                if ready is not None:
                    # The final acoustic overlay already owns every word of this
                    # exact source row. A baseline pass would be overwritten.
                    accepted[index]=ready;original_anchors[index]=ready['words']
                    if not published or (step+1)%2==0:
                        emit();published=True
                    self.checkpoint()
                    continue
                self.progress("align")
                start, end = max(0, line["start"]-.25), min(len(samples)/16000, line["end"]+.25)
                if end-start > 30:
                    continue
                chunk = samples[int(start*16000):int(end*16000)]
                aligned = self.align_german_line(chunk, line, start) if phonetic else self.aligner.align(chunk, [line], start, language)
                anchors = aligned[0]["words"] if aligned else []
                original_anchors[index] = anchors
                words = interpolate(line, anchors)
                if words:accepted[index] = {**line,"words":words}
                if accepted and (not published or (step+1)%2==0):
                    emit();published=True
                self.checkpoint()
            # Send the first pass before spending time on any optional retry.
            for index in order:
                line=lines[index]
                anchors = original_anchors.get(index,[])
                if missing_words(line, anchors) and retries < retry_limit and self.retry_allowed():
                    # A single bounded second pass after the first usable grid.
                    gap = retry_gap(line, anchors) if anchors else None
                    target = gap[0] if gap else line
                    context = [target] if gap or phonetic else lines[max(0,index-1):min(len(lines),index+2)]
                    left = max(0, context[0]["start"]-.85)
                    right = min(len(samples)/16000, context[-1]["end"]+.85)
                    if right-left <= 30 and retry_seconds + right-left <= 120:
                        self.progress("retry")
                        retries += 1; retry_seconds += right-left
                        retry_chunk = samples[int(left*16000):int(right*16000)]
                        try:
                            retried = self.align_german_line(retry_chunk,target,left) if phonetic else self.aligner.align(retry_chunk,context,left,language)
                        except (ValueError, RuntimeError):
                            # Optional recovery must not discard the successful first pass.
                            retry_failures += 1
                            retried = []
                        candidate = next((row["words"] for row in retried if row["start"]==target["start"] and row["text"]==target["text"]), [])
                        if gap:
                            # The fragment was aligned inside fixed neighboring anchors.
                            # Its UTF-16 indices are relative to the fragment's own text.
                            candidate = anchors + [{**word,"start":word["start"]+gap[1]} for word in candidate]
                        merged = merge_retry(line, anchors, candidate)
                        recovered += len(merged)-len(anchors)
                        anchors = merged
                words = interpolate(line, anchors)
                aligned = [{**line,"words":words}] if words else []
                if aligned:
                    accepted[index] = aligned[0]
                if len(anchors)>len(original_anchors.get(index,[])):emit()
                self.checkpoint()
            if accepted:
                # Keep the entire source grid, including lines whose words were rejected.
                output = [accepted.get(i, {**source, "words": []}) for i, source in enumerate(lines)]
        else:
            self.progress("align")
            from streaming_plain import align_plain
            def prefix_ready(prefix):
                deliver({"lines":prefix,"growingGrid":True,"coverage":None,"language":language,"alignment":"stable-ts","wordPolicy":WORD_POLICY,"wordStats":statistics(prefix)})
            result, prefixes = align_plain(self.aligner.model,samples,plain,language,prefix_ready,self.checkpoint)
            output = []
            segments=result.to_dict()["segments"]
            from plain_recovery import gaps_from_segments
            plain_gaps=gaps_from_segments(segments)
            for segment in segments:
                # Match PlainPrefix: standalone punctuation is retained in text,
                # but is not a spoken word and cannot define the line bounds.
                spoken = [word for word in segment.get("words", []) if normalized(word["word"])]
                if not spoken:continue
                raw = segment["words"]
                start = spoken[0]["start"] if not normalized(raw[0]["word"]) else segment["start"]
                end = spoken[-1]["end"] if not normalized(raw[-1]["word"]) else segment["end"]
                line = {"start": start, "end": end, "text": segment["text"].strip()}
                words = interpolate(line, accepted_words(line, segment, 0))
                if words:
                    output.append({**line, "words": words})
            if prefixes:
                # Published rows are the same committed batches used by stable-ts.
                # Refuse a late rewrite of the visible prefix.
                if len(output)<len(prefixes) or any(row["text"]!=output[i]["text"] or abs(row["start"]-output[i]["start"])>.02 for i,row in enumerate(prefixes)):
                    raise SourceUnavailable("plain-prefix-contract")
                output[:len(prefixes)]=prefixes
        if not output:
            raise SourceUnavailable("alignment-not-accepted")
        final={"lines": output, "coverage": len(accepted)/len(lines) if lines else None, "language": language, "alignment": "torchaudio-2.5-voxpopuli-de" if phonetic else "stable-ts", "rejected": self.phonetic_rejections,
                "wordPolicy":WORD_POLICY, "sourceTextSHA256":source_hash,"sourceWordCount":sum(bool(normalized(word)) for word in source_text.split()),"growingGrid":not bool(lines), "wordStats":statistics(output),
                "retryStats":{"attempts":retries if lines else 0,"audioSeconds":round(retry_seconds,3) if lines else 0,"recoveredWords":recovered if lines else 0,"failures":retry_failures if lines else 0}}
        if self.refinement_enabled and language=='ru':
            publish(session.overlay(final) if session else final)
            if self.defer_refinement:
                from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation
                if session and session.disabled:return {**session.overlay(final),'qualityComplete':False,'refinementError':session.error}
                if 'refiner' not in self.resources:self.resources['refiner']=AcousticRefiner(self.root)
                return RefinementContinuation(session or RefinementSession(self.resources['refiner'],samples),final,async_model=True,plain_gaps=plain_gaps,plain_checked=not bool(lines))
            self.background()
            self.progress('refine')
            from acoustic_refinement import AcousticRefiner
            if 'refiner' not in self.resources:self.resources['refiner']=AcousticRefiner(self.root)
            try:return session.finish(final,publish) if session else self.resources['refiner'].refine(samples,final,publish,self.checkpoint,self.playback)
            except (ValueError,RuntimeError,OSError) as error:
                # A failed optional model load cannot discard usable first rows.
                return {**(session.overlay(final) if session else final),'qualityComplete':False,'refinementError':type(error).__name__}
        return final

    def restore_refinement(self,track,state):
        from acoustic_refinement import AcousticRefiner,RefinementContinuation
        result=state['result']
        fetcher=getattr(self.source,'fetch_checkpointed',None)
        samples,lines,plain,language=fetcher(track,self.checkpoint) if fetcher else self.source.fetch(track)
        source_text=' '.join(line['text'] for line in lines) if lines else plain
        old_text=' '.join(line['text'] for line in result['lines'])
        tokens=lambda text:[normalized(token) for token in re.findall(r'\S+',text) if normalized(token)]
        fingerprint=result.get('sourceTextSHA256')
        same_text=(isinstance(fingerprint,str) and re.fullmatch('[a-f0-9]{64}',fingerprint) and hashlib.sha256(source_text.encode('utf-8')).hexdigest()==fingerprint) if 'sourceTextSHA256' in result else tokens(source_text)==tokens(old_text)
        if same_text and 'sourceTextSHA256' in result:
            remaining=iter(normalized(source_text))
            same_text=all(any(candidate==character for candidate in remaining) for character in normalized(old_text))
        if language!=result['language'] or not same_text:raise SourceUnavailable('checkpoint-source-changed')
        if lines and [(line['start'],line['text'].strip()) for line in lines]!=[(line['start'],line['text'].strip()) for line in result['lines']]:raise SourceUnavailable('checkpoint-grid-changed')
        if 'refiner' not in self.resources:self.resources['refiner']=AcousticRefiner(self.root)
        restored=RefinementContinuation.restore(self.resources['refiner'],samples,state)
        restored.async_model=True
        return restored
