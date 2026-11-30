import unittest
from types import SimpleNamespace
from unittest.mock import patch
from pathlib import Path
from acoustic_refinement import AcousticRefiner,QUALITY_POLICY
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


if __name__=='__main__':unittest.main()
