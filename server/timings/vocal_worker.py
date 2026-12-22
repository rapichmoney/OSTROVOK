"""Low-priority, resumable vocal audit. Operates only on completed revisions."""
import hashlib
import json
import logging
import os
from pathlib import Path
import sqlite3
import time
from urllib.request import urlopen


def connect(root):
    db = sqlite3.connect(root / "data/vocal-audit.sqlite", timeout=5)
    db.execute("PRAGMA journal_mode=WAL")
    db.execute("ATTACH DATABASE ? AS cache", (str(root / "data/resolved.sqlite"),))
    db.executescript("""
        CREATE TABLE IF NOT EXISTS audits (
            key TEXT PRIMARY KEY, revision REAL NOT NULL, state TEXT NOT NULL,
            info TEXT, checked REAL, retry REAL DEFAULT 0, attempts INTEGER DEFAULT 0);
        CREATE TABLE IF NOT EXISTS originals (
            key TEXT, revision REAL, original TEXT, replacement TEXT, PRIMARY KEY(key,revision));
    """)
    return db


def pick(db, oldest=False):
    order = "ASC" if oldest else "DESC"
    return db.execute("""
        SELECT t.key,t.updated FROM cache.tracks t LEFT JOIN audits a ON a.key=t.key
        WHERE t.status='ready' AND (a.key IS NULL OR a.revision!=t.updated OR
          (a.state='retry' AND a.retry<=?))
        ORDER BY t.updated """+order+" LIMIT 1", (time.time(),)).fetchone()


def fingerprint(rows):
    text = ''.join(c for line in rows for c in line["text"].lower() if c.isalnum())
    return hashlib.sha256(text.encode()).hexdigest().upper()


def commit(db, key, revision, raw, info, replacement=None):
    now = time.time()
    state = info["status"]
    with db:
        db.execute("BEGIN IMMEDIATE")
        row = db.execute("SELECT result FROM cache.tracks WHERE key=? AND updated=? AND status='ready'",(key,revision)).fetchone()
        if row is None or row[0]!=raw:
            return False
        if replacement is not None:
            assert state=="replace"
            old = json.loads(raw)
            assert old["track"]==replacement["track"] and old["model"]==replacement["model"]
            replacement["vocalAudit"] = dict(info, before=fingerprint(old["lines"]), after=fingerprint(replacement["lines"]))
            data = json.dumps(replacement,ensure_ascii=False,separators=(',',':'),allow_nan=False)
            db.execute("INSERT INTO originals VALUES(?,?,?,?)",(key,revision,raw,data))
            db.execute("UPDATE cache.tracks SET result=?,updated=? WHERE key=?",(data,now,key))
            revision = now
            state = "repaired"
        last = db.execute("SELECT attempts FROM audits WHERE key=? AND revision=?",(key,revision)).fetchone()
        count = (last[0] if last else 0)+1
        retry = now+min(86400,300*2**min(9,count-1)) if state=="retry" else 0
        db.execute("INSERT OR REPLACE INTO audits VALUES(?,?,?,?,?,?,?)",
                   (key,revision,state,json.dumps(info),now,retry,count))
    return True


def checkpoint():
    while True:
        try:
            with urlopen("http://127.0.0.1:8916/health",timeout=3) as f:
                h=json.load(f)
            if h.get("ok") and h["queued"]==0 and h.get("phase") not in ("prefix","first-pass"):
                return
        except (OSError,ValueError,KeyError):
            pass
        time.sleep(5)


def audit(db, root, voice, source, item):
    from provider import ExternalRecording, TrackProcessor, validate_source
    from vocal_check import assess
    key,rev=item
    row=db.execute("SELECT result FROM cache.tracks WHERE key=? AND updated=? AND status='ready'",item).fetchone()
    if not row:
        return
    raw=row[0]
    try:
        result=json.loads(raw)
        track=result["track"]
        if track.get("source"):
            validate_source(track["source"])
            recording=ExternalRecording(track)
        else:
            recording=source.authorized_client().tracks(track["id"],timeout=15)[0]
            if str(recording.real_id or recording.id).split(":")[0]!=track["id"] or abs(recording.duration_ms/1000-track["duration"])>.75:
                raise ValueError("recording")
        samples=source.fetch_audio_checkpointed(recording,checkpoint)
        info,lines=assess(voice,samples,result,checkpoint)
        replacement=None
        if info["status"]=="replace":
            worker=TrackProcessor(root,checkpoint=checkpoint,refinement_enabled=True)
            new=worker.resolve(track,inputs=(samples,lines,"",result["language"]))
            if (new.get("coverage",0)>=.85 and new.get("qualityComplete",True)
                    and fingerprint(new["lines"])==fingerprint(lines) and valid(new["lines"],track["duration"])):
                replacement=dict(new,model=result["model"],track=track)
            else:
                info["status"]="uncertain"
        commit(db,key,rev,raw,info,replacement)
    except Exception as exc:
        commit(db,key,rev,raw,{"status":"retry","error":type(exc).__name__})


def valid(rows,duration):
    last=-1
    for line in rows:
        a,b=line['start'],line['end']
        if not (last<=a<b<=duration+.5 and a>=0):
            return False
        last=a
        offset=0
        previous=a-.15
        for word in line['words']:
            start,length=word['start'],word['length']
            if not (max(previous-.02,a-.15)<=word['seconds']<word['endSeconds']<=b+.15 and
                    offset<=start<start+length<=len(line['text'].encode("utf-16-le"))//2):
                return False
            previous=word['endSeconds']
            offset=start+length
    return bool(rows) and any(line['words'] for line in rows)


def run(root):
    import ctypes
    import msvcrt
    import sys
    lock=(root/"data/vocal-audit.lock").open("a+b")
    msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
    ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(),0x4000)
    os.environ["OMP_NUM_THREADS"]=os.environ["MKL_NUM_THREADS"]="1"
    sys.path.insert(1,str(root))
    from provider import YandexSource
    from vocal_check import Voice
    db=connect(root)
    source=YandexSource(root)
    voice=Voice(root)
    n=0
    while True:
        checkpoint()
        item=pick(db,n%5==4)
        if item:
            audit(db,root,voice,source,item)
            n+=1
        time.sleep(3 if item else 12)


if __name__=="__main__":
    logging.basicConfig(filename="data/logs/vocal-worker.log",level=logging.ERROR)
    try:
        run(Path.cwd())
    except Exception as exc:
        logging.error("worker stopped: %s",type(exc).__name__)
        raise SystemExit(1)
