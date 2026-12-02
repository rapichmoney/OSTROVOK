import unittest
import importlib.util,json,os,tempfile,threading,time
from pathlib import Path
from types import SimpleNamespace
from worker_slice_fixture import run
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation,QUALITY_POLICY
from refinement_backlog import RefinementBacklog


class WorkerSlices(unittest.TestCase):
    def test_only_one_cache_acquisition_runs_while_fresh_tracks_keep_a_free_slot(self):
        with tempfile.TemporaryDirectory() as temporary:
            previous=os.environ.get('OSTROVOK_TIMING_ROOT');os.environ['OSTROVOK_TIMING_ROOT']=temporary
            try:
                spec=importlib.util.spec_from_file_location('source_wait_fixture',Path(__file__).with_name('metadata_server.py'))
                api=importlib.util.module_from_spec(spec);spec.loader.exec_module(api)
            finally:
                if previous is None:os.environ.pop('OSTROVOK_TIMING_ROOT',None)
                else:os.environ['OSTROVOK_TIMING_ROOT']=previous
            entered=threading.Event();release=threading.Event();fresh=threading.Event();checks=[];admissions=[]
            original=api.JOBS.get_admissible
            def admissible(*args,**kwargs):admissions.append(time.monotonic());return original(*args,**kwargs)
            api.JOBS.get_admissible=admissible
            class Processor:
                def __init__(self,*args,**kwargs):
                    self.aligner=object();self.phonetic_model=None;self.playback=lambda:0.
                    self.source_call=kwargs.get('source_call',lambda operation:operation())
                def warmup(self):pass
                def resolve(self,track,publish):fresh.set();return {'lines':[],'qualityComplete':True}
                def resolve_cached(self,track,cached,publish):
                    def acquire():
                        checks.append(track['id']);entered.set()
                        if not release.wait(5):raise TimeoutError('cache source fixture')
                    self.source_call(acquire)
                    return {**cached,'_cacheReuseKind':'check'}
            api.TrackProcessor=Processor
            def enqueue(index,refresh):
                track={'provider':'yandex','id':str(index),'title':'Fixture','artist':'Fixture','duration':10.}
                key=api.key_for(track)
                with api.database() as db:db.execute('INSERT INTO tracks VALUES (?,?,?,0)',(key,'ready' if refresh else 'queued',json.dumps({'lines':[],'qualityComplete':True})))
                api.JOBS.put((key,track,refresh));return key
            stop=threading.Event();worker=threading.Thread(target=api.worker,args=(stop,),daemon=True)
            enqueue(0,True);worker.start()
            try:
                self.assertTrue(entered.wait(3))
                for index in (1,2,3):enqueue(index,True)
                key=enqueue(4,False)
                self.assertTrue(fresh.wait(2));self.assertEqual(checks,['0'])
                time.sleep(.2)
                self.assertLess(len(admissions),30,'blocked refresh queue must sleep instead of spinning')
                self.assertEqual(api.JOBS.qsize(),3)
                release.set();deadline=time.monotonic()+4
                while (len(checks)!=4 or api.STATE['activeJobs']) and time.monotonic()<deadline:time.sleep(.005)
                self.assertEqual(checks,['0','1','2','3']);self.assertEqual(api.snapshot(key)['status'],'ready')
            finally:
                release.set();stop.set();worker.join(5)
                self.assertFalse(worker.is_alive())

    def test_fifth_track_starts_before_four_background_tracks_finish_and_single_inference_is_preserved(self):
        report=run()
        self.assertEqual(report['oldTracksCompleteAtFifth'],0)
        self.assertEqual(report['maximumActiveInference'],1)
        self.assertEqual(report['readyTracks'],5);self.assertTrue(report['complete'])
        self.assertEqual(len(set(report['finalWordHashes'])),1)

    def test_signed_metadata_http_requests_retain_the_same_fifth_track_priority(self):
        report=run(signed_http=True)
        self.assertEqual(report['oldTracksCompleteAtFifth'],0)
        self.assertTrue(report['complete']);self.assertEqual(report['maximumActiveInference'],1)

    def restart(self,refresh=False,completed=False):
        with tempfile.TemporaryDirectory() as temporary:
            previous=os.environ.get('OSTROVOK_TIMING_ROOT');os.environ['OSTROVOK_TIMING_ROOT']=temporary
            try:
                spec=importlib.util.spec_from_file_location('restart_fixture',Path(__file__).with_name('metadata_server.py'))
                api=importlib.util.module_from_spec(spec);spec.loader.exec_module(api)
            finally:
                if previous is None:os.environ.pop('OSTROVOK_TIMING_ROOT',None)
                else:os.environ['OSTROVOK_TIMING_ROOT']=previous
            track={'provider':'yandex','id':'123','title':'Fixture','artist':'Fixture','duration':10.};key=api.key_for(track)
            rows=[{'start':float(start),'end':float(start+1),'text':'я','words':[]} for start in (1,3,5)]
            class Samples:
                def __len__(self):return 160000
                def __getitem__(self,key):return self
            calls=[];restores=[];entered=threading.Event();release=threading.Event()
            refiner=AcousticRefiner(Path(temporary));refiner.load=lambda:None
            def line(samples,row,offset):
                calls.append(row['start'])
                if row['start']==5.:entered.set();release.wait(3)
                return [{'seconds':row['start']+.1,'endSeconds':row['start']+.5,'start':0,'length':1}]
            refiner.line=line
            work=RefinementContinuation(RefinementSession(refiner,Samples()),{'lines':rows,'language':'ru','wordPolicy':api.WORD_POLICY})
            work.advance();work.advance()
            backlog=RefinementBacklog(api.DATA/'refinement')
            backlog.put(key,track,refresh,work,12.,.25)
            value={**work.snapshot(),'model':api.MODEL_REVISION,'track':track,'wordPolicy':api.WORD_POLICY,'qualityPolicy':QUALITY_POLICY,'qualityComplete':completed}
            with api.database() as db:db.execute('INSERT INTO tracks VALUES (?,?,?,0)',(key,'ready' if refresh or completed else 'interrupted',json.dumps(value)))
            class Processor:
                def __init__(self,*args,**kwargs):self.aligner=object();self.phonetic_model=None;self.playback=lambda:0.
                def warmup(self):pass
                def restore_refinement(self,track,state):restores.append(track['id']);return RefinementContinuation.restore(refiner,Samples(),state)
            api.TrackProcessor=Processor;stop=threading.Event();worker=threading.Thread(target=api.worker,args=(stop,),daemon=True);worker.start()
            try:
                if completed:
                    deadline=time.monotonic()+3
                    while backlog.path(key).exists() and time.monotonic()<deadline:time.sleep(.005)
                    self.assertFalse(backlog.path(key).exists());self.assertEqual(restores,[])
                else:
                    self.assertTrue(entered.wait(3));self.assertEqual(api.snapshot(key)['refreshing'],refresh)
                    release.set();deadline=time.monotonic()+3
                    while (api.snapshot(key)['status']!='ready' or api.snapshot(key)['refreshing'] or backlog.path(key).exists()) and time.monotonic()<deadline:time.sleep(.005)
                    final=api.snapshot(key)
                    self.assertEqual(final['status'],'ready');self.assertTrue(final['result']['qualityComplete'])
                    self.assertEqual(final['result']['firstPartialSeconds'],.25)
                    self.assertEqual(calls,[1.,3.,5.]);self.assertEqual(restores,['123'])
                    self.assertFalse(backlog.path(key).exists())
            finally:
                release.set();stop.set();worker.join(4)
                if worker.is_alive():self.fail('restart fixture worker did not stop')

    def test_service_restart_resumes_checkpoint_without_recalculating_finished_rows(self):self.restart()
    def test_cache_upgrade_restart_keeps_refresh_subscription_until_completed(self):self.restart(refresh=True)
    def test_stale_checkpoint_cannot_reopen_already_completed_cache(self):self.restart(completed=True)
