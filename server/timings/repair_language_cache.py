"""Administrator-only migration of cached German recordings; dry run by default."""
import argparse
import hashlib
import json
import sqlite3
import time
from contextlib import closing
from pathlib import Path
from alignment import MODEL_REVISION, canonical
from provider import lyric_language, SourceUnavailable


def repair(root, candidate=None, apply=False, classifier=lyric_language):
    root=Path(root);database=root/"data/resolved.sqlite"
    with closing(sqlite3.connect(database)) as db:
        rows=db.execute("SELECT key,result FROM tracks WHERE status='ready'").fetchall()
    invalid=[]
    for key,raw in rows:
        result=json.loads(raw or "{}");lines=result.get("lines",[])
        if not lines or result.get("alignment")=="torchaudio-2.5-voxpopuli-de":continue
        try:language=classifier(" ".join(line["text"] for line in lines))
        except SourceUnavailable:continue
        if language=="de":invalid.append((key,result.get("track",{}).get("id")))
    promoted=None
    if candidate is not None:
        result=json.loads(Path(candidate).read_text(encoding="utf-8"));track=result["track"]
        if result.get("language")!="de" or result.get("alignment")!="torchaudio-2.5-voxpopuli-de" or result.get("coverage",0)<.75 or result.get("model")!=MODEL_REVISION:
            raise ValueError("candidate has not passed the German alignment checks")
        if not any(json.loads(raw).get("track",{}).get("id")==track["id"] and abs(json.loads(raw)["track"]["duration"]-track["duration"])<.05 for _,raw in rows):
            raise ValueError("candidate recording is not in the existing cache")
        key=hashlib.sha256(canonical([MODEL_REVISION,track["provider"],track["id"],round(track["duration"],2)]).encode()).hexdigest()
        promoted=(key,result)
    backup=None
    if apply:
        folder=root/"data/backups";folder.mkdir(exist_ok=True)
        backup=folder/("before-language-repair-"+time.strftime("%Y%m%d-%H%M%S",time.gmtime())+".sqlite")
        with closing(sqlite3.connect(database)) as db,closing(sqlite3.connect(backup)) as target:db.backup(target)
        with closing(sqlite3.connect(database)) as db,db:
            for key,_ in invalid:db.execute("UPDATE tracks SET status='interrupted',updated=0 WHERE key=?",(key,))
            if promoted:db.execute("INSERT OR REPLACE INTO tracks VALUES (?,'ready',?,?)",(promoted[0],canonical(promoted[1]),time.time()))
    return {"applied":apply,"invalidatedTrackIds":[track for _,track in invalid],"promotedTrackId":promoted[1]["track"]["id"] if promoted else None,"backup":str(backup) if backup else None}


if __name__=="__main__":
    parser=argparse.ArgumentParser();parser.add_argument("--root",default=str(Path(__file__).resolve().parent));parser.add_argument("--candidate");parser.add_argument("--apply",action="store_true")
    args=parser.parse_args();print(json.dumps(repair(args.root,args.candidate,args.apply)))
