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
from alignment import MODEL_REVISION, canonical
from provider import TrackProcessor, SourceUnavailable
from device_auth import DeviceRegistry, AccessDenied
import base64

ROOT = Path(os.environ.get("OSTROVOK_TIMING_ROOT", str(Path(__file__).resolve().parent)))
DATA = ROOT / "data"
DATA.mkdir(exist_ok=True)
DEVICES = DeviceRegistry(DATA)
JOBS = queue.Queue(maxsize=4)
ENQUEUE = threading.Lock()
STATE = {"running": False, "modelReady": False, "error": None}


def validate_track(payload):
    if not isinstance(payload, dict) or set(payload) != {"track"}:
        raise ValueError("metadata-only")
    track = payload["track"]
    if not isinstance(track, dict) or set(track) != {"provider", "id", "title", "artist", "duration"}:
        raise ValueError("invalid-track")
    if track["provider"] != "yandex" or not isinstance(track["id"], str) or not re.fullmatch(r"[0-9]{1,20}", track["id"]):
        raise ValueError("unsupported-source")
    if any(not isinstance(track[k], str) or not 0 < len(track[k]) <= 300 for k in ("title", "artist")):
        raise ValueError("invalid-title")
    if not isinstance(track["duration"], (int, float)) or not math.isfinite(track["duration"]) or not 1 < track["duration"] <= 900:
        raise ValueError("invalid-duration")
    return track


def key_for(track):
    return hashlib.sha256(canonical([MODEL_REVISION, track["provider"], track["id"], round(track["duration"], 2)]).encode()).hexdigest()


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


def worker():
    if os.name == "nt":
        import ctypes
        kernel = ctypes.windll.kernel32
        kernel.SetPriorityClass(kernel.GetCurrentProcess(), 0x4000)
    processor = TrackProcessor(ROOT,lambda phase:STATE.update(phase=phase))
    while True:
        key, track = JOBS.get()
        try:
            STATE.update(running=True, error=None)
            with database() as db:
                db.execute("UPDATE tracks SET status='running' WHERE key=?", (key,))
            before = time.monotonic()
            result = processor.resolve(track)
            result.update(model=MODEL_REVISION, track=track, computeSeconds=round(time.monotonic()-before, 3))
            STATE["modelReady"] = processor.aligner is not None
            with database() as db:
                db.execute("UPDATE tracks SET status='ready',result=?,updated=? WHERE key=?", (canonical(result), time.time(), key))
        except Exception as error:
            code = str(error) if isinstance(error, SourceUnavailable) else type(error).__name__
            STATE["error"] = code
            with database() as db:
                db.execute("UPDATE tracks SET status='unavailable',result=?,updated=? WHERE key=?", (canonical({"reason": code}), time.time(), key))
        finally:
            STATE["running"] = False
            JOBS.task_done()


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
        self.end_headers()
        self.close_connection=True
        self.wfile.write(raw)
    def do_GET(self):
        if self.path != "/health":
            return self.reply(404, {"error": "not-found"})
        return self.reply(200, {"ok": True, "protocol": "metadata-only-v1", "sourceReady": (DATA/"yandex-auth.json").is_file(), "queued": JOBS.qsize(), **STATE})
    def do_POST(self):
        self.connection.settimeout(10)
        if self.path not in ("/v1/resolve","/v1/devices/register"):
            return self.reply(404, {"error": "not-found"})
        try:
            length = int(self.headers.get("Content-Length", "0"))
            if not 0 < length <= 4096:
                return self.reply(413, {"error": "request-size"})
            body=self.rfile.read(length)
            if len(body)!=length:return self.reply(400,{"error":"incomplete-request"})
            payload=json.loads(body)
            if self.path=="/v1/devices/register":
                if not isinstance(payload,dict) or set(payload)!={"publicKey"} or not isinstance(payload["publicKey"],str):raise ValueError()
                public_key=base64.b64decode(payload["publicKey"],validate=True)
                device=DEVICES.authenticate("POST",self.path,self.headers,body,self.client_address[0],public_key)
                return self.reply(200,{"deviceId":device,"status":"active"})
            device=DEVICES.authenticate("POST",self.path,self.headers,body,self.client_address[0])
            track = validate_track(payload)
            key = key_for(track)
            with ENQUEUE, database() as db:
                row = db.execute("SELECT status,result,updated FROM tracks WHERE key=?", (key,)).fetchone()
                if row and (row[0] in ("ready", "queued", "running") or time.time()-row[2] < 120):
                    return self.reply(200, {"key": key, "status": row[0], "result": json.loads(row[1]) if row[1] else None})
                if JOBS.full():
                    return self.reply(429, {"status": "busy"})
                DEVICES.allow_computation(device,self.client_address[0])
                db.execute("INSERT OR REPLACE INTO tracks VALUES (?,'queued',NULL,?)", (key, time.time()))
            try:
                JOBS.put_nowait((key, track))
            except queue.Full:
                with database() as db:
                    db.execute("UPDATE tracks SET status='interrupted' WHERE key=?", (key,))
                return self.reply(429, {"status": "busy"})
            return self.reply(202, {"key": key, "status": "queued"})
        except AccessDenied as error:
            return self.reply(error.status,{"error":error.code})
        except (ValueError, KeyError, TypeError, OverflowError):
            return self.reply(400, {"error": "metadata-only-request-required"})


if __name__ == "__main__":
    threading.Thread(target=worker, daemon=True).start()
    ThreadingHTTPServer(("127.0.0.1", 8916), Handler).serve_forever()
