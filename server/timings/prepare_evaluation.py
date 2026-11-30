"""Download a pinned, bounded public corpus for local timing diagnostics.

Audio and lyric annotations stay in the selected folder, outside the repository.
Per-recording attribution and license metadata are preserved in corpus.json.
"""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
from urllib.parse import quote

REVISION = "de188c963fd4539bc769b3feb83582e5a9595e36"
SOURCE = "https://huggingface.co/datasets/jamendolyrics/jamendolyrics"
NAMES = ["HILA_-_Give_Me_the_Same", "Wordsmith_-_The_Statement",
         "1_Freak_-_Automatisch_Gekommen", "Der_Musiker_-_d-music"]


def prepare(folder):
    curl=shutil.which("curl.exe") or shutil.which("curl")
    if not curl:raise RuntimeError("curl is required for verified HTTPS downloads")
    def fetch(url,limit):
        return subprocess.check_output([curl,"--fail","--location","--silent","--show-error",
            "--max-time","90","--max-filesize",str(limit),url])
    folder=Path(folder);folder.mkdir(parents=True,exist_ok=True)
    base=SOURCE+"/resolve/"+REVISION+"/"
    metadata=[json.loads(line) for line in fetch(base+"metadata.jsonl",3_000_000).decode().splitlines()]
    selected=[]
    for index,name in enumerate(NAMES):
        row=next(row for row in metadata if row["name"]==name)
        audio=fetch(base+quote(row["file_name"]),20_000_000)
        if len(audio)>20_000_000:raise ValueError("audio exceeds evaluation bound")
        path=folder/(name+".mp3");path.write_bytes(audio)
        selected.append({**row,"audio":path.name,"sha256":hashlib.sha256(audio).hexdigest(),
            "split":"diagnostic" if index%2==0 else "holdout"})
    manifest={"source":SOURCE,"revision":REVISION,"reference":"manual-word-annotations","tracks":selected}
    (folder/"corpus.json").write_text(json.dumps(manifest,ensure_ascii=False,indent=2),encoding="utf-8")
    print(json.dumps({"revision":REVISION,"tracks":len(selected)}))


if __name__=="__main__":
    parser=argparse.ArgumentParser();parser.add_argument("--output",required=True)
    prepare(parser.parse_args().output)
