import hashlib
import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation
from refinement_backlog import RefinementBacklog
from alignment import MODEL_REVISION,canonical
from provider import TrackProcessor,SourceUnavailable


class Samples:
    def __len__(self):return 160000
    def __getitem__(self,key):return self


class RefinementBacklogTests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory();self.root=Path(self.temp.name)
        self.track={'provider':'yandex','id':'123','title':'Fixture','artist':'Fixture','duration':10.}
        self.key=hashlib.sha256(canonical([MODEL_REVISION,'yandex','123',10.]).encode()).hexdigest()
        self.rows=[{'start':float(start),'end':float(start+1),'text':'один','words':[]} for start in (1,3,5)]
        self.result={'lines':self.rows,'language':'ru','growingGrid':False}
        self.refiner=AcousticRefiner(self.root)
        self.refiner.loaded=object()
        self.refiner.load=lambda:None
        self.calls=[]
        self.refiner.line=lambda samples,row,offset:self.calls.append(row['start']) or [{'seconds':row['start']+.1,'endSeconds':row['start']+.5,'start':0,'length':4}]

    def tearDown(self):self.temp.cleanup()

    def work(self):return RefinementContinuation(RefinementSession(self.refiner,Samples()),self.result)

    def test_one_dispatch_refines_one_row_and_does_not_repeat_completed_words(self):
        work=self.work();self.assertIs(work.advance(),work);self.assertEqual(self.calls,[1.])
        self.assertIs(work.advance(),work);self.assertEqual(self.calls,[1.,3.])
        final=work.advance();self.assertEqual(self.calls,[1.,3.,5.]);self.assertTrue(final['qualityComplete'])

    def test_checkpoint_roundtrip_keeps_words_and_attempted_rows_identical(self):
        work=self.work();work.advance();checkpoint=json.loads(json.dumps(work.export()))
        restored=RefinementContinuation.restore(self.refiner,Samples(),checkpoint)
        self.assertEqual(restored.snapshot(),work.snapshot());restored.advance();final=restored.advance()
        self.assertEqual(self.calls,[1.,3.,5.]);self.assertTrue(final['qualityComplete'])

    def test_failure_retains_first_pass_and_already_refined_rows(self):
        work=self.work();work.advance()
        self.refiner.load=lambda:(_ for _ in ()).throw(OSError('fixture'))
        final=work.advance();self.assertFalse(final['qualityComplete']);self.assertTrue(final['lines'][0]['words'])
        self.assertEqual(final['refinementError'],'OSError')

    def test_resident_state_is_reused_and_completion_removes_checkpoint(self):
        work=self.work();work.advance();backlog=RefinementBacklog(self.root/'pending')
        backlog.put(self.key,self.track,False,work,1.5,.1)
        entry=backlog.take();self.assertIs(entry['work'],work);self.assertEqual(entry['elapsed'],1.5)
        self.assertEqual(entry['firstPartial'],.1);self.assertEqual(len(backlog),0)
        backlog.discard(self.key);self.assertFalse(list((self.root/'pending').iterdir()))

    def test_restart_and_pcm_eviction_store_no_audio_and_preserve_acoustic_work(self):
        backlog=RefinementBacklog(self.root/'pending',resident_limit=0)
        work=self.work();work.advance();backlog.put(self.key,self.track,False,work,1.5,.1)
        files=list((self.root/'pending').iterdir());self.assertEqual([path.suffix for path in files],['.json'])
        restarted=RefinementBacklog(self.root/'pending');entry=restarted.take()
        self.assertIsInstance(entry['work'],dict)
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),self.rows,'','ru'))
        restored=processor.restore_refinement(self.track,entry['work']);restored.advance();final=restored.advance()
        self.assertTrue(final['qualityComplete']);self.assertEqual(self.calls,[1.,3.,5.])

    def test_changed_source_text_is_not_merged_with_checkpoint(self):
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),[{**row,'text':'два'} for row in self.rows],'','ru'))
        with self.assertRaisesRegex(SourceUnavailable,'checkpoint-source-changed'):processor.restore_refinement(self.track,self.work().export())

    def test_changed_source_line_onsets_are_not_merged_with_checkpoint(self):
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),[{**row,'start':row['start']+.5} for row in self.rows],'','ru'))
        with self.assertRaisesRegex(SourceUnavailable,'checkpoint-grid-changed'):processor.restore_refinement(self.track,self.work().export())

    def test_exact_source_fingerprint_survives_lossy_plain_text_segmentation(self):
        source='один-один\nодин';state=self.work().export()
        state['result']={**state['result'],'sourceTextSHA256':hashlib.sha256(source.encode()).hexdigest()}
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),[],source,'ru'))
        restored=processor.restore_refinement(self.track,state)
        self.assertEqual(restored.result,state['result']);self.assertTrue(restored.async_model)
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),[],source+' другой текст','ru'))
        with self.assertRaisesRegex(SourceUnavailable,'checkpoint-source-changed'):processor.restore_refinement(self.track,state)

    def test_source_fingerprint_cannot_validate_unrelated_derived_words(self):
        source='один один один';state=self.work().export()
        state['result']={**state['result'],'sourceTextSHA256':hashlib.sha256(source.encode()).hexdigest(),'lines':[{**self.rows[0],'text':'чужие слова'}]}
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),[],source,'ru'))
        with self.assertRaisesRegex(SourceUnavailable,'checkpoint-source-changed'):processor.restore_refinement(self.track,state)

    def test_malformed_fingerprint_cannot_fall_back_to_legacy_matching(self):
        state=self.work().export();state['result']['sourceTextSHA256']=None
        processor=TrackProcessor(self.root,resources={'refiner':self.refiner})
        processor.source=SimpleNamespace(fetch=lambda unused:(Samples(),self.rows,'','ru'))
        with self.assertRaisesRegex(SourceUnavailable,'checkpoint-source-changed'):processor.restore_refinement(self.track,state)

    def test_invalid_source_checkpoint_is_preserved_outside_the_resume_queue(self):
        backlog=RefinementBacklog(self.root/'pending');work=self.work()
        backlog.put(self.key,self.track,False,work,1.5,.1);original=backlog.path(self.key).read_bytes()
        backlog.quarantine(self.key,'checkpoint-source-changed')
        self.assertFalse(backlog.path(self.key).exists());self.assertEqual(len(backlog),0)
        failed=self.root/'refinement-failed'
        self.assertEqual((failed/(self.key+'.json')).read_bytes(),original)
        self.assertEqual(json.loads((failed/(self.key+'.failure.json')).read_text())['reason'],'checkpoint-source-changed')
        self.assertEqual(RefinementBacklog(self.root/'pending').keys(),[])

    def test_checkpoint_checksum_corruption_is_rejected(self):
        backlog=RefinementBacklog(self.root/'pending');backlog.put(self.key,self.track,False,self.work(),0,None)
        path=backlog.path(self.key);envelope=json.loads(path.read_text());envelope['entry']['track']['id']='456';path.write_text(json.dumps(envelope))
        with self.assertRaisesRegex(ValueError,'checksum'):backlog.read(self.key)

    def test_invalid_key_cannot_escape_checkpoint_directory(self):
        backlog=RefinementBacklog(self.root/'pending')
        with self.assertRaises(ValueError):backlog.put('../outside',self.track,False,self.work(),0,None)

    def test_spilled_corrupt_checkpoint_yields_failure_state_without_crashing_dispatcher(self):
        backlog=RefinementBacklog(self.root/'pending',resident_limit=0)
        backlog.put(self.key,self.track,False,self.work(),0,None);backlog.path(self.key).write_text('broken')
        self.assertEqual(backlog.take()['work'],{});self.assertEqual(len(backlog),0)
