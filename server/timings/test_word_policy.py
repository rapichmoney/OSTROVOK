import math
import unittest
from types import SimpleNamespace
from word_policy import accepted_words, interpolate, merge_retry, retry_gap, missing_words, statistics
from provider import TrackProcessor
from streaming_plain import PlainPrefix


class WordPolicy(unittest.TestCase):
    line = {"start":0.,"end":4.,"text":"One two three four"}

    def raw(self):
        return {"words":[{"word":word,"start":i,"end":i+.5} for i,word in enumerate(self.line["text"].split())]}

    def test_plain_lyrics_publish_complete_prefix_without_waiting_for_whole_song(self):
        events=[];prefix=PlainPrefix("One two\nThree four",events.append)
        first=[{"word":"One","start":0.,"end":.4},{"word":"two","start":.5,"end":1.}]
        prefix.consume(first)
        self.assertEqual(len(events),1);self.assertEqual(events[0][0]["text"],"One two")
        prefix.consume(first);self.assertEqual(len(events),1)
        prefix.consume([{"word":"Three","start":2.,"end":2.5}]);self.assertEqual(len(events),1)
        prefix.consume([{"word":"four","start":2.6,"end":3.}])
        self.assertEqual(len(events[-1]),2);self.assertEqual(events[-1][0],events[0][0])

    def test_plain_prefix_does_not_publish_mismatched_words_as_lyrics(self):
        events=[];prefix=PlainPrefix("One two",events.append)
        prefix.consume([{"word":"Other","start":0.,"end":.5},{"word":"two","start":.5,"end":1.}])
        self.assertEqual(events,[]);self.assertTrue(prefix.mismatch)

    def test_plain_prefix_survives_punctuation_attached_to_model_words(self):
        events=[];prefix=PlainPrefix("One - two\n♪\nThree — four",events.append)
        prefix.consume([{"word":" One","start":0.,"end":.4},{"word":" - two","start":.5,"end":1.},
                        {"word":" Three","start":1.5,"end":2.},{"word":" — four","start":2.1,"end":2.5}])
        self.assertFalse(prefix.mismatch);self.assertEqual(len(events[0]),2)
        self.assertEqual(events[0][0]["text"],"One - two")
        self.assertEqual([(word["start"],word["length"]) for word in events[0][0]["words"]],[(0,3),(6,3)])

    def test_failed_plain_row_does_not_hold_following_committed_rows(self):
        events=[];prefix=PlainPrefix('Before\nMissing two\nAfter',events.append)
        prefix.consume([{'word':'Before','start':1.,'end':2.}])
        first=events[0][0]
        prefix.consume([{'word':'Missing','start':2.,'end':2.}])
        self.assertEqual(len(events),1)
        prefix.consume([{'word':'two','start':2.,'end':2.},{'word':'After','start':2.,'end':3.}])
        self.assertEqual([row['text'] for row in events[-1]],['Before','After'])
        self.assertEqual(events[-1][0],first)
        self.assertEqual(prefix.consumed,4)
        self.assertFalse(prefix.mismatch)

    def test_failed_plain_first_row_keeps_later_words_at_their_actual_times(self):
        events=[];prefix=PlainPrefix('Missing\nAfter',events.append)
        prefix.consume([{'word':'Missing','start':0.,'end':0.},{'word':'After','start':4.,'end':5.}])
        self.assertEqual([(row['text'],row['start']) for row in events[-1]],[('After',4.)])
        self.assertEqual(events[-1][0]['words'][0]['seconds'],4.)

    def test_invalid_noninstant_row_is_not_skipped_as_a_failed_source_row(self):
        events=[];prefix=PlainPrefix('Wrong order\nAfter',events.append)
        prefix.consume([{'word':'Wrong','start':2.,'end':2.5},{'word':'order','start':1.,'end':2.},
                        {'word':'After','start':3.,'end':4.}])
        self.assertEqual(events,[])
        self.assertEqual(prefix.consumed,0)

    def test_a_skipped_plain_row_keeps_the_final_provider_prefix_contract(self):
        from unittest.mock import patch
        segments=[{'start':1.,'end':2.,'text':'Before','words':[{'word':'Before','start':1.,'end':2.}]},
                  {'start':2.,'end':2.,'text':'Missing','words':[{'word':'Missing','start':2.,'end':2.}]},
                  {'start':2.,'end':3.,'text':'After','words':[{'word':'After','start':2.,'end':3.}]}]
        processor=TrackProcessor('.')
        processor.source=SimpleNamespace(fetch=lambda track:([],[],'Before\nMissing\nAfter','en'))
        processor.aligner=SimpleNamespace(model=object())
        published=[]
        def align(model,samples,text,language,publish,checkpoint):
            prefix=PlainPrefix(text,publish)
            for segment in segments:prefix.consume(segment['words'])
            return SimpleNamespace(to_dict=lambda:{'segments':segments}),prefix.output
        with patch('streaming_plain.align_plain',side_effect=align):
            result=processor.resolve({},published.append)
        self.assertEqual(published[-1]['lines'],result['lines'])
        self.assertEqual([row['text'] for row in result['lines']],['Before','After'])

    def test_standalone_punctuation_cannot_move_final_plain_line_bounds(self):
        from unittest.mock import patch
        text='( One - two )'
        raw=[{'word':' (','start':18.82,'end':19.42},
             {'word':' One','start':19.42,'end':19.62},
             {'word':' -','start':19.62,'end':19.62},
             {'word':' two','start':19.62,'end':21.18},
             {'word':' )','start':21.18,'end':21.4}]
        segments=[{'start':18.82,'end':21.4,'text':text,'words':raw}]
        processor=TrackProcessor('.')
        processor.source=SimpleNamespace(fetch=lambda track:([],[],text,'en'))
        processor.aligner=SimpleNamespace(model=object())
        published=[]
        def align(model,samples,text,language,publish,checkpoint):
            prefix=PlainPrefix(text,publish);prefix.consume(raw)
            return SimpleNamespace(to_dict=lambda:{'segments':segments}),prefix.output
        with patch('streaming_plain.align_plain',side_effect=align):
            result=processor.resolve({},published.append)
        self.assertEqual(published[-1]['lines'],result['lines'])
        self.assertEqual(result['lines'][0]['text'],text)
        self.assertEqual((result['lines'][0]['start'],result['lines'][0]['end']),(19.42,21.18))
        self.assertEqual([word['seconds'] for word in result['lines'][0]['words']],[19.42,19.62])

    def test_one_zero_or_nonfinite_word_does_not_discard_good_anchors(self):
        for change in ({"end":1.},{"start":math.nan},{"probability":.01},{"word":"wrong"},{"end":None}):
            raw=self.raw();raw["words"][1].update(change)
            words=accepted_words(self.line,raw,minimum_confidence=.03)
            self.assertEqual([word["start"] for word in words],[0,8,14])

    def test_twenty_millisecond_acoustic_intervals_survive_quantization(self):
        raw=self.raw();raw["words"][1]["end"]=1.02
        self.assertEqual(len(accepted_words(self.line,raw)),4)

    def test_outlier_does_not_poison_following_valid_words(self):
        raw=self.raw();raw["words"][0].update(start=2.1,end=2.8)
        self.assertEqual([word["start"] for word in accepted_words(self.line,raw)],[4,8,14])

    def test_changed_token_count_cannot_remap_repeated_words(self):
        raw=self.raw();raw["words"].pop(1)
        self.assertEqual(accepted_words(self.line,raw),[])

    def test_interpolation_fills_only_missing_span_without_moving_anchors(self):
        raw=self.raw();raw["words"][1]["end"]=1
        anchors=accepted_words(self.line,raw)
        filled=interpolate(self.line,anchors)
        self.assertEqual([word for word in filled if not word.get("estimated")],anchors)
        gap=filled[1]
        self.assertTrue(gap["estimated"])
        self.assertEqual((gap["seconds"],gap["endSeconds"]),(.5,2.))
        summary=statistics([{**self.line,"words":filled}])
        self.assertEqual(summary,{"modelWords":3,"estimatedWords":1,"unmeasuredWords":1,"missingWords":0})

    def test_no_acoustic_anchor_retains_line_only_fallback(self):
        self.assertEqual(interpolate(self.line,[]),[])

    def test_retry_gap_uses_fixed_anchor_bounds_and_original_utf16_offset(self):
        anchors=accepted_words(self.line,self.raw())
        target,offset=retry_gap(self.line,[anchors[0],anchors[3]])
        self.assertEqual(target,{"start":.5,"end":3.,"text":"two three"})
        self.assertEqual(offset,4)

    def test_no_room_is_invented_and_overlaps_are_not_created(self):
        raw=self.raw();raw["words"][1].update(start=1,end=1);raw["words"][2]["start"]=.5
        anchors=accepted_words(self.line,raw)
        self.assertFalse(any(word.get("estimated") for word in interpolate(self.line,anchors)))
        self.assertEqual(missing_words(self.line,anchors),1)

    def test_utf16_positions_and_original_punctuation_are_preserved(self):
        line={"start":0,"end":3,"text":"😀 Hello, мир!"}
        raw={"words":[{"word":"😀","start":0,"end":0},{"word":"Hello","start":.2,"end":.7},{"word":"мир","start":1,"end":1.5}]}
        words=accepted_words(line,raw)
        self.assertEqual([(w["start"],w["length"]) for w in words],[(3,6),(10,4)])

    def test_retry_only_fills_gaps_and_cannot_move_original_anchors(self):
        complete=accepted_words(self.line,self.raw());initial=[complete[0],complete[2],complete[3]]
        retried=[{**word,"seconds":word["seconds"]+.1,"endSeconds":word["endSeconds"]+.1} for word in complete]
        merged=merge_retry(self.line,initial,retried)
        self.assertEqual([word for word in merged if word["start"]!=4],initial)
        self.assertEqual(merged[1]["seconds"],1.1)

    def test_retry_disagreement_or_no_overlap_does_not_choose_another_repetition(self):
        complete=accepted_words(self.line,self.raw());initial=[complete[0],complete[2]]
        shifted=[{**word,"seconds":word["seconds"]+.3} for word in complete]
        self.assertEqual(merge_retry(self.line,initial,shifted),initial)
        self.assertEqual(merge_retry(self.line,initial,[complete[1]]),initial)

    def test_retry_cannot_put_a_word_across_a_fixed_anchor(self):
        complete=accepted_words(self.line,self.raw());initial=[complete[0],complete[2],complete[3]]
        complete[1]={**complete[1],"endSeconds":2.1}
        self.assertEqual(merge_retry(self.line,initial,complete),initial)

    def test_processor_bounds_retries_and_keeps_published_rows_immutable(self):
        class Samples:
            def __len__(self):return 16000*40
            def __getitem__(self,value):return self
        lines=[{"start":i*4.,"end":i*4.+4,"text":"One two"} for i in range(10)]
        processor=TrackProcessor(".")
        processor.source=SimpleNamespace(fetch=lambda track:(Samples(),lines,"","en"))
        calls=[]
        def align(samples,context,offset,language):
            calls.append(context[0]["text"])
            if context[0]["text"]=="two":
                target=context[0]
                return [{**target,"words":[{"seconds":target["start"]+.1,"endSeconds":target["start"]+.5,"start":0,"length":3}]}]
            return [{**line,"words":[{"seconds":line["start"],"endSeconds":line["start"]+.5,"start":0,"length":3}]+(
                [{"seconds":line["start"]+1,"endSeconds":line["start"]+1.5,"start":4,"length":3}] if len(context)>1 else [])} for line in context]
        processor.aligner=SimpleNamespace(align=align)
        published=[]
        result=processor.resolve({},published.append)
        self.assertEqual(result["retryStats"]["attempts"],2)
        self.assertEqual(result["retryStats"]["recoveredWords"],2)
        self.assertEqual(calls.count("two"),2)
        for partial in published:
            for i,row in enumerate(partial["lines"]):
                anchors=[word for word in row["words"] if not word.get("estimated")]
                self.assertTrue(all(word in result["lines"][i]["words"] for word in anchors))
        self.assertEqual(result["wordStats"]["estimatedWords"],8)

    def test_first_result_precedes_any_optional_retry(self):
        class Samples:
            def __len__(self):return 64000
            def __getitem__(self,value):return self
        line={"start":0.,"end":4.,"text":"One two"};events=[]
        processor=TrackProcessor(".");processor.source=SimpleNamespace(fetch=lambda track:(Samples(),[line],"","en"))
        def align(samples,context,offset,language):
            events.append(context[0]["text"])
            return [{**line,"words":[{"seconds":0.,"endSeconds":.5,"start":0,"length":3}]}] if context[0]["text"]==line["text"] else []
        processor.aligner=SimpleNamespace(align=align)
        processor.resolve({},lambda result:events.append("published"))
        self.assertEqual(events[:3],["One two","published","two"])

    def test_thread_configuration_is_not_repeated_after_changing_model(self):
        import alignment
        from unittest.mock import patch,Mock
        torch=SimpleNamespace(set_num_threads=Mock(),get_num_interop_threads=lambda:1,set_num_interop_threads=Mock())
        with patch.dict("sys.modules",{"torch":torch}),patch.object(alignment,"_threads_configured",False):
            alignment.configure_threads();alignment.configure_threads()
        torch.set_num_threads.assert_called_once_with(2)
        torch.set_num_interop_threads.assert_not_called()

    def test_failed_optional_retry_keeps_first_pass_and_interpolates_gap(self):
        class Samples:
            def __len__(self):return 16000*4
            def __getitem__(self,value):return self
        line={"start":0.,"end":4.,"text":"One two"}
        processor=TrackProcessor(".");processor.source=SimpleNamespace(fetch=lambda track:(Samples(),[line],"","en"))
        def align(samples,context,offset,language):
            if context[0]["text"]=="two":raise ValueError("changed output token count")
            return [{**line,"words":[{"seconds":0.,"endSeconds":.5,"start":0,"length":3}]}]
        processor.aligner=SimpleNamespace(align=align)
        result=processor.resolve({})
        self.assertEqual(result["retryStats"]["failures"],1)
        self.assertEqual(result["wordStats"]["modelWords"],1)
        self.assertEqual(result["wordStats"]["estimatedWords"],1)

    def test_interpolated_short_gap_does_not_round_a_small_word_to_zero(self):
        line={"start":0,"end":1,"text":"a ооооооооооооооооооооооооооооооооооооооооооооооооооо end"}
        offset=len(line["text"])-3
        filled=interpolate(line,[{"seconds":.041,"endSeconds":.5,"start":offset,"length":3}])
        self.assertEqual(len(filled),3)
        self.assertTrue(all(word["endSeconds"]>word["seconds"] for word in filled))

    def test_admin_promotion_backs_up_cache_and_rejects_anchor_regression(self):
        import tempfile,json,sqlite3
        from pathlib import Path
        from contextlib import closing
        from alignment import MODEL_REVISION,canonical
        from word_policy import WORD_POLICY
        from promote_word_cache import promote,validate
        import hashlib
        track={"provider":"yandex","id":"123","title":"Test","artist":"Test","duration":4.}
        old={"track":track,"lines":[{**self.line,"words":accepted_words(self.line,self.raw())}]}
        candidate={**old,"model":MODEL_REVISION,"wordPolicy":WORD_POLICY}
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/"data").mkdir();path=root/"candidate.json";path.write_text(canonical(candidate),encoding="utf-8")
            key=hashlib.sha256(canonical([MODEL_REVISION,"yandex","123",4.]).encode()).hexdigest()
            with closing(sqlite3.connect(root/"data/resolved.sqlite")) as db,db:
                db.execute("CREATE TABLE tracks(key TEXT PRIMARY KEY,status TEXT,result TEXT,updated REAL)")
                db.execute("INSERT INTO tracks VALUES (?,'ready',?,0)",(key,canonical(old)))
            self.assertFalse(promote(root,[path])["applied"])
            result=promote(root,[path],True);self.assertTrue(Path(result["backup"]).is_file())
            with closing(sqlite3.connect(result["backup"])) as db:self.assertEqual(json.loads(db.execute("SELECT result FROM tracks").fetchone()[0]),old)
            changed={**candidate,"lines":[{**self.line,"words":[{**word,"seconds":word["seconds"]+.1} for word in candidate["lines"][0]["words"]]}]}
            with self.assertRaisesRegex(ValueError,"previous accepted anchor"):validate(changed,old)


if __name__=="__main__":unittest.main()
