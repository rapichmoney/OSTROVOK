import importlib
import json
import os
import tempfile
import threading
import unittest
import urllib.error
import urllib.request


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

    @classmethod
    def tearDownClass(cls):
        cls.server.shutdown()
        cls.server.server_close()
        cls.thread.join()
        cls.temp.cleanup()

    def post(self, body, authorized=True):
        request = urllib.request.Request(self.url + "/v1/resolve", data=json.dumps(body).encode(), headers={"Authorization": "Bearer " + (self.api.TOKEN if authorized else "wrong")})
        try:
            with urllib.request.urlopen(request) as response:
                return response.status, json.load(response)
        except urllib.error.HTTPError as response:
            with response:
                return response.code, json.load(response)

    def test_rejects_audio_and_lyrics_even_in_authenticated_requests(self):
        for field in ("audio", "lyrics", "url", "access_token"):
            self.assertEqual(self.post({"track": self.track, field: "forbidden"})[0], 400)
            self.assertEqual(self.post({"track": {**self.track, field: "forbidden"}})[0], 400)

    def test_requires_api_authorization(self):
        self.assertEqual(self.post({"track": self.track}, False)[0], 401)

    def test_deduplicates_processing_requests(self):
        first = self.post({"track": self.track})
        second = self.post({"track": {**self.track, "title": "SONG"}})
        self.assertEqual(first[0], 202)
        self.assertEqual(second[0], 200)
        self.assertEqual(first[1]["key"], second[1]["key"])
        self.assertEqual(self.api.JOBS.qsize(), 1)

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
