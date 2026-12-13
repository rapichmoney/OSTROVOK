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
import sqlite3
import time
from concurrent.futures import ThreadPoolExecutor
from unittest.mock import patch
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
    def test_restart_preserves_negative_cache_and_only_interrupts_pending_work(self):
        cases = [('missing', 'unavailable', '{"reason":"lyrics-unavailable"}', 101),
                 ('absent', 'unavailable', '{"reason":"NotFoundError"}', 102),
                 ('ready', 'ready', '{}', 103),
                 ('waiting', 'queued', None, 104),
                 ('partial', 'running', '{}', 105)]
        db = sqlite3.connect(':memory:')
        self.addCleanup(db.close)
        self.api.initialize_tracks(db)
        db.executemany('INSERT INTO tracks VALUES (?,?,?,?)', cases)
        for _ in range(2):
            self.api.initialize_tracks(db)
            self.assertEqual(db.execute('SELECT * FROM tracks ORDER BY updated').fetchall(),
                             cases[:3] + [('waiting','interrupted',None,104),
                                          ('partial','interrupted','{}',105)])
        self.assertNotEqual(self.api.key_for(self.track),
                            self.api.key_for(dict(self.track, source='alternate')))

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

    def test_playback_metadata_updates_priority_without_changing_recording_identity(self):
        track={**self.track,'id':'1801'}
        status,first=self.post({'track':track,'playback':{'position':10.,'playing':False}})
        size=self.api.JOBS.qsize()
        self.assertIn(status,(200,202));self.assertEqual(self.api.playback_position(first['key']),10.)
        status,second=self.post({'track':track,'playback':{'position':30.,'playing':True}})
        self.assertEqual(first['key'],second['key']);self.assertEqual(self.api.JOBS.qsize(),size)
        self.assertTrue(30<=self.api.playback_position(first['key'])<31)
        for playback in ({'position':-1,'playing':True},{'position':100,'playing':True},{'position':float('nan'),'playing':True},
                         {'position':True,'playing':True},{'position':3.,'playing':'yes'},{'position':3.,'playing':True,'audio':'forbidden'}):
            self.assertEqual(self.post({'track':track,'playback':playback})[0],400)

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
            db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)", (key, json.dumps({"wordPolicy":self.api.WORD_POLICY,"lines": [{"start": 1, "end": 2, "text": "Hello", "words": [{"seconds": 1, "endSeconds": 1.5, "start": 0, "length": 5}]}]})))
        size = self.api.JOBS.qsize()
        status, result = self.post({"track": track})
        self.assertEqual((status, result["status"]), (200, "ready"))
        self.assertEqual(self.api.JOBS.qsize(), size)

    def test_quality_upgrade_targets_only_supported_cached_languages(self):
        result={'wordPolicy':self.api.WORD_POLICY,'language':'ru'}
        with patch.object(self.api,'refinement_enabled',return_value=False):self.assertFalse(self.api.needs_upgrade(result))
        with patch.object(self.api,'refinement_enabled',return_value=True):
            self.assertTrue(self.api.needs_upgrade(result))
            self.assertFalse(self.api.needs_upgrade({**result,'language':'en'}))
            self.assertTrue(self.api.needs_upgrade({**result,'qualityPolicy':self.api.QUALITY_POLICY}))
            self.assertFalse(self.api.needs_upgrade({**result,'qualityPolicy':self.api.QUALITY_POLICY,'qualityComplete':True}))

    def test_plain_ready_cache_is_readable_while_one_missing_row_check_is_pending(self):
        from plain_recovery import PLAIN_RECOVERY_POLICY
        track={**self.track,'id':'1019'};key=self.api.key_for(track)
        old={'track':track,'lines':[],'wordPolicy':self.api.WORD_POLICY,'qualityPolicy':self.api.QUALITY_POLICY,
             'language':'ru','qualityComplete':True,'growingGrid':True}
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,json.dumps(old)))
        jobs=self.api.ComputationQueue(4)
        with patch.object(self.api,'JOBS',jobs),patch.object(self.api,'REFRESHING',set()),patch.object(self.api,'refinement_enabled',return_value=True):
            first=self.post({'track':track})[1];second=self.post({'track':track})[1]
            self.assertEqual(first['result'],old);self.assertEqual(second['status'],'ready')
            self.assertTrue(first['refreshing']);self.assertEqual(jobs.qsize(),1)
            checked={**old,'plainRecovery':{'policy':PLAIN_RECOVERY_POLICY,'pending':0,'repaired':0,'failed':0}}
            self.assertFalse(self.api.needs_upgrade(checked))
            self.assertFalse(self.api.needs_upgrade({**old,'growingGrid':False}))
            self.assertFalse(self.api.needs_upgrade({**old,'language':'de'}))

    def test_cache_check_preserves_original_compute_history_and_removes_internal_marker(self):
        from types import SimpleNamespace
        track={**self.track,'id':'1020'};key=self.api.key_for(track)
        old={'lines':[],'firstPartialSeconds':2.,'firstPassSeconds':30.,'computeSeconds':100.}
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,json.dumps(old)))
        processor=SimpleNamespace(resolve_cached=lambda track,cached,publish:{**cached,'_cacheReuseKind':'check'},aligner=True,phonetic_model=None)
        self.api.process_job(processor,key,track,True)
        result=self.api.snapshot(key)['result']
        for field in old:self.assertEqual(result[field],old[field])
        self.assertIn('cacheCheckSeconds',result);self.assertNotIn('_cacheReuseKind',result)

    def test_quality_cache_refresh_publishes_rows_without_becoming_unavailable(self):
        from types import SimpleNamespace
        track={**self.track,'id':'1012'};key=self.api.key_for(track)
        old={'track':track,'lines':[],'wordPolicy':self.api.WORD_POLICY,'language':'ru'}
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,json.dumps(old)))
        quality={**old,'qualityPolicy':self.api.QUALITY_POLICY,'qualityComplete':False}
        observed=[]
        def resolve(track,publish):
            publish(old);observed.append(self.api.snapshot(key)['result']==old)
            publish(quality);observed.append(self.api.snapshot(key)['status']=='ready')
            observed.append(self.api.snapshot(key)['result']['qualityPolicy']==self.api.QUALITY_POLICY)
            return {**quality,'qualityComplete':True}
        self.api.process_job(SimpleNamespace(resolve=resolve,aligner=True),key,track,True)
        self.assertEqual(observed,[True,True,True]);self.assertTrue(self.api.snapshot(key)['result']['qualityComplete'])

    def test_identifies_different_recording_durations(self):
        self.assertNotEqual(self.api.key_for(self.track), self.api.key_for({**self.track, "duration": 95}))

    def test_new_recordings_take_priority_over_queued_background_upgrades(self):
        jobs=self.api.ComputationQueue(4)
        jobs.put_nowait(("old",{},True));jobs.put_nowait(("new-first",{},False));jobs.put_nowait(("new-next",{},False))
        self.assertEqual([jobs.get_nowait()[0] for _ in range(3)],["new-first","new-next","old"])

    def test_stale_ready_cache_is_returned_while_one_background_upgrade_is_queued(self):
        import queue
        from types import SimpleNamespace
        track={**self.track,"id":"1010"};key=self.api.key_for(track)
        old={"track":track,"lines":[{"start":0,"end":2,"text":"Hello","words":[]}]}
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,json.dumps(old)))
        jobs=queue.Queue(maxsize=4)
        with patch.object(self.api,"JOBS",jobs),patch.object(self.api,"REFRESHING",set()):
            self.assertEqual(self.post({"track":track})[1]["result"],old)
            self.assertEqual(self.post({"track":track})[1]["status"],"ready")
            self.assertEqual(jobs.qsize(),1)
            job=jobs.get_nowait();self.assertEqual(job,(key,track,True))
            def resolve(track,publish):
                publish({"lines":[]})
                self.assertEqual(self.api.snapshot(key)["result"],old)
                return {**old,"wordPolicy":self.api.WORD_POLICY}
            processor=SimpleNamespace(resolve=resolve,aligner=object(),phonetic_model=None)
            self.api.process_job(processor,*job)
            self.assertEqual(self.api.snapshot(key)["result"]["wordPolicy"],self.api.WORD_POLICY)
            self.post({"track":track});self.assertTrue(jobs.empty())

    def test_failed_cache_upgrade_keeps_last_ready_result_and_cools_down(self):
        import queue
        from types import SimpleNamespace
        track={**self.track,"id":"1011"};key=self.api.key_for(track)
        old={"track":track,"lines":[]}
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,json.dumps(old)))
        jobs=queue.Queue(maxsize=4)
        with patch.object(self.api,"JOBS",jobs),patch.object(self.api,"REFRESHING",set()):
            self.post({"track":track});job=jobs.get_nowait()
            def fail(*args):raise RuntimeError("failed optional calculation")
            self.api.process_job(SimpleNamespace(resolve=fail),*job)
            current=self.api.snapshot(key)
            self.assertEqual((current["status"],current["result"]),("ready",old))
            self.post({"track":track});self.assertTrue(jobs.empty())

    def test_running_fragments_wake_a_signed_long_poll_before_completion(self):
        track={**self.track,"id":"700"};key=self.api.key_for(track)
        first={"track":track,"lines":[{"start":0,"end":5,"text":"Hello","words":[{"seconds":0,"endSeconds":1,"start":0,"length":5}]}]}
        with self.api.database() as db:
            db.execute("INSERT INTO tracks VALUES (?,'running',?,?)",(key,json.dumps(first),time.time()))
        initial=self.post({"track":track})[1]
        path="/v1/resolve?after="+initial["revision"]+"&wait=12"
        raw=json.dumps({"track":track}).encode();observed=threading.Event();original=self.api.snapshot
        def reading(value):
            result=original(value)
            if value==key:observed.set()
            return result
        with patch.object(self.api,"snapshot",side_effect=reading),ThreadPoolExecutor(max_workers=1) as executor:
            request=executor.submit(self.send_raw,path,raw,self.signer.headers(path,raw))
            self.assertTrue(observed.wait(3))
            self.assertFalse(request.done())
            second={**first,"lines":first["lines"]+[{"start":5,"end":10,"text":"World","words":[]}]}
            self.api.save_result(key,"running",second)
            status,response=request.result(timeout=3)
        self.assertEqual((status,response["status"]),(200,"running"))
        self.assertNotEqual(initial["revision"],response["revision"])
        self.assertEqual(response["result"]["lines"][0],first["lines"][0])
        size=self.api.JOBS.qsize()
        self.api.save_result(key,"ready",second)
        cached=self.post({"track":track})[1]
        self.assertEqual(cached["status"],"ready")
        self.assertEqual(self.api.JOBS.qsize(),size)

    def test_long_poll_parameters_are_bounded_and_bound_to_the_signature(self):
        raw=json.dumps({"track":self.track}).encode()
        for query in ("?after=bad&wait=12","?after="+"a"*16+"&wait=900","?after="+"a"*16+"&wait=1&wait=2"):
            path="/v1/resolve"+query
            self.assertEqual(self.send_raw(path,raw,self.signer.headers(path,raw))[0],400)
        original="/v1/resolve?after="+"a"*16+"&wait=1"
        changed=original[:-1]+"2"
        self.assertEqual(self.send_raw(changed,raw,self.signer.headers(original,raw))[0],401)

    def test_first_pass_duration_survives_deferred_refinement(self):
        from pathlib import Path
        from types import SimpleNamespace
        from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation
        class Samples:
            def __len__(self):return 160000
            def __getitem__(self,key):return self
        refiner=AcousticRefiner(Path('.'));refiner.load=lambda:None;refiner.line=lambda *args:[]
        result={'lines':[{'start':1.,'end':3.,'text':'слово','words':[]}],'language':'ru'}
        work=RefinementContinuation(RefinementSession(refiner,Samples()),result)
        processor=SimpleNamespace(resolve=lambda track,publish:work,aligner=True,playback=lambda:0.)
        track={**self.track,'id':'755'};key=self.api.key_for(track)
        with self.api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'queued',NULL,?)",(key,time.time()))
        pending=self.api.process_job(processor,key,track)
        seconds=work.result['firstPassSeconds'];self.assertGreaterEqual(seconds,0.)
        self.api.process_job(processor,key,track,continuation=work,elapsed=pending[1],first_partial=pending[2])
        final=self.api.snapshot(key)
        self.assertEqual(final['status'],'ready');self.assertEqual(final['result']['firstPassSeconds'],seconds)
        self.assertTrue(final['result']['qualityComplete'])

    def test_long_poll_timeout_and_capacity_do_not_create_duplicate_jobs(self):
        track={**self.track,"id":"701"};key=self.api.key_for(track)
        with self.api.database() as db:
            db.execute("INSERT INTO tracks VALUES (?,'running',NULL,?)",(key,time.time()))
        initial=self.api.snapshot(key)
        self.assertEqual(self.api.wait_for_result(key,initial["revision"],.01),initial)
        acquired=[]
        try:
            while self.api.WAITERS.acquire(blocking=False):acquired.append(True)
            self.assertEqual(self.api.wait_for_result(key,initial["revision"],12),initial)
        finally:
            for _ in acquired:self.api.WAITERS.release()


    def test_external_recording_has_its_own_cache_identity(self):
        source={'provider':'uncensored','id':'123','sha256':'a'*64}
        external={**self.track,'source':source}
        self.assertEqual(self.api.validate_track({'track':external}),external)
        self.assertNotEqual(self.api.key_for(self.track),self.api.key_for(external))
        self.assertNotEqual(self.api.key_for(external),self.api.key_for({**external,'source':{**source,'sha256':'b'*64}}))
        with self.assertRaises(ValueError):self.api.validate_track({'track':{**external,'source':{**source,'url':'http://127.0.0.1/private'}}})

if __name__ == "__main__":
    unittest.main()
