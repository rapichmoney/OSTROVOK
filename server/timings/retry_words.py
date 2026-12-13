"""Recheck only incomplete cached rows. Never change an existing acoustic anchor."""
import argparse
import json
import sqlite3
import time
from pathlib import Path
from contextlib import closing
from acoustic_refinement import AcousticRefiner
import hashlib
from alignment import MODEL_REVISION, canonical
from promote_word_cache import validate, promote
from provider import TrackProcessor, SourceUnavailable
from word_policy import WORD_POLICY, interpolate, merge_retry, missing_words, statistics


def repair(row, infer):
    anchors = [w for w in row['words'] if not w.get('estimated')]
    if not anchors or not missing_words(row, anchors) or not 0 < row['end']-row['start'] <= 12:
        return row
    try:
        first = infer(row, .12)
        known = {w['start'] for w in anchors}
        if not any(w['start'] not in known for w in first):
            return row
        second = {w['start']:w for w in infer(row, .42)}
    except (ValueError, RuntimeError):
        return row
    # Require a matching known neighbour in both windows to disambiguate repeats.
    agreed = []
    for w in first:
        other = second.get(w['start'])
        if other and all(abs(w[k]-other[k]) <= .08 for k in ('seconds','endSeconds')):
            agreed.append(w)
    merged = merge_retry(row, anchors, agreed)
    if len(merged) <= len(anchors):
        return row
    words = interpolate(row, merged)
    if not {w['start'] for w in row['words']} <= {w['start'] for w in words}:
        return row
    return {**row, 'words':words}


def run(root, ids, apply):
    processor = TrackProcessor(root)
    ru = AcousticRefiner(root)
    candidates = []
    for track_id in ids:
        with closing(sqlite3.connect((root/'data/resolved.sqlite').as_uri()+'?mode=ro', uri=True)) as db:
            rows = db.execute("SELECT key,result FROM tracks WHERE status='ready' AND json_extract(result,'$.track.id')=?", (track_id,)).fetchall()
        for key, raw in rows:
            old = json.loads(raw)
            track = old['track']
            if track.get('source') or hashlib.sha256(canonical([MODEL_REVISION,track["provider"],track["id"],round(track["duration"],2)]).encode()).hexdigest()!=key or old.get('wordPolicy')!=WORD_POLICY or old.get('language') not in ('de','ru'):
                continue
            started = time.monotonic()
            # The validated text is already in the cache. It may no longer be on the lyrics service.
            try:
                recordings=processor.source.authorized_client().tracks(track_id,timeout=15)
                if (len(recordings)!=1 or str(recordings[0].real_id or recordings[0].id).split(':')[0]!=track_id
                    or abs(recordings[0].duration_ms/1000-track['duration'])>.05):
                    print(track_id,'different recording')
                    continue
                samples=processor.source.fetch_audio_checkpointed(recordings[0],lambda:None)
            except (SourceUnavailable,OSError) as exc:
                print(track_id,type(exc).__name__)
                continue
            calls = 0
            def infer(row, padding):
                nonlocal calls
                calls += 1
                a = max(0, row['start']-padding)
                chunk = samples[int(a*16000):int((row['end']+padding)*16000)]
                if old['language']=='ru':
                    return ru.line(chunk,row,a)
                result = processor.align_german_line(chunk,row,a)
                return result[0]['words'] if result else []
            lines = [repair(row,infer) for row in old['lines']]
            result = {**old,'lines':lines,'wordStats':statistics(lines)}
            print(track_id, 'windows', calls, 'before', statistics(old['lines']), 'after', result['wordStats'], 'seconds', round(time.monotonic()-started,2),flush=True)
            if result['wordStats']['modelWords'] <= statistics(old['lines'])['modelWords']:
                continue
            validate(result,old)
            dest=root/'candidates'/('retry-'+key+'.json')
            dest.parent.mkdir(exist_ok=True)
            dest.write_text(json.dumps(result),encoding='utf-8')
            candidates.append(dest)
    if candidates:
        print(promote(root,candidates,apply))


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('ids',nargs='+')
    parser.add_argument('--apply',action='store_true')
    args=parser.parse_args()
    run(Path(__file__).resolve().parent,args.ids,args.apply)
