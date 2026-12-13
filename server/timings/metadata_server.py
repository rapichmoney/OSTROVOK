"""Metadata-only API: clients cannot upload audio, lyrics, account tokens or URLs."""
import hashlib
import json
import math
import os
import queue
import re
import sqlite3
import threading
import time
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import parse_qs, urlsplit
from alignment import MODEL_REVISION, canonical
from provider import TrackProcessor, SourceUnavailable
from word_policy import WORD_POLICY
from plain_recovery import PLAIN_RECOVERY_POLICY
from device_auth import DeviceRegistry, AccessDenied
import base64
import heapq
from concurrent.futures import ThreadPoolExecutor
from cooperative_worker import CooperativeGate
from acoustic_refinement import QUALITY_POLICY,REFINEMENT_SCHEDULER,RefinementContinuation
from refinement_backlog import RefinementBacklog
from idle_library import IdleLibrary
from uncensored_source import validate_source

SCHEDULER_REVISION="cooperative-slices-v2"


class ComputationQueue(queue.Queue):
    def _init(self,maxsize):self.queue=[];self.order=0
    def _put(self,item):
        self.order+=1
        heapq.heappush(self.queue,(int(item[2]),self.order,item))
    def _get(self):return heapq.heappop(self.queue)[2]
    def _has_admissible(self, allow_refresh):
        return bool(self.queue and (allow_refresh or not self.queue[0][2][2]))

    def get_admissible(self,allow_refresh=True):
        with self.not_empty:
            if not self._has_admissible(allow_refresh):raise queue.Empty
            item=self._get();self.not_full.notify();return item

ROOT = Path(os.environ.get("OSTROVOK_TIMING_ROOT", str(Path(__file__).resolve().parent)))
DATA = ROOT / "data"
DATA.mkdir(exist_ok=True)
DEVICES = DeviceRegistry(DATA)
JOBS = ComputationQueue(maxsize=4)
ENQUEUE = threading.Lock()
REFRESHING = set()
PLAYBACK={}
STATE = {"running": False, "modelReady": False, "error": None, "activeJobs":0}
LAST_CLIENT_REQUEST=time.monotonic()
IDLE_LIBRARY=IdleLibrary(DATA)
CHANGED = threading.Condition()
WAITERS = threading.BoundedSemaphore(32)


def refinement_enabled():
    try:
        config=json.loads((DATA/'processing.json').read_text(encoding='utf-8-sig'))
        return config.get('acousticRefinement') is True
    except (OSError,ValueError,AttributeError):return False


def needs_upgrade(result):
    return result.get('wordPolicy')!=WORD_POLICY or (refinement_enabled() and result.get('language')=='ru' and (result.get('qualityPolicy')!=QUALITY_POLICY or result.get('qualityComplete') is not True
            or result.get('growingGrid') is True and (result.get('plainRecovery') or {}).get('policy')!=PLAIN_RECOVERY_POLICY))


def validate_track(payload):
    if not isinstance(payload, dict) or set(payload) not in ({"track"},{"track","playback"}):
        raise ValueError("metadata-only")
    track = payload["track"]
    if not isinstance(track, dict) or set(track) not in ({"provider", "id", "title", "artist", "duration"}, {"provider", "id", "title", "artist", "duration", "source"}):
        raise ValueError("invalid-track")
    if track["provider"] != "yandex" or not isinstance(track["id"], str) or not re.fullmatch(r"[0-9]{1,20}", track["id"]):
        raise ValueError("unsupported-source")
    if any(not isinstance(track[k], str) or not 0 < len(track[k]) <= 300 for k in ("title", "artist")):
        raise ValueError("invalid-title")
    if not isinstance(track["duration"], (int, float)) or not math.isfinite(track["duration"]) or not 1 < track["duration"] <= 900:
        raise ValueError("invalid-duration")
    if 'source' in track:validate_source(track['source'])
    if 'playback' in payload:
        playback=payload['playback']
        if not isinstance(playback,dict) or set(playback)!={'position','playing'} or not isinstance(playback['playing'],bool):raise ValueError('invalid-playback')
        position=playback['position']
        if isinstance(position,bool) or not isinstance(position,(int,float)) or not math.isfinite(position) or not 0<=position<=track['duration']:raise ValueError('invalid-position')
    return track


