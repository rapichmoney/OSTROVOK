"""Installation-key registration and signed requests. A device ID is not a secret."""
import base64
import hashlib
import re
import sqlite3
import threading
import time
from contextlib import contextmanager
from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec


class AccessDenied(Exception):
    def __init__(self, code="unauthorized", status=401):
        self.code, self.status = code, status


def signing_message(method, path, timestamp, nonce, body):
    return ("OSTROVOK-DEVICE-1\n"+method+"\n"+path+"\n"+timestamp+"\n"+nonce+"\n"+hashlib.sha256(body).hexdigest()).encode("utf-8")


class DeviceRegistry:
    def __init__(self, data, clock=time.time):
        self.path = data / "devices.sqlite"
        self.clock = clock
        self.lock = threading.Lock()
        with self.db() as db:
            db.execute("CREATE TABLE IF NOT EXISTS devices (id TEXT PRIMARY KEY, public_key BLOB, revoked INTEGER NOT NULL DEFAULT 0, created REAL, seen REAL)")
            db.execute("CREATE TABLE IF NOT EXISTS nonces (device TEXT, nonce TEXT, created REAL, PRIMARY KEY(device,nonce))")
            db.execute("CREATE INDEX IF NOT EXISTS nonce_age ON nonces(created)")
            db.execute("CREATE TABLE IF NOT EXISTS limits (scope TEXT, bucket INTEGER, amount INTEGER, PRIMARY KEY(scope,bucket))")

    @contextmanager
    def db(self):
        db = sqlite3.connect(self.path, timeout=5)
        db.execute("PRAGMA journal_mode=WAL")
        try:
            with db:
                yield db
        finally:
            db.close()

    @staticmethod
    def _limit(db, scope, now, seconds, maximum):
        bucket = int(now // seconds)
        row = db.execute("SELECT amount FROM limits WHERE scope=? AND bucket=?", (scope, bucket)).fetchone()
        if row and row[0] >= maximum:
            raise AccessDenied("rate-limited", 429)
        db.execute("INSERT INTO limits VALUES (?,?,1) ON CONFLICT(scope,bucket) DO UPDATE SET amount=amount+1", (scope, bucket))

    def authenticate(self, method, path, headers, body, address, public_key=None):
        now = self.clock()
        # Count failed attempts as well as successful requests.
        with self.lock,self.db() as db:
            self._limit(db,"requests-ip:"+address,now,60,120)
        device = headers.get("X-Ostrovok-Device", "")
        stamp = headers.get("X-Ostrovok-Time", "")
        nonce = headers.get("X-Ostrovok-Nonce", "")
        signature = headers.get("X-Ostrovok-Signature", "")
        if not re.fullmatch(r"[0-9a-f]{64}", device) or not re.fullmatch(r"[0-9]{10,12}", stamp) or not re.fullmatch(r"[0-9a-f]{32}", nonce) or len(signature)>128:
            raise AccessDenied()
        if abs(int(stamp)-now)>90:
            raise AccessDenied("clock-skew")
        with self.lock, self.db() as db:
            row = db.execute("SELECT public_key,revoked FROM devices WHERE id=?", (device,)).fetchone()
            if row and row[1]:
                raise AccessDenied("device-revoked", 403)
            raw_key = row[0] if row else public_key
            if not raw_key or len(raw_key)>200 or hashlib.sha256(raw_key).hexdigest()!=device or public_key is not None and public_key!=raw_key:
                raise AccessDenied()
            try:
                key = serialization.load_der_public_key(raw_key)
                if not isinstance(key,ec.EllipticCurvePublicKey) or not isinstance(key.curve,ec.SECP256R1):
                    raise AccessDenied()
                key.verify(base64.b64decode(signature,validate=True), signing_message(method,path,stamp,nonce,body), ec.ECDSA(hashes.SHA256()))
            except (ValueError,InvalidSignature):
                raise AccessDenied()
            self._limit(db,"requests-device:"+device,now,60,60)
            if not row:
                self._limit(db,"registrations-ip:"+address,now,86400,10)
                self._limit(db,"registrations-global",now,86400,1000)
                if db.execute("SELECT COUNT(*) FROM devices").fetchone()[0]>=10000:
                    raise AccessDenied("registration-capacity",429)
                db.execute("INSERT INTO devices VALUES (?,?,0,?,?)",(device,raw_key,now,now))
            db.execute("DELETE FROM nonces WHERE created<?",(now-180,))
            if not db.execute("INSERT OR IGNORE INTO nonces VALUES (?,?,?)",(device,nonce,now)).rowcount:
                raise AccessDenied("replayed-request")
            db.execute("DELETE FROM limits WHERE bucket < ? AND scope LIKE 'requests-%'",(int(now//60)-2,))
            db.execute("DELETE FROM limits WHERE bucket < ? AND scope LIKE 'compute-%'",(int(now//3600)-48,))
            db.execute("DELETE FROM limits WHERE bucket < ? AND scope LIKE 'registrations-%'",(int(now//86400)-7,))
            db.execute("UPDATE devices SET seen=? WHERE id=?",(now,device))
        return device

    def allow_computation(self, device, address):
        with self.lock, self.db() as db:
            now=self.clock()
            self._limit(db,"compute-device:"+device,now,3600,60)
            self._limit(db,"compute-ip:"+address,now,3600,120)

    def revoke(self, device, revoked=True):
        with self.lock, self.db() as db:
            return db.execute("UPDATE devices SET revoked=? WHERE id=?",(int(revoked),device)).rowcount==1
