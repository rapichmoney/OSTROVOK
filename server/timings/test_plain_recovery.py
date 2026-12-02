import copy,unittest
from pathlib import Path
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation
from plain_recovery import gaps_from_segments,gaps_from_cached_text,recovery_context,materialize_recovery
from word_policy import spans
from alignment import normalized


class PlainRecovery(unittest.TestCase):
    def setUp(self):
        self.rows=[{'start':0.,'end':1.,'text':'Intro','words':[{'seconds':.1,'endSeconds':.4,'start':0,'length':5}]},
                   {'start':1.1,'end':2.6,'text':'Первый текст','words':[]},
                   {'start':4.,'end':5.5,'text':'Дальше песня','words':[]},
                   {'start':6.,'end':7.,'text':'Outro','words':[{'seconds':6.3,'endSeconds':6.5,'start':0,'length':5}]}]
        self.gap={'beforeStart':1.1,'beforeText':'Первый текст','afterStart':4.,'afterText':'Дальше песня','texts':['Потом ещё']}
        self.context=recovery_context(self.rows,self.gap,8.)
        times=[(1.05,1.4),(1.6,2.),(2.1,2.6),(3.2,3.7),(4.1,4.5),(4.7,5.1)]
        self.anchors=[{'seconds':a,'endSeconds':b,'start':start,'length':length}
                      for (token,start,length),(a,b) in zip(spans(self.context['line']),times) if normalized(token.group())]

    def test_only_bounded_source_deletions_acquire_recovery_contexts(self):
        failed={'start':2.6,'end':2.6,'text':'Потом ещё'}
        segments=[self.rows[1],failed,self.rows[2]]
        self.assertEqual(gaps_from_segments(segments),[self.gap])
        self.assertEqual(gaps_from_segments([failed,self.rows[2]]),[])
        self.assertEqual(gaps_from_segments([self.rows[1],failed]),[])
        self.assertIsNone(recovery_context(self.rows,self.gap,1.))
        distant=copy.deepcopy(self.rows);distant[2]['end']=30.
        self.assertIsNone(recovery_context(distant,self.gap,40.))

    def test_cached_source_check_distinguishes_deletions_from_recording_mismatches(self):
        source='Intro\nПервый текст\nПотом ещё\nДальше песня\nOutro'
        self.assertEqual(gaps_from_cached_text(source,self.rows),[self.gap])
        self.assertIsNone(gaps_from_cached_text('Different\n'+source,self.rows))
        self.assertIsNone(gaps_from_cached_text(source.replace('Первый текст','Другой текст'),self.rows))

    def test_linebreaks_and_punctuation_alone_do_not_trigger_audio_download(self):
        self.assertEqual(gaps_from_cached_text('Intro Первый\nтекст, Дальше песня! Outro',self.rows),[])

    def cached_processor(self,plain):
        from provider import TrackProcessor,WORD_POLICY
        from acoustic_refinement import QUALITY_POLICY
        from types import SimpleNamespace
        calls=[]
        class Source:
            def isolated(self):calls.append('isolated');return self
            def fetch_text_checkpointed(self,track,checkpoint):calls.append('text');return object(),[],plain,'ru'
            def fetch_audio_checkpointed(self,recording,checkpoint):calls.append('audio');return [0.]*128000
            def close(self):calls.append('close')
        processor=TrackProcessor('.',resources={'source':Source()},refinement_enabled=True,defer_refinement=True,
            source_call=lambda operation:(calls.append('permit-released'),operation())[1])
        cached={'lines':copy.deepcopy(self.rows),'wordPolicy':WORD_POLICY,'qualityPolicy':QUALITY_POLICY,
                'qualityComplete':True,'language':'ru','growingGrid':True,'firstPassSeconds':30.,'computeSeconds':100.}
        return processor,cached,calls

    def test_unchanged_cached_text_needs_neither_audio_nor_model(self):
        processor,cached,calls=self.cached_processor('\n'.join(row['text'] for row in self.rows))
        result=processor.resolve_cached({},cached)
        self.assertEqual(calls,['isolated','permit-released','text','close'])
        self.assertEqual(result['lines'],cached['lines']);self.assertNotIn('refiner',processor.resources)
        self.assertEqual(result['computeSeconds'],100.);self.assertEqual(result['_cacheReuseKind'],'check')

    def test_cached_missing_row_schedules_only_its_short_context(self):
        processor,cached,calls=self.cached_processor('Intro\nПервый текст\nПотом ещё\nДальше песня\nOutro')
        work=processor.resolve_cached({},cached)
        self.assertEqual(calls,['isolated','permit-released','text','audio','close'])
        self.assertTrue(work.cache_repair);self.assertEqual(work.plain_gaps,[self.gap])
        self.assertIsNone(work.session.choose(work.result,False))
        self.assertEqual(work.snapshot()['plainRecovery']['pending'],1)

    def test_changed_source_falls_back_with_the_download_already_acquired(self):
        processor,cached,calls=self.cached_processor('Completely different lyrics')
        processor.resolve=lambda track,publish,inputs:inputs
        samples,lines,text,language=processor.resolve_cached({},cached)
        self.assertEqual(calls.count('audio'),1);self.assertEqual(calls[-1],'close')
        self.assertEqual(text,'Completely different lyrics');self.assertEqual(len(samples),128000)

    def test_isolated_http_client_closes_after_source_failure(self):
        processor,cached,calls=self.cached_processor('')
        processor.source.fetch_text_checkpointed=lambda *args:(_ for _ in ()).throw(OSError('fixture'))
        with self.assertRaises(OSError):processor.resolve_cached({},cached)
        self.assertEqual(calls[-1],'close');self.assertNotIn('audio',calls)

    def test_repair_inserts_source_words_and_preserves_every_outside_row(self):
        original=copy.deepcopy(self.rows)
        result=materialize_recovery(self.rows,self.gap,self.anchors,8.)
        self.assertEqual([row['text'] for row in result],['Intro','Первый текст','Потом ещё','Дальше песня','Outro'])
        self.assertIs(result[0],self.rows[0]);self.assertIs(result[-1],self.rows[-1])
        self.assertEqual(self.rows,original)
        self.assertEqual([row['start'] for row in result],[0.,1.05,2.1,4.1,6.])
        self.assertEqual(sum(len(row['words']) for row in result),8)

    def test_a_missing_word_is_estimated_between_kept_acoustic_anchors(self):
        anchors=[word for index,word in enumerate(self.anchors) if index!=3]
        result=materialize_recovery(self.rows,self.gap,anchors,8.)
        self.assertFalse(result[2]['words'][0].get('estimated',False))
        self.assertTrue(result[2]['words'][1]['estimated'])
        self.assertEqual(result[2]['words'][1]['seconds'],2.6)
        self.assertEqual(result[2]['words'][1]['endSeconds'],4.1)

    def test_a_missing_leading_word_uses_the_previous_acoustic_end(self):
        anchors=[word for index,word in enumerate(self.anchors) if index!=2]
        result=materialize_recovery(self.rows,self.gap,anchors,8.)
        self.assertEqual(result[2]['start'],2.)
        self.assertTrue(result[2]['words'][0]['estimated'])
        self.assertEqual(result[2]['words'][0]['endSeconds'],3.2)

    def test_a_context_without_evidence_for_one_source_row_is_not_published(self):
        self.assertIsNone(materialize_recovery(self.rows,self.gap,self.anchors[:2]+self.anchors[4:],8.))

    def test_invalid_or_overlapping_word_spans_never_replace_cached_rows(self):
        for change in ({'seconds':float('nan')},{'start':999},{'length':1},{'seconds':1.3},{'estimated':True},{'start':0,'length':6}):
            anchors=copy.deepcopy(self.anchors);anchors[1].update(change)
            self.assertIsNone(materialize_recovery(self.rows,self.gap,anchors,8.))

    def test_previous_acoustic_words_cannot_be_cut_off_by_a_new_boundary(self):
        self.rows[0]['words'][0]['endSeconds']=1.2
        self.assertIsNone(materialize_recovery(self.rows,self.gap,self.anchors,8.))

    def test_the_following_source_row_cannot_be_overwritten(self):
        self.rows[-1]['start']=5.
        self.assertIsNone(materialize_recovery(self.rows,self.gap,self.anchors,8.))

    def test_repeated_ambiguous_neighbors_are_rejected(self):
        rows=[self.rows[0],self.rows[1],{**self.rows[1],'start':1.2},*self.rows[2:]]
        self.assertIsNone(recovery_context(rows,self.gap,8.))

    def test_unicode_offsets_remain_utf16_across_inserted_newlines(self):
        self.rows[1]['text']='😀 Первый';self.gap['beforeText']='😀 Первый'
        context=recovery_context(self.rows,self.gap,8.)
        times=[(1.05,2.),(2.1,2.6),(3.2,3.7),(4.1,4.5),(4.7,5.1)]
        words=[(token,start,length) for token,start,length in spans(context['line']) if normalized(token.group())]
        anchors=[{'seconds':a,'endSeconds':b,'start':start,'length':length}
                 for (token,start,length),(a,b) in zip(words,times)]
        result=materialize_recovery(self.rows,self.gap,anchors,8.)
        self.assertEqual(result[1]['words'][0]['start'],3)
        self.assertEqual(result[2]['words'][0]['start'],0)
        self.assertEqual(result[3]['words'][0]['start'],0)

    def continuation(self,anchors=None,async_model=False):
        class Samples:
            def __len__(self):return 128000
            def __getitem__(self,key):return self
        calls=[];refiner=AcousticRefiner(Path('.'));refiner.load=lambda:None
        def line(samples,row,offset):
            calls.append(row['text'])
            if '\n' in row['text']:return self.anchors if anchors is None else anchors
            token,start,length=next(token for token in spans(row) if normalized(token[0].group()))
            return [{'seconds':row['start']+.1,'endSeconds':row['start']+.3,'start':start,'length':length}]
        refiner.line=line
        work=RefinementContinuation(RefinementSession(refiner,Samples()),{'lines':copy.deepcopy(self.rows),'language':'ru','growingGrid':True},
                                    plain_gaps=[copy.deepcopy(self.gap)],plain_checked=True,async_model=async_model)
        return work,calls

    def test_one_short_row_precedes_the_recovery_and_each_dispatch_has_one_inference(self):
        work,calls=self.continuation()
        self.assertIs(work.advance(),work);self.assertEqual(calls,['Intro'])
        self.assertEqual(work.snapshot()['plainRecovery']['pending'],1)
        self.assertIs(work.advance(),work);self.assertEqual(len(calls),2);self.assertIn('\n',calls[1])
        result=work.advance()
        self.assertIsInstance(result,dict);self.assertEqual(len(calls),3)
        self.assertTrue(result['qualityComplete']);self.assertEqual(result['plainRecovery']['repaired'],1)
        self.assertEqual([row['text'] for row in result['lines']],['Intro','Первый текст','Потом ещё','Дальше песня','Outro'])

    def test_recovery_resumes_without_repeating_the_already_completed_short_row(self):
        work,calls=self.continuation();work.advance();state=work.export()
        resumed=RefinementContinuation.restore(work.session.refiner,work.session.samples,state)
        resumed.advance();result=resumed.advance()
        self.assertEqual(calls.count('Intro'),1)
        self.assertEqual(result['plainRecovery']['repaired'],1)
        self.assertEqual(len(result['lines']),5)

    def test_unreliable_recovery_keeps_the_complete_previous_grid_and_finishes_other_rows(self):
        work,calls=self.continuation(anchors=[])
        for _ in range(10):
            result=work.advance()
            if isinstance(result,dict):break
        self.assertIsInstance(result,dict)
        self.assertEqual([row['text'] for row in result['lines']],[row['text'] for row in self.rows])
        self.assertEqual(result['plainRecovery']['failed'],1)
        self.assertEqual(result['plainRecovery']['pending'],0)
        self.assertEqual(sum('\n' in row for row in calls),1)

    def test_pending_model_load_does_not_consume_a_recovery_checkpoint(self):
        work,calls=self.continuation(async_model=True)
        work.session.refiner.ready_async=lambda:False
        state=copy.deepcopy(work.export())
        self.assertIs(work.advance(),work)
        self.assertEqual(work.export(),state);self.assertEqual(calls,[])

    def test_a_disabled_acoustic_session_does_not_restart_loading_for_a_recovery(self):
        work,calls=self.continuation(async_model=True)
        work.session.disabled=True;work.session.error='fixture'
        work.session.refiner.ready_async=lambda:(_ for _ in ()).throw(AssertionError('unexpected load'))
        result=work.advance()
        self.assertFalse(result['qualityComplete']);self.assertEqual(result['refinementError'],'fixture')
        self.assertEqual(calls,[])


if __name__=='__main__':unittest.main()