def playback_position(key):
    with ENQUEUE:value=PLAYBACK.get(key)
    if value is None:return 0.
    position,playing,when,duration=value
    return min(duration,position+(time.monotonic()-when if playing else 0))


def live_playback_keys():
    now=time.monotonic()
    with ENQUEUE:return {key for key,(_,playing,when,_) in PLAYBACK.items() if playing and now-when<20}


def key_for(track):
    identity=[MODEL_REVISION, track["provider"], track["id"], round(track["duration"], 2)]
    if 'source' in track:identity.append(track['source'])
    return hashlib.sha256(canonical(identity).encode()).hexdigest()


@contextmanager
def database():
    db = sqlite3.connect(DATA / "resolved.sqlite", timeout=5)
    db.execute("PRAGMA journal_mode=WAL")
    try:
        with db:
            yield db
    finally:
        db.close()


with database() as db:
    db.execute("CREATE TABLE IF NOT EXISTS tracks (key TEXT PRIMARY KEY, status TEXT, result TEXT, updated REAL)")
    db.execute("UPDATE tracks SET status='interrupted' WHERE status IN ('queued','running')")
    # Source acquisition can recover after the fallback-source upgrade.
    for key,result in db.execute("SELECT key,result FROM tracks WHERE status='unavailable'").fetchall():
        if json.loads(result or '{}').get('reason') in ('NotFoundError','lyrics-unavailable'):
            db.execute("UPDATE tracks SET status='interrupted',updated=0 WHERE key=?",(key,))


def snapshot(key):
    with database() as db:
        row = db.execute("SELECT status,result FROM tracks WHERE key=?", (key,)).fetchone()
    if not row:
        return None
    refreshing = key in REFRESHING
    revision = hashlib.sha256(canonical([row,refreshing]).encode()).hexdigest()[:16]
    return {"key": key, "status": row[0], "revision": revision, "refreshing":refreshing, "result": json.loads(row[1]) if row[1] else None}


def save_result(key, status, result):
    with CHANGED:
        with database() as db:
            db.execute("UPDATE tracks SET status=?,result=?,updated=? WHERE key=?", (status, canonical(result), time.time(), key))
        CHANGED.notify_all()


def wait_for_result(key, after, seconds):
    # No database connection or enqueue lock is held while a request waits.
    if not WAITERS.acquire(blocking=False):
        return snapshot(key)
    try:
        deadline = time.monotonic() + seconds
        with CHANGED:
            while True:
                result = snapshot(key)
                remaining = deadline - time.monotonic()
                if result is None or result["revision"] != after or (result["status"] not in ("queued", "running") and not result["refreshing"]) or remaining <= 0:
                    return result
                CHANGED.wait(remaining)
    finally:
        WAITERS.release()


