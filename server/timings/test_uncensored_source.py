import hashlib
import io
import json
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
from uncensored_source import validate_source, fetch_audio, ExternalRecording

URL='https://raw.githubusercontent.com/Hazzz895/FckCensorData/refs/heads/main/tracks/123'

class Response(io.BytesIO):
    status=200
    def __init__(self,data):super().__init__(data);self.headers={'Content-Length':str(len(data))}
    def geturl(self):return URL

class ExternalSourceTests(unittest.TestCase):
    def source(self,data=b'fixture audio'):
        return {'provider':'uncensored','id':'123','sha256':hashlib.sha256(data).hexdigest()}
    def test_clients_cannot_supply_a_url_or_account_token(self):
        for field in ('url','token','lyrics'):
            with self.assertRaises(ValueError):validate_source({**self.source(),field:'forbidden'})
        for value in ('','ABC','g'*64):
            with self.assertRaises(ValueError):validate_source({**self.source(),'sha256':value})
    def test_only_deployed_catalog_and_exact_content_hash_are_used(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'uncensored_catalog.json').write_text(json.dumps({'schemaVersion':1,'tracks':[['123',URL]]}))
            requests=[]
            class Opener:
                def open(self,request,timeout):requests.append(request);return Response(b'fixture audio')
            self.assertEqual(fetch_audio(root,self.source(),opener=Opener()),b'fixture audio')
            self.assertNotIn('Authorization',requests[0].headers)
            with self.assertRaisesRegex(ValueError,'audio-changed'):fetch_audio(root,self.source(b'other recording'),opener=Opener())
            (root/'uncensored_catalog.json').write_text(json.dumps({'schemaVersion':1,'tracks':[['123','http://127.0.0.1/private']]}))
            with self.assertRaisesRegex(ValueError,'not-found'):fetch_audio(root,self.source(),opener=Opener())
    def test_external_text_discards_timestamps_from_another_recording(self):
        from provider import YandexSource
        with tempfile.TemporaryDirectory() as root:
            requested={'provider':'yandex','id':'123','title':'Song','artist':'Artist','duration':20.,'source':self.source()}
            with patch('provider.fallback_lyrics',return_value=([{'start':9,'end':19,'text':'fixture words'}],'')),patch('provider.lyric_language',return_value='en'):
                recording,lines,plain,language=YandexSource(root).fetch_text_checkpointed(requested,lambda:None)
            self.assertIsInstance(recording,ExternalRecording);self.assertEqual(lines,[])
            self.assertEqual(plain,'fixture words');self.assertEqual(language,'en')
    def test_edition_identity_changes_with_audio_fingerprint(self):
        from alignment import edition_key
        track={'provider':'yandex','id':'123','title':'Song','artist':'Artist','duration':20.}
        lines=[{'start':0,'end':20,'text':'words'}]
        original=edition_key(track,lines)
        external=edition_key({**track,'source':self.source()},lines)
        changed=edition_key({**track,'source':self.source(b'changed')},lines)
        self.assertNotEqual(original,external);self.assertNotEqual(external,changed)
