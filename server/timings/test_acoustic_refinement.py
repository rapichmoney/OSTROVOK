import unittest
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation,QUALITY_POLICY
from provider import TrackProcessor


class AcousticRefinement(unittest.TestCase):
    def setUp(self):
        self.row={'start':1.,'end':3.,'text':'один два','words':[{'seconds':1.,'endSeconds':1.4,'start':0,'length':4},{'seconds':2.,'endSeconds':2.5,'start':5,'length':3}]}
        self.result={'lines':[self.row],'language':'ru','wordPolicy':'fixture','growingGrid':True}
        self.samples=SimpleNamespace()
    class Samples:
        def __len__(self):return 48000
        def __getitem__(self,key):return self

    def test_refined_words_keep_text_grid_and_fill_only_missing_words_as_estimates(self):
        refiner=AcousticRefiner(Path('.'));events=[]
        anchors=[{'seconds':1.2,'endSeconds':1.6,'start':0,'length':4}]
        with patch.object(refiner,'load'),patch.object(refiner,'line',return_value=anchors):
            result=refiner.refine(self.Samples(),self.result,events.append)
        self.assertEqual((result['lines'][0]['start'],result['lines'][0]['text']),(1.,'один два'))
        self.assertEqual(result['lines'][0]['words'][0],anchors[0]);self.assertTrue(result['lines'][0]['words'][1]['estimated'])
        self.assertEqual(self.result['lines'][0]['words'][0]['seconds'],1.)
        self.assertFalse(events[0]['qualityComplete']);self.assertTrue(result['qualityComplete'])

    def test_no_acoustic_evidence_keeps_existing_read_along_instead_of_blank_row(self):
        refiner=AcousticRefiner(Path('.'))
        with patch.object(refiner,'load'),patch.object(refiner,'line',return_value=[]):
            result=refiner.refine(self.Samples(),self.result,lambda value:None)
        self.assertEqual(result['lines'],self.result['lines'])
        self.assertEqual(result['refinement']['rows'],0)

    def test_refinement_starts_only_after_first_pass_is_published_and_background_yield(self):
        events=[];refiner=SimpleNamespace(refine=lambda samples,result,publish,checkpoint,playback:events.append('refine') or {**result,'qualityPolicy':QUALITY_POLICY})
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,background=lambda:events.append('background'))
        processor.source=SimpleNamespace(fetch=lambda track:(self.Samples(),[self.row],'','ru'))
        processor.aligner=SimpleNamespace(align=lambda *args:[self.row])
        result=processor.resolve({},lambda value:events.append('publish'))
        self.assertLess(events.index('publish'),events.index('background'));self.assertLess(events.index('background'),events.index('refine'))
        self.assertEqual(result['qualityPolicy'],QUALITY_POLICY)

    def test_upcoming_rows_are_refined_before_already_played_intro(self):
        refiner=AcousticRefiner(Path('.'));order=[]
        refiner.seconds_per_audio=.1
        rows=[{**self.row,'start':float(start),'end':float(start+2)} for start in (0,10,20,30)]
        def line(samples,context,offset):order.append(context['start']);return []
        class LongerSamples(self.Samples):
            def __len__(self):return 640000
        with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=line):
            refiner.refine(LongerSamples(),{**self.result,'lines':rows},lambda value:None,playback=lambda:15.)
        self.assertEqual(order,[20.,30.,0.,10.])

    def test_optional_failure_retains_complete_first_pass(self):
        refiner=SimpleNamespace(refine=lambda *args:(_ for _ in ()).throw(RuntimeError('fixture')))
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True)
        processor.source=SimpleNamespace(fetch=lambda track:(self.Samples(),[self.row],'','ru'));processor.aligner=SimpleNamespace(align=lambda *args:[self.row])
        result=processor.resolve({})
        self.assertEqual(result['lines'],[self.row]);self.assertFalse(result['qualityComplete'])

    def test_early_native_row_is_refined_before_remaining_first_pass_lines(self):
        order=[];refiner=AcousticRefiner(Path('.'))
        rows=[{**self.row,'start':float(start),'end':float(start+2)} for start in (0,10,20)]
        class LongerSamples(self.Samples):
            def __len__(self):return 480000
        def acoustic(samples,line,offset):order.append('quality');return []
        def baseline(samples,lines,offset,language):order.append('baseline');return [lines[0]]
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True)
        processor.source=SimpleNamespace(fetch=lambda track:(LongerSamples(),rows,'','ru'));processor.aligner=SimpleNamespace(align=baseline)
        with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=acoustic):
            processor.resolve({},lambda value:order.append('published'))
        self.assertLess(order.index('published'),order.index('quality'))
        self.assertEqual(order[:4],['baseline','published','quality','published'])

    def test_growing_prefix_refines_closed_rows_once_and_keeps_them_in_next_prefix(self):
        refiner=AcousticRefiner(Path('.'));calls=[]
        class LongerSamples(self.Samples):
            def __len__(self):return 480000
        first={**self.result,'lines':[self.row,{**self.row,'start':4.,'end':6.}],'growingGrid':True}
        session=RefinementSession(refiner,LongerSamples())
        def acoustic(samples,line,offset):
            calls.append(line['start']);return [{'seconds':line['start']+.2,'endSeconds':line['start']+.6,'start':0,'length':4}]
        with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=acoustic):
            self.assertTrue(session.step(first,upcoming_only=True));self.assertFalse(session.step(first,upcoming_only=True))
            extension={**first,'lines':first['lines']+[{**self.row,'start':8.,'end':10.}]}
            self.assertTrue(session.step(extension,upcoming_only=True))
            refined=session.finish(extension,lambda value:None)
        self.assertEqual(calls,[1.,4.,8.])
        self.assertEqual(refined['lines'][0]['words'][0]['seconds'],1.2)
        self.assertTrue(refined['qualityComplete'])

    def test_cold_load_rechecks_clock_and_does_not_spend_time_on_expired_prefix(self):
        refiner=AcousticRefiner(Path('.'));position=[0.]
        session=RefinementSession(refiner,self.Samples(),playback=lambda:position[0])
        with patch.object(refiner,'load',side_effect=lambda:position.__setitem__(0,20.)),patch.object(refiner,'line') as infer:
            self.assertFalse(session.step(self.result,upcoming_only=True))
        infer.assert_not_called()

    def test_failed_early_load_is_not_repeated_for_every_prefix(self):
        refiner=AcousticRefiner(Path('.'))
        rows=[{**self.row,'start':float(start),'end':float(start+1)} for start in (0,1,2)]
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True)
        processor.source=SimpleNamespace(fetch=lambda track:(self.Samples(),rows,'','ru'))
        processor.aligner=SimpleNamespace(align=lambda samples,lines,*args:lines)
        with patch.object(refiner,'load',side_effect=OSError('fixture')) as load:
            result=processor.resolve({})
        self.assertEqual(load.call_count,1)
        self.assertEqual(len(result['lines']),3);self.assertFalse(result['qualityComplete'])
        self.assertEqual(result['refinementError'],'OSError')

    def test_upcoming_selection_accounts_for_measured_acoustic_window_cost(self):
        refiner=AcousticRefiner(Path('.'));refiner.observe_seconds(4.,8.)
        class LongerSamples(self.Samples):
            def __len__(self):return 480000
        rows=[{**self.row,'start':float(start),'end':float(start+2)} for start in (10,14,20,24)]
        session=RefinementSession(refiner,LongerSamples(),playback=lambda:10.)
        self.assertEqual(session.choose({**self.result,'lines':rows},False),2)

    def test_waiting_fresh_request_defers_optional_early_acoustic_work(self):
        order=[];refiner=AcousticRefiner(Path('.'))
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True,
            retry_allowed=lambda:False,background=lambda:order.append('background'))
        processor.source=SimpleNamespace(fetch=lambda track:(self.Samples(),[self.row],'','ru'))
        processor.aligner=SimpleNamespace(align=lambda *args:[self.row])
        with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=lambda *args:order.append('quality') or []):
            processor.resolve({},lambda value:order.append('published'))
        self.assertLess(order.index('published'),order.index('background'))
        self.assertLess(order.index('background'),order.index('quality'))

    def test_complete_refined_row_skips_overwritten_baseline_and_keeps_final_words(self):
        class LongerSamples(self.Samples):
            def __len__(self):return 480000
        rows=[{**self.row,'start':float(start),'end':float(start+2)} for start in (0,10,20)]
        final=[];calls=[]
        for reuse in (False,True):
            refiner=AcousticRefiner(Path('.'));baseline=[]
            refiner.seconds_per_audio=.1
            def acoustic(samples,line,offset):
                return [{'seconds':line['start']+.2,'endSeconds':line['start']+.6,'start':0,'length':4},
                    {'seconds':line['start']+.7,'endSeconds':line['start']+1.,'start':5,'length':3}]
            processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True,reuse_refined_rows=reuse,playback=lambda:15.)
            processor.source=SimpleNamespace(fetch=lambda unused:(LongerSamples(),rows,'','ru'))
            processor.aligner=SimpleNamespace(align=lambda samples,source,*args:baseline.append(source[0]['start']) or source)
            with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=acoustic):final.append(processor.resolve({}))
            calls.append(baseline)
        self.assertEqual(final[0]['lines'],final[1]['lines'])
        self.assertEqual(calls,[[0.,10.,20.],[0.,10.]])

    def test_partial_or_different_context_never_skips_baseline_fallback(self):
        session=RefinementSession(AcousticRefiner(Path('.')),self.Samples())
        key=session.key(self.row)
        session.accepted[key]={**self.row,'words':self.row['words'][:1]}
        self.assertIsNone(session.reusable_row([self.row],0))
        session.accepted[key]={**self.row,'words':[{**word,'estimated':True} for word in self.row['words']]}
        self.assertIsNone(session.reusable_row([self.row],0))
        session.accepted[key]=self.row
        self.assertIsNone(session.reusable_row([{**self.row,'end':4.}],0))

    def test_deferred_first_pass_attempts_one_early_row_then_preserves_all_final_words(self):
        class LongerSamples(self.Samples):
            def __len__(self):return 960000
        rows=[{**self.row,'start':float(start),'end':float(start+2)} for start in range(0,40,4)]
        finals=[];early=[]
        for limit in (None,1):
            refiner=AcousticRefiner(Path('.'));refiner.loaded=object();calls=[]
            def acoustic(samples,row,offset):
                calls.append(row['start'])
                return [{'seconds':row['start']+.2,'endSeconds':row['start']+.6,'start':0,'length':4}]
            processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True,defer_refinement=True,early_refinement_limit=limit)
            processor.source=SimpleNamespace(fetch=lambda unused:(LongerSamples(),rows,'','ru'))
            processor.aligner=SimpleNamespace(align=lambda samples,source,*args:source)
            with patch.object(refiner,'load'),patch.object(refiner,'line',side_effect=acoustic):
                result=processor.resolve({});early.append(len(calls))
                while isinstance(result,RefinementContinuation):result=result.advance()
            finals.append(result)
        self.assertGreater(early[0],1);self.assertEqual(early[1],1)
        self.assertEqual(finals[0]['lines'],finals[1]['lines'])
        self.assertEqual(finals[0]['wordStats'],finals[1]['wordStats'])

    def test_cold_optional_model_does_not_interrupt_native_first_pass(self):
        class LongerSamples(self.Samples):
            def __len__(self):return 960000
        rows=[{**self.row,'start':float(start),'end':float(start+2),'words':[
            {'seconds':start+.1,'endSeconds':start+.5,'start':0,'length':4},
            {'seconds':start+.7,'endSeconds':start+1.3,'start':5,'length':3}]} for start in range(0,40,4)]
        finals=[]
        for cold in (False,True):
            events=[];refiner=AcousticRefiner(Path('.'));refiner.loaded=None if cold else object()
            def load():events.append('load');refiner.loaded=object()
            def acoustic(samples,row,offset):
                return [{'seconds':row['start']+.2,'endSeconds':row['start']+.6,'start':0,'length':4}]
            processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True,defer_refinement=True)
            processor.source=SimpleNamespace(fetch=lambda unused:(LongerSamples(),rows,'','ru'))
            processor.aligner=SimpleNamespace(align=lambda samples,source,*args:events.append('baseline') or source)
            updates=[]
            with patch.object(refiner,'load',side_effect=load),patch.object(refiner,'line',side_effect=acoustic):
                result=processor.resolve({},updates.append)
                self.assertIsInstance(result,RefinementContinuation)
                self.assertEqual(len(result.snapshot()['lines']),len(rows))
                if cold:self.assertNotIn('load',events);self.assertEqual(len(result.session.attempted),0)
                while isinstance(result,RefinementContinuation):result=result.advance()
            finals.append(result)
        self.assertEqual(finals[0]['lines'],finals[1]['lines'])
        self.assertEqual(finals[0]['wordStats'],finals[1]['wordStats'])

    def test_cold_optional_model_does_not_load_between_plain_text_prefixes(self):
        import sys
        class LongerSamples(self.Samples):
            def __len__(self):return 960000
        rows=[{**self.row,'start':float(start),'end':float(start+2),'words':[
            {'seconds':start+.1,'endSeconds':start+.5,'start':0,'length':4},
            {'seconds':start+.7,'endSeconds':start+1.3,'start':5,'length':3}]} for start in range(0,12,4)]
        prefixes=[];refiner=AcousticRefiner(Path('.'))
        def align_plain(model,samples,plain,language,publish,checkpoint):
            for count in (2,3):publish(rows[:count]);prefixes.append(count)
            segments=[{**row,'words':[{'word':text,'start':word['seconds'],'end':word['endSeconds'],'probability':.9} for text,word in zip(row['text'].split(),row['words'])]} for row in rows]
            return SimpleNamespace(to_dict=lambda:{'segments':segments}),rows
        processor=TrackProcessor('.',resources={'refiner':refiner},refinement_enabled=True,incremental_refinement=True,defer_refinement=True)
        processor.source=SimpleNamespace(fetch=lambda unused:(LongerSamples(),[],'один два один два один два','ru'))
        processor.aligner=SimpleNamespace(model=object())
        with patch.dict(sys.modules,{'streaming_plain':SimpleNamespace(align_plain=align_plain)}),patch.object(refiner,'load') as load:
            result=processor.resolve({})
        self.assertEqual(prefixes,[2,3]);load.assert_not_called()
        self.assertIsInstance(result,RefinementContinuation)
        self.assertEqual(result.snapshot()['lines'],rows)


if __name__=='__main__':unittest.main()