def process_job(processor, key, track, refresh=False, checkpoint=lambda **kwargs:None, managed=False,continuation=None,elapsed=0.,first_partial=None):
    """A cache upgrade leaves the last ready recording readable until success."""
    deferred=False;reuse_kind=None
    try:
        if not managed:STATE["running"]=True
        STATE["error"]=None
        if not refresh:
            with database() as db:
                db.execute("UPDATE tracks SET status='running' WHERE key=?", (key,))
        before = time.monotonic()
        last_published = None
        def publish(partial):
            nonlocal last_published, first_partial
            if refresh and partial.get('qualityPolicy')!=QUALITY_POLICY:
                return
            now = time.monotonic()
            # The first follow-up often contains the next audible line.
            interval = .35 if key in live_playback_keys() and now-before < 8 else 1.5
            if last_published is not None and now-last_published < interval:
                return
            if first_partial is None:
                first_partial = partial.get('firstPartialSeconds') if reuse_kind else round(elapsed+now-before, 3)
            last_published = now
            save_result(key, "ready" if refresh else "running", {**partial, "model": MODEL_REVISION, "track": track, "firstPartialSeconds": first_partial})
            checkpoint(delivered=True)
        if continuation is not None:
            if not isinstance(continuation,RefinementContinuation):continuation=processor.restore_refinement(track,continuation)
            reuse_kind='repair' if continuation.cache_repair else None
            result=continuation.advance(checkpoint,processor.playback)
        else:
            cached=snapshot(key) if refresh else None
            resolve_cached=getattr(processor,'resolve_cached',None)
            result=resolve_cached(track,cached['result'],publish) if resolve_cached is not None and cached and cached['result'] else processor.resolve(track,publish)
            reuse_kind='repair' if isinstance(result,RefinementContinuation) and result.cache_repair else result.pop('_cacheReuseKind',None) if isinstance(result,dict) else None
        duration=elapsed+time.monotonic()-before
        if continuation is None and not reuse_kind:
            baseline=result.result if isinstance(result,RefinementContinuation) else result
            baseline['firstPassSeconds']=round(duration,3)
        if isinstance(result,RefinementContinuation):
            publish(result.snapshot());deferred=True
            return result,duration,first_partial
        result.update(model=MODEL_REVISION,track=track)
        result['cacheRepairSeconds' if reuse_kind=='repair' else 'cacheCheckSeconds' if reuse_kind else 'computeSeconds']=round(duration,3)
        if first_partial is not None:
            result["firstPartialSeconds"] = first_partial
        STATE["modelReady"] = processor.aligner is not None or processor.phonetic_model is not None
        save_result(key, "ready", result)
    except Exception as error:
        code = str(error) if isinstance(error, SourceUnavailable) else type(error).__name__
        STATE["error"] = code
        if continuation is not None:
            old=snapshot(key)
            if old and old['result']:
                save_result(key,'ready',{**old['result'],'qualityComplete':False,'refinementError':code})
        elif not refresh:
            save_result(key, "unavailable", {"reason": code, "track": track, "model": MODEL_REVISION})
        else:
            # Keep the previous words and add a cooldown for optional background retry.
            with database() as db:
                db.execute("UPDATE tracks SET updated=? WHERE key=?", (time.time(),key))
    finally:
        if not managed:STATE["running"] = False
        if not deferred:
            with ENQUEUE:REFRESHING.discard(key)
        with CHANGED:
            CHANGED.notify_all()


