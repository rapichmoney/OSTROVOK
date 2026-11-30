"""Offline diagnostics against independent word annotations; never writes service cache."""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import statistics as stats
import time
from alignment import configure_threads, normalized
from word_policy import interpolate


def score(reference,predicted):
    if len(reference)!=len(predicted):raise ValueError("prediction count differs from reference")
    errors=[];signed=[]
    for target,actual in zip(reference,predicted):
        if actual is not None and math.isfinite(float(actual)):
            signed.append(float(actual)-float(target));errors.append(abs(signed[-1]))
    return {"words":len(reference),"matched":len(errors),"maeMs":sum(errors)/len(errors)*1000 if errors else None,
            "medianMs":stats.median(errors)*1000 if errors else None,
            "p90Ms":sorted(errors)[int((len(errors)-1)*.9)]*1000 if errors else None,
            "within100ms":sum(error<=.1 for error in errors)/len(reference) if reference else 0,
            "within300ms":sum(error<=.3 for error in errors)/len(reference) if reference else 0,
            "biasMs":sum(signed)/len(signed)*1000 if signed else None,
            "early100ms":sum(error<-.1 for error in signed)/len(reference) if reference else 0,
            "late100ms":sum(error>.1 for error in signed)/len(reference) if reference else 0}


def decode(path):
    import av,numpy as np
    parts=[]
    with av.open(str(path)) as container:
        convert=av.AudioResampler(format="s16",layout="mono",rate=16000)
        for frame in container.decode(audio=0):
            for item in convert.resample(frame):parts.append(item.to_ndarray().reshape(-1))
        for item in convert.resample(None):parts.append(item.to_ndarray().reshape(-1))
    return np.concatenate(parts).astype(np.float32)/32768


def reference_rows(track,limit):
    groups=[];group=[]
    for word in track["words"]:
        group.append(word)
        if word["line_end"]:groups.append(group);group=[]
    if group:groups.append(group)
    rows=[]
    for index,(line,words) in enumerate(zip(track["lines"],groups)):
        if normalized(line["text"])!=normalized(" ".join(word["text"] for word in words)):
            raise ValueError("reference text mismatch")
        # Emulate LRC: line end is the next line start, not manual last-word offset.
        end=track["lines"][index+1]["start"] if index+1<len(track["lines"]) else line["end"]
        if end<=line["start"] or end-line["start"]>29:continue
        rows.append(({"start":line["start"],"end":end,"text":line["text"]},words))
        if len(rows)>=limit:break
    return rows


def line_anchor(line,words):
    # Only a source line onset can provide this independent anchor. Never call
    # this for plain lyrics whose line starts were inferred by the same model.
    if not words or words[0]["start"]!=0 or len(words)<2:return words
    shift=line["start"]-words[0]["seconds"]
    if abs(shift)>.15:return words
    candidate=[{**word,"seconds":round(word["seconds"]+shift,3),"endSeconds":round(word["endSeconds"]+shift,3)} for word in words]
    if any(word["seconds"]<line["start"]-.15 or word["endSeconds"]>line["end"]+.15 for word in candidate):return words
    return candidate


def run(folder,output,limit=6,vocals=False):
    from provider import TrackProcessor
    from alignment import Aligner
    folder=Path(folder);manifest=json.loads((folder/"corpus.json").read_text(encoding="utf-8"))
    root=Path(os.environ.get("OSTROVOK_PRODUCTION_ROOT",r"C:\Services\OstrovokTiming"))
    configure_threads();processor=TrackProcessor(root);aligner=Aligner(root/"models")
    results=[]
    separated={row["name"]:row for row in json.loads((folder/"separation.json").read_text(encoding="utf-8"))} if vocals else {}
    for track in manifest["tracks"]:
        path=folder/track["audio"]
        if hashlib.sha256(path.read_bytes()).hexdigest()!=track["sha256"]:raise ValueError("reference audio hash mismatch")
        if vocals:
            import numpy as np
            metadata=separated[track["name"]];clip=np.load(folder/metadata["file"])
            samples=np.pad(clip,(round(metadata["start"]*16000),0))
        else:samples=decode(path)
        reference=[];source=[];mixed=[];anchored=[];details=[];before=time.monotonic()
        for line,gold in reference_rows(track,limit):
            start=max(0,line["start"]-.25);end=min(len(samples)/16000,line["end"]+.25)
            chunk=samples[int(start*16000):int(end*16000)]
            stamped=processor.align_german_line(chunk,line,start) if track["language"]=="de" else aligner.align(chunk,[line],start,track["language"])
            anchors=stamped[0]["words"] if stamped else []
            filled=interpolate(line,anchors)
            source_by_start={word["start"]:word["seconds"] for word in anchors}
            mixed_by_start={word["start"]:word["seconds"] for word in filled}
            anchored_by_start={word["start"]:word["seconds"] for word in interpolate(line,line_anchor(line,anchors))}
            import re
            tokens=list(re.finditer(r"\S+",line["text"]))
            if len(tokens)!=len(gold):raise ValueError("word boundary mismatch in evaluation reference")
            for match,target in zip(tokens,gold):
                offset=len(line["text"][:match.start()].encode("utf-16-le"))//2
                reference.append(target["start"]);source.append(source_by_start.get(offset));mixed.append(mixed_by_start.get(offset));anchored.append(anchored_by_start.get(offset))
                details.append({"line":line["start"],"character":offset,"reference":target["start"],"model":source_by_start.get(offset),"mixed":mixed_by_start.get(offset),"anchored":anchored_by_start.get(offset)})
        result={"name":track["name"],"language":track["language"],"split":track["split"],"seconds":round(time.monotonic()-before,3),"model":score(reference,source),"mixed":score(reference,mixed),"anchored":score(reference,anchored),"details":details}
        results.append(result)
        report={"dataset":manifest["source"],"revision":manifest["revision"],"audio":"isolated vocals" if vocals else "original mixture","lineInput":"reference line starts only; last word times not supplied","linesPerTrack":limit,"results":results}
        Path(output).write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf-8")
        print(json.dumps({key:value for key,value in result.items() if key!="details"},ensure_ascii=True),flush=True)
    return results


if __name__=="__main__":
    for name in ("OMP_NUM_THREADS","MKL_NUM_THREADS","OPENBLAS_NUM_THREADS"):os.environ[name]="2"
    if os.name=="nt":
        import ctypes
        ctypes.windll.kernel32.SetPriorityClass(ctypes.windll.kernel32.GetCurrentProcess(),0x4000)
    parser=argparse.ArgumentParser();parser.add_argument("--corpus",required=True);parser.add_argument("--output",required=True);parser.add_argument("--lines",type=int,default=6);parser.add_argument("--vocals",action="store_true")
    args=parser.parse_args();run(args.corpus,args.output,args.lines,args.vocals)
