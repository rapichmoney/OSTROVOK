import unittest
from alignment import edition_key, validated_line
from provider import TrackProcessor, fallback_lyrics, lyric_language, SourceUnavailable


class AlignmentContract(unittest.TestCase):
    track = {"provider": "yandex", "id": "123", "title": "Song", "artist": "Artist", "duration": 90}
    lines = [{"start": 10., "end": 12., "text": "Hello world"}]

    def test_latin_lyrics_are_not_automatically_forced_to_english(self):
        self.assertEqual(lyric_language("Du hast mich gefragt", lambda text: ("de", .99)), "de")
        self.assertEqual(lyric_language("Bonjour", lambda text: ("fr", .95)), "fr")

    def test_uncertain_language_does_not_create_a_false_ready_result(self):
        with self.assertRaises(SourceUnavailable):
            lyric_language("Du", lambda text: ("lv", .201))

    def test_german_progressive_mode_uses_the_acoustic_provider_and_keeps_grid(self):
        from types import SimpleNamespace
        from unittest.mock import patch
        source=[{"start":0.,"end":2.,"text":"Du hast"},{"start":2.,"end":4.,"text":"♪"}]
        class Samples:
            def __len__(self):return 64000
            def __getitem__(self,value):return self
        processor=TrackProcessor(".");processor.source=SimpleNamespace(fetch=lambda track:(Samples(),source,"","de"))
        calls=[]
        def acoustic(samples,line,offset):
            calls.append(line["text"])
            return [{**line,"words":[{"seconds":.3,"endSeconds":.5,"start":0,"length":2},{"seconds":.6,"endSeconds":1.,"start":3,"length":4}]}] if line["text"]!="♪" else []
        with patch.object(processor,"align_german_line",side_effect=acoustic):result=processor.resolve(self.track)
        self.assertEqual(calls,["Du hast","♪"])
        self.assertIsNone(processor.aligner)
        self.assertEqual(result["alignment"],"torchaudio-2.5-voxpopuli-de")
        self.assertEqual(len(result["lines"]),2)
        self.assertEqual(result["lines"][1]["words"],[])

    def test_cache_language_repair_preserves_english_and_backs_up_before_promotion(self):
        import tempfile,sqlite3,json
        from contextlib import closing
        from pathlib import Path
        from repair_language_cache import repair
        from alignment import MODEL_REVISION
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/"data").mkdir()
            german={"track":{**self.track,"id":"22771"},"lines":[{"text":"Du hast"}],"language":"en"}
            english={"track":self.track,"lines":[{"text":"Hello world"}],"language":"en"}
            with closing(sqlite3.connect(root/"data/resolved.sqlite")) as db,db:
                db.execute("CREATE TABLE tracks(key TEXT PRIMARY KEY,status TEXT,result TEXT,updated REAL)")
                db.executemany("INSERT INTO tracks VALUES (?,'ready',?,1)",[("german",json.dumps(german)),("english",json.dumps(english))])
            classifier=lambda text:"de" if text.startswith("Du") else "en"
            candidate=root/"candidate.json";candidate.write_text(json.dumps({**german,"language":"de","alignment":"torchaudio-2.5-voxpopuli-de","coverage":1,"model":MODEL_REVISION}))
            self.assertFalse(repair(root,candidate,classifier=classifier)["applied"])
            changed=repair(root,candidate,True,classifier)
            self.assertTrue(Path(changed["backup"]).is_file())
            with closing(sqlite3.connect(root/"data/resolved.sqlite")) as db:
                self.assertEqual(db.execute("SELECT status FROM tracks WHERE key='english'").fetchone()[0],"ready")
                self.assertEqual(db.execute("SELECT status FROM tracks WHERE key='german'").fetchone()[0],"interrupted")
                self.assertEqual(db.execute("SELECT count(*) FROM tracks WHERE status='ready'").fetchone()[0],2)

    def test_recordings_and_lyric_editions_do_not_collide(self):
        original = edition_key(self.track, self.lines)
        self.assertNotEqual(original, edition_key({**self.track, "duration": 91}, self.lines))
        self.assertNotEqual(original, edition_key({**self.track, "id": "124"}, self.lines))
        self.assertNotEqual(original, edition_key(self.track, [{**self.lines[0], "text": "Hello again"}]))

    def test_relative_times_become_absolute_and_keep_character_offsets(self):
        result = validated_line(self.lines[0], {"words": [{"word": " Hello", "start": 1., "end": 1.4}, {"word": " world", "start": 1.5, "end": 2.0}]}, 9.)
        self.assertEqual([word["seconds"] for word in result], [10., 10.5])
        self.assertEqual([word["start"] for word in result], [0, 6])

    def test_bad_alignment_is_never_cached(self):
        for words in ([], [{"word": "wrong", "start": 1, "end": 2}], [{"word": "Hello", "start": 2, "end": 2}, {"word": "world", "start": 2, "end": 3}], [{"word": "Hello", "start": 11, "end": 11.5}, {"word": "world", "start": 10, "end": 10.4}]):
            self.assertIsNone(validated_line(self.lines[0], {"words": words}, 0))

    def test_invalid_nan_is_rejected(self):
        with self.assertRaises(ValueError):
            edition_key({**self.track, "duration": float("nan")}, self.lines)

    def test_utf16_indices_match_wpf(self):
        line = {"start": 0., "end": 2., "text": "😀 Test"}
        result = validated_line(line, {"words": [{"word": "😀", "start": 0., "end": .4}, {"word": "Test", "start": .5, "end": 1.}]}, 0.)
        self.assertEqual(result[1]["start"], 3)

    def test_fragments_are_published_before_later_lines_are_aligned(self):
        from types import SimpleNamespace
        source=[{"start":float(i*2),"end":float(i*2+2),"text":"Hello"} for i in range(4)]
        class Samples:
            def __len__(self):return 16000*8
            def __getitem__(self,value):return self
        processor=TrackProcessor(".")
        processor.source=SimpleNamespace(fetch=lambda track:(Samples(),source,"","en"))
        events=[];fragments=[]
        def align(samples,lines,offset,language):
            line=lines[0];events.append(line["start"])
            if line["start"]==4:return []
            return [{**line,"words":[{"seconds":line["start"],"endSeconds":line["start"]+1,"start":0,"length":5}]}]
        processor.aligner=SimpleNamespace(align=align)
        def publish(result):
            fragments.append(result)
            if len(fragments)==1:self.assertEqual(events,[0])
        final=processor.resolve(self.track,publish)
        self.assertEqual(len(final["lines"]),4)
        self.assertEqual(fragments[0]["lines"][0],final["lines"][0])
        self.assertEqual(fragments[0]["lines"][3]["words"],[])
        self.assertEqual(final["lines"][2]["words"],[])
        self.assertEqual(final["coverage"],.75)

    def test_plain_text_uses_complete_alignment_without_invented_partial_times(self):
        from types import SimpleNamespace
        processor=TrackProcessor(".");processor.source=SimpleNamespace(fetch=lambda track:([],[],"Hello","en"))
        model=SimpleNamespace(align=lambda *args,**kwargs:SimpleNamespace(to_dict=lambda:{"segments":[{"start":0,"end":1,"text":"Hello","words":[{"start":0,"end":1,"word":"Hello"}]}]}))
        processor.aligner=SimpleNamespace(model=model)
        from unittest.mock import patch
        fragments=[]
        with patch("streaming_plain.align_plain",side_effect=lambda model,samples,plain,language,publish,checkpoint:(model.align(),[])):
            result=processor.resolve(self.track,fragments.append)
        self.assertEqual(fragments,[])
        self.assertEqual(result["lines"][0]["words"][0]["seconds"],0)

    def test_fallback_text_requires_the_exact_artist_title_and_duration(self):
        import io,json
        from unittest.mock import patch
        candidate={"trackName":"Song","artistName":"Artist","duration":90,"plainLyrics":"Hello world"}
        def response(*args,**kwargs):return io.BytesIO(json.dumps(candidate).encode())
        with patch("provider.urlopen",side_effect=response):
            self.assertEqual(fallback_lyrics(self.track,90),([],"Hello world"))
            for values in ({"trackName":"Song remix"},{"artistName":"Another artist"},{"duration":120},{"instrumental":True}):
                with patch("provider.urlopen",side_effect=lambda *a,**k:io.BytesIO(json.dumps({**candidate,**values}).encode())):
                    self.assertEqual(fallback_lyrics(self.track,90),([],""))

    def test_fallback_source_keeps_lrc_offset_and_can_survive_a_missing_primary(self):
        import io,json
        from urllib.error import URLError
        from unittest.mock import patch
        candidate={"trackName":"Song","artistName":"Artist","duration":90,"syncedLyrics":"[offset:1000]\n[00:02.00]Hello world"}
        with patch("provider.urlopen",side_effect=[URLError('missing'),io.BytesIO(json.dumps([candidate]).encode())]):
            lines,plain=fallback_lyrics(self.track,90)
        self.assertEqual(lines[0]["start"],1)


if __name__ == "__main__":
    unittest.main()
