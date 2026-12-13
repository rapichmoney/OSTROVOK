"""Administrator-only promotion of checked timing candidates; dry-run by default."""
import argparse
import hashlib
import json
import sqlite3
import time
from contextlib import closing
from pathlib import Path
from alignment import MODEL_REVISION, canonical, normalized
from word_policy import WORD_POLICY, spans


def validate(candidate, previous):
    if candidate.get("model")!=MODEL_REVISION or candidate.get("wordPolicy")!=WORD_POLICY or candidate.get("track")!=previous.get("track"):
        raise ValueError("candidate revision or recording mismatch")
    old={(line["start"],line["text"]):line for line in previous["lines"]}
    new={(line["start"],line["text"]):line for line in candidate["lines"]}
    if not old.keys()<=new.keys():raise ValueError("candidate removed an existing source row")
    for key,line in new.items():
        expected={start:length for token,start,length in spans(line) if normalized(token.group())}
        end=line["start"]-.15;char=-1
        for word in line["words"]:
            if (word["start"]<=char or expected.get(word["start"])!=word["length"]
                    or not end-1e-9<=word["seconds"]<word["endSeconds"]<=line["end"]+.15+1e-9
                    or not isinstance(word.get("estimated",False),bool)):
                raise ValueError("candidate word contract failed")
            end=word["endSeconds"];char=word["start"]
        anchors={word["start"]:word for word in line["words"] if not word.get("estimated")}
        for word in old.get(key,{"words":[]})["words"]:
            text=line["text"].encode("utf-16-le")[word["start"]*2:(word["start"]+word["length"])*2].decode("utf-16-le")
            if word.get("estimated") or not normalized(text):continue
            replacement=anchors.get(word["start"])
            if replacement is None or abs(replacement["seconds"]-word["seconds"])>.04 or abs(replacement["endSeconds"]-word["endSeconds"])>.04:
                raise ValueError("candidate changed a previous accepted anchor")


def promote(root, candidates, apply=False):
    root=Path(root);database=root/"data/resolved.sqlite";accepted=[]
    with closing(sqlite3.connect(database)) as db:
        for path in candidates:
            result=json.loads(Path(path).read_text(encoding="utf-8"));track=result["track"]
            key=hashlib.sha256(canonical([MODEL_REVISION,track["provider"],track["id"],round(track["duration"],2)]).encode()).hexdigest()
            row=db.execute("SELECT status,result FROM tracks WHERE key=?",(key,)).fetchone()
            if not row or row[0]!="ready":raise ValueError("existing completed recording required")
            validate(result,json.loads(row[1]));accepted.append((key,result))
    backup=None
    if apply:
        folder=root/"data/backups";folder.mkdir(exist_ok=True)
        backup=folder/("before-word-policy-"+time.strftime("%Y%m%d-%H%M%S",time.gmtime())+".sqlite")
        with closing(sqlite3.connect(database)) as db,closing(sqlite3.connect(backup)) as target:db.backup(target)
        with closing(sqlite3.connect(database)) as db,db:
            for key,result in accepted:db.execute("UPDATE tracks SET result=?,updated=? WHERE key=? AND status='ready'",(canonical(result),time.time(),key))
    return {"applied":apply,"trackIds":[result["track"]["id"] for _,result in accepted],"backup":str(backup) if backup else None}


if __name__=="__main__":
    parser=argparse.ArgumentParser();parser.add_argument("--root",default=str(Path(__file__).resolve().parent));parser.add_argument("--candidate",action="append",required=True);parser.add_argument("--apply",action="store_true")
    args=parser.parse_args();print(json.dumps(promote(args.root,args.candidate,args.apply)))