def worker(stop_event=None):
    if os.name == "nt":
        import ctypes
        kernel = ctypes.windll.kernel32
        kernel.SetPriorityClass(kernel.GetCurrentProcess(), 0x4000)
    resources={}
    initial_refreshes=0
    gate=CooperativeGate()
    capacity=threading.BoundedSemaphore(4)
    backlog=RefinementBacklog(DATA/'refinement')
    with database() as db:
        for key in backlog.keys():
            row=db.execute('SELECT status,result FROM tracks WHERE key=?',(key,)).fetchone()
            value=json.loads(row[1] or '{}') if row else {}
            if row and row[0]=='ready' and value.get('qualityComplete') is True and value.get('model')==MODEL_REVISION and value.get('qualityPolicy')==QUALITY_POLICY and value.get('wordPolicy')==WORD_POLICY:
                backlog.discard(key)
            elif row:db.execute("UPDATE tracks SET status='running' WHERE key=? AND status='interrupted'",(key,))
            else:
                entry=backlog.read(key);work=RefinementContinuation.restore(None,None,entry['work'])
                value={**work.snapshot(),'model':MODEL_REVISION,'track':entry['track'],'firstPartialSeconds':entry['firstPartial']}
                db.execute("INSERT INTO tracks VALUES (?,'running',?,?)",(key,canonical(value),time.time()))
    with ENQUEUE:REFRESHING.update(backlog.refreshing_keys())
    STATE['pendingRefinements']=len(backlog);STATE['running']=bool(len(backlog))
    progress=lambda phase:STATE.update(phase=phase)
    processor = TrackProcessor(ROOT,progress,retry_allowed=lambda:JOBS.empty(),resources=resources)
    try:
        STATE["phase"]="warmup"
        processor.warmup()
        STATE["modelReady"]=processor.aligner is not None
    except Exception as error:
        STATE["error"]="warmup-"+type(error).__name__
    STATE["phase"]="idle"
    def quiet():
        enabled,seconds=IDLE_LIBRARY.config()
        return enabled and time.monotonic()-LAST_CLIENT_REQUEST>=seconds and JOBS.empty() and not live_playback_keys()
    def run(key,track,refresh,entry=None,idle=False):
        nonlocal initial_refreshes
        try:
            priority=3 if IDLE_LIBRARY.is_background(key) else (1 if key in live_playback_keys() else 2) if entry else 2 if refresh else 0
            with gate.acquire(priority) as permit:
                def checkpoint(**kwargs):
                    # Release the acoustic permit while the library is parked.
                    # Client requests can promote this same recording in place.
                    if IDLE_LIBRARY.is_background(key):permit.priority=3
                    if IDLE_LIBRARY.is_background(key) and not quiet():
                        def park():
                            while IDLE_LIBRARY.is_background(key) and not quiet():
                                if stop_event is not None and stop_event.wait(.2):raise RuntimeError('service-stopping')
                                if stop_event is None:time.sleep(.2)
                        permit.source_call(park)
                    if not IDLE_LIBRARY.is_background(key) and permit.priority==3:permit.priority=0
                    permit.checkpoint(**kwargs)
                checkpoint()
                task=TrackProcessor(ROOT,progress,retry_allowed=lambda:JOBS.empty() and not gate.has_fresh_waiter(),
                    resources=resources,checkpoint=checkpoint,refinement_enabled=refinement_enabled(),background=permit.background,playback=lambda:playback_position(key),incremental_refinement=True,defer_refinement=True,source_call=permit.source_call)
                if entry:progress('refine')
                outcome=process_job(task,key,track,refresh,checkpoint=checkpoint,managed=True,
                    continuation=entry['work'] if entry else None,elapsed=entry['elapsed'] if entry else 0.,first_partial=entry['firstPartial'] if entry else None)
                if outcome is not None:
                    work,elapsed,first_partial=outcome
                    backlog.put(key,track,refresh,work,elapsed,first_partial)
                    with JOBS.not_empty:JOBS.not_empty.notify_all()
                else:
                    current=snapshot(key)
                    error=(current['result'] or {}).get('refinementError') if current else None
                    if error in ('checkpoint-source-changed','checkpoint-grid-changed','KeyError'):backlog.quarantine(key,error)
                    elif not error:backlog.discard(key)
        except Exception as error:
            STATE['error']='checkpoint-'+type(error).__name__
            current=snapshot(key)
            if current and current['result']:save_result(key,'ready',{**current['result'],'qualityComplete':False,'refinementError':STATE['error']})
        finally:
            with ENQUEUE:
                if refresh and entry is None:initial_refreshes-=1
                STATE["activeJobs"]-=1
                STATE['pendingRefinements']=len(backlog)
                STATE['refinementResidentBytes']=backlog.resident_bytes()
                refiner=resources.get('refiner')
                STATE['acousticModelLoading']=bool(refiner and refiner.loading)
                STATE['acousticModelReady']=bool(refiner and refiner.loaded is not None)
                STATE["running"]=STATE["activeJobs"]>0 or bool(len(backlog)) or not JOBS.empty()
                if not STATE['running']:STATE['phase']='idle'
            if entry is None and not idle:JOBS.task_done()
            capacity.release()
            with JOBS.not_empty:JOBS.not_empty.notify_all()
    with ThreadPoolExecutor(max_workers=4,thread_name_prefix="timing-request") as pool:
        while stop_event is None or not stop_event.is_set():
            if not capacity.acquire(timeout=.25):continue
            entry=None
            try:key,track,refresh=JOBS.get_admissible(allow_refresh=initial_refreshes==0)
            except queue.Empty:
                refiner=resources.get('refiner')
                if refiner is not None and refiner.loading:
                    # The loader does not occupy an acoustic slot. Keep queued
                    # continuations intact while fresh first passes are admitted.
                    capacity.release()
                    with JOBS.not_empty:
                        if not JOBS._has_admissible(initial_refreshes == 0):JOBS.not_empty.wait(.1)
                    continue
                live=live_playback_keys()
                entry=backlog.take(lambda key:key in live)
                if entry is not None:key,track,refresh=entry['key'],entry['track'],entry['refresh']
                else:
                    # Only one speculative recording, never ahead of real work.
                    if STATE['activeJobs']==0 and quiet():
                        def eligible(track):
                            with database() as db:row=db.execute('SELECT status,updated FROM tracks WHERE key=?',(key_for(track),)).fetchone()
                            return row is None or row[0] not in ('ready','queued','running') and time.time()-row[1]>=86400
                        track=IDLE_LIBRARY.next_track(eligible)
                        STATE['idleLibrary']=IDLE_LIBRARY.status()
                        if track is not None:
                            key=key_for(track)
                            with ENQUEUE,database() as db:
                                # Recheck after asynchronous metadata retrieval.
                                if time.monotonic()-LAST_CLIENT_REQUEST>=IDLE_LIBRARY.config()[1] and JOBS.empty() and db.execute('SELECT 1 FROM tracks WHERE key=? AND status IN (\'ready\',\'queued\',\'running\')',(key,)).fetchone() is None:
                                    IDLE_LIBRARY.claim(key)
                                    db.execute("INSERT OR REPLACE INTO tracks VALUES (?,'queued',NULL,?)",(key,time.time()))
                                    IDLE_LIBRARY.consumed(track)
                                    STATE['activeJobs']+=1;STATE['running']=True
                                    pool.submit(run,key,track,False,None,True)
                                    continue
                    capacity.release()
                    with JOBS.not_empty:
                        # A queued cache check may be inadmissible while another
                        # source request is in flight. Wait for its completion
                        # or a fresh track instead of spinning on a nonempty heap.
                        if not len(backlog) and not JOBS._has_admissible(initial_refreshes == 0):
                            JOBS.not_empty.wait(.1)
                    continue
            with ENQUEUE:
                if refresh and entry is None:initial_refreshes+=1
                STATE["activeJobs"]+=1
                STATE['pendingRefinements']=len(backlog)
                STATE["running"]=True
            pool.submit(run,key,track,refresh,entry)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    def log_message(self, *args):
        pass
    def reply(self, code, body):
        raw = canonical(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(raw)))
        self.send_header("Cache-Control", "no-store")
        self.send_header("Connection", "close")
        self.close_connection=True
        try:
            self.end_headers()
            self.wfile.write(raw)
        except (ConnectionError, TimeoutError):
            # A song change normally cancels the previous long-poll connection.
            pass
    def do_GET(self):
        if self.path != "/health":
            return self.reply(404, {"error": "not-found"})
        return self.reply(200, {"ok": True, "protocol": "metadata-only-v1", "wordPolicy":WORD_POLICY,"scheduler":SCHEDULER_REVISION,"refinementScheduler":REFINEMENT_SCHEDULER,"qualityPolicy":QUALITY_POLICY,"refinementEnabled":refinement_enabled(), "sourceReady": (DATA/"yandex-auth.json").is_file(), "queued": JOBS.qsize(), **STATE,"idleLibrary":IDLE_LIBRARY.status()})
    def do_POST(self):
        global LAST_CLIENT_REQUEST
        self.connection.settimeout(10)
        path = urlsplit(self.path)
        if path.path not in ("/v1/resolve","/v1/devices/register"):
            return self.reply(404, {"error": "not-found"})
        try:
            query = parse_qs(path.query, keep_blank_values=True, strict_parsing=True)
            after, wait = "", 0
            if query:
                if path.path != "/v1/resolve" or set(query) != {"after", "wait"} or any(len(values)!=1 for values in query.values()):
                    raise ValueError()
                after = query["after"][0]
                wait = int(query["wait"][0])
                if not re.fullmatch(r"[a-f0-9]{16}", after) or not 1 <= wait <= 12:
                    raise ValueError()
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= 4096:
                return self.reply(413, {"error": "request-size"})
            body=self.rfile.read(length)
            if len(body)!=length:return self.reply(400,{"error":"incomplete-request"})
            payload=json.loads(body)
            if path.path=="/v1/devices/register":
                if not isinstance(payload,dict) or set(payload)!={"publicKey"} or not isinstance(payload["publicKey"],str):raise ValueError()
                public_key=base64.b64decode(payload["publicKey"],validate=True)
                device=DEVICES.authenticate("POST",self.path,self.headers,body,self.client_address[0],public_key)
                return self.reply(200,{"deviceId":device,"status":"active"})
            device=DEVICES.authenticate("POST",self.path,self.headers,body,self.client_address[0])
            track = validate_track(payload)
            key = key_for(track)
            with ENQUEUE, database() as db:
                LAST_CLIENT_REQUEST=time.monotonic()
                IDLE_LIBRARY.promote(key)
                if 'playback' in payload:
                    if len(PLAYBACK)>=1024 and key not in PLAYBACK:PLAYBACK.pop(next(iter(PLAYBACK)))
                    PLAYBACK[key]=(payload['playback']['position'],payload['playback']['playing'],time.monotonic(),track['duration'])
                row = db.execute("SELECT status,result,updated FROM tracks WHERE key=?", (key,)).fetchone()
                if row and (row[0] in ("ready", "queued", "running") or time.time()-row[2] < 120):
                    existing = True
                    if row[0]=="ready" and key not in REFRESHING and time.time()-row[2]>=120 and not JOBS.full() and needs_upgrade(json.loads(row[1] or "{}")):
                        try:
                            DEVICES.allow_computation(device,self.client_address[0])
                        except AccessDenied:
                            pass  # Reading an old ready result never requires computation quota.
                        else:
                            REFRESHING.add(key)
                            try:
                                JOBS.put_nowait((key,track,True))
                            except queue.Full:
                                REFRESHING.discard(key)
                else:
                    existing = False
                    if JOBS.full():
                        return self.reply(429, {"status": "busy"})
                    DEVICES.allow_computation(device,self.client_address[0])
                    db.execute("INSERT OR REPLACE INTO tracks VALUES (?,'queued',NULL,?)", (key, time.time()))
            if existing:
                return self.reply(200, wait_for_result(key, after, wait) if wait else snapshot(key))
            try:
                JOBS.put_nowait((key, track, False))
            except queue.Full:
                with database() as db:
                    db.execute("UPDATE tracks SET status='interrupted' WHERE key=?", (key,))
                return self.reply(429, {"status": "busy"})
            return self.reply(202, snapshot(key))
        except AccessDenied as error:
            return self.reply(error.status,{"error":error.code})
        except (ValueError, KeyError, TypeError, OverflowError):
            return self.reply(400, {"error": "metadata-only-request-required"})


if __name__ == "__main__":
    threading.Thread(target=worker, daemon=True).start()
    ThreadingHTTPServer(("127.0.0.1", 8916), Handler).serve_forever()
