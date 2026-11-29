import importlib
import json
import os
import tempfile
import threading
import unittest
import urllib.error
import urllib.request
import base64
import hashlib
import secrets
import time
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec
from device_auth import signing_message


class Signer:
    def __init__(self):
        self.key=ec.generate_private_key(ec.SECP256R1())
        self.public=self.key.public_key().public_bytes(serialization.Encoding.DER,serialization.PublicFormat.SubjectPublicKeyInfo)
        self.id=hashlib.sha256(self.public).hexdigest()
    def headers(self,path,body,stamp=None,nonce=None):
        stamp=str(int(time.time()) if stamp is None else stamp);nonce=nonce or secrets.token_hex(16)
        signature=self.key.sign(signing_message("POST",path,stamp,nonce,body),ec.ECDSA(hashes.SHA256()))
        return {"X-Ostrovok-Device":self.id,"X-Ostrovok-Time":stamp,"X-Ostrovok-Nonce":nonce,"X-Ostrovok-Signature":base64.b64encode(signature).decode()}


class MetadataApi(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.TemporaryDirectory()
        os.environ["OSTROVOK_TIMING_ROOT"] = cls.temp.name
        cls.api = importlib.import_module("metadata_server")
        cls.server = cls.api.ThreadingHTTPServer(("127.0.0.1", 0), cls.api.Handler)
        cls.thread = threading.Thread(target=cls.server.serve_forever, daemon=True)
        cls.thread.start()
        cls.url = "http://127.0.0.1:" + str(cls.server.server_port)
        cls.track = {"provider": "yandex", "id": "123", "title": "Song", "artist": "Artist", "duration": 90.0}
        cls.signer=Signer()
        raw=json.dumps({"publicKey":base64.b64encode(cls.signer.public).decode()}).encode()
        cls.send_raw("/v1/devices/register",raw,cls.signer.headers("/v1/devices/register",raw))

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()
        cls.thread.join()
        cls.temp.cleanup()

    @classmethod
    def send_raw(cls,path,raw,headers):
        request = urllib.request.Request(cls.url+path,data=raw,headers=headers)
        try:
            with urllib.request.urlopen(request) as response:
                return response.status, json.load(response)
        except urllib.error.HTTPError as response:
            with response:
                return response.code, json.load(response)

    def post(self,body,authorized=True):
        raw=json.dumps(body).encode()
        return self.send_raw("/v1/resolve",raw,self.signer.headers("/v1/resolve",raw) if authorized else {})

    def test_signatures_cannot_be_replayed_or_reused_for_changed_content(self):
        raw=json.dumps({"track":self.track}).encode()
        headers=self.signer.headers("/v1/resolve",raw)
        self.assertIn(self.send_raw("/v1/resolve",raw,headers)[0],(200,202))
        self.assertEqual(self.send_raw("/v1/resolve",raw,headers)[0],401)
        self.assertEqual(self.send_raw("/v1/resolve",raw+b" ",self.signer.headers("/v1/resolve",raw))[0],401)

    def test_unknown_device_and_expired_signatures_are_rejected(self):
        raw=json.dumps({"track":self.track}).encode()
        self.assertEqual(self.send_raw("/v1/resolve",raw,Signer().headers("/v1/resolve",raw))[0],401)
        self.assertEqual(self.send_raw("/v1/resolve",raw,self.signer.headers("/v1/resolve",raw,stamp=int(time.time())-300))[0],401)

    def test_revoked_device_cannot_reregister(self):
        signer=Signer();raw=json.dumps({"publicKey":base64.b64encode(signer.public).decode()}).encode();path="/v1/devices/register"
        self.assertEqual(self.send_raw(path,raw,signer.headers(path,raw))[0],200)
        self.api.DEVICES.revoke(signer.id)
        self.assertEqual(self.send_raw(path,raw,signer.headers(path,raw))[0],403)

    def test_hardware_identifier_alone_is_not_a_key(self):
        self.assertEqual(self.send_raw("/v1/resolve",b"{}",{"Authorization":"Bearer "+self.signer.id})[0],401)

    def test_csharp_signatures_match_the_server_protocol(self):
        path=os.environ.get("OSTROVOK_DEVICE_FIXTURE")
        if not path:self.skipTest("C# fixture not supplied")
        from pathlib import Path
        sample=json.loads(Path(path).read_text(encoding="utf-8"))
        # Freeze authentication time to fixture creation, allowing offline protocol verification.
        old=self.api.DEVICES.clock
        self.api.DEVICES.clock=lambda:float(sample["headers"]["X-Ostrovok-Time"])
        try:
            registration=sample["registration"]
            self.assertEqual(self.send_raw("/v1/devices/register",base64.b64decode(registration["body"]),registration["headers"])[0],200)
            self.assertIn(self.send_raw("/v1/resolve",base64.b64decode(sample["body"]),sample["headers"])[0],(200,202))
        finally:self.api.DEVICES.clock=old

    def test_rejects_audio_and_lyrics_even_in_authenticated_requests(self):
        for field in ("audio", "lyrics", "url", "access_token"):
            self.assertEqual(self.post({"track": self.track, field: "forbidden"})[0], 400)
            self.assertEqual(self.post({"track": {**self.track, field: "forbidden"}})[0], 400)

    def test_requires_api_authorization(self):
        self.assertEqual(self.post({"track": self.track}, False)[0], 401)

    def test_deduplicates_processing_requests(self):
        initial_size=self.api.JOBS.qsize()
        first = self.post({"track": self.track})
        second = self.post({"track": {**self.track, "title": "SONG"}})
        self.assertEqual(first[0], 202)
        self.assertEqual(second[0], 200)
        self.assertEqual(first[1]["key"], second[1]["key"])
        self.assertEqual(self.api.JOBS.qsize(), initial_size+1)

    def test_returns_cached_result_without_model_or_download(self):
        track = {**self.track, "id": "456"}
        key = self.api.key_for(track)
        with self.api.database() as db:
            db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)", (key, json.dumps({"lines": [{"start": 1, "end": 2, "text": "Hello", "words": [{"seconds": 1, "endSeconds": 1.5, "start": 0, "length": 5}]}]})))
        size = self.api.JOBS.qsize()
        status, result = self.post({"track": track})
        self.assertEqual((status, result["status"]), (200, "ready"))
        self.assertEqual(self.api.JOBS.qsize(), size)

    def test_identifies_different_recording_durations(self):
        self.assertNotEqual(self.api.key_for(self.track), self.api.key_for({**self.track, "duration": 95}))


if __name__ == "__main__":
    unittest.main()
