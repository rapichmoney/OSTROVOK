import importlib.util,os,tempfile,threading,time,unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from model_loading import DeferredModelLoad
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation


def wait(predicate,seconds=4):
    deadline=time.monotonic()+seconds
    while not predicate():
        if time.monotonic()>deadline:raise TimeoutError('model loader fixture did not finish')
        time.sleep(.005)


class ModelLoading(unittest.TestCase):
    def test_a_pending_load_is_shared_without_blocking_its_callers(self):
        entered=threading.Event();release=threading.Event();calls=[]
        def load():calls.append(1);entered.set();release.wait(10)
        loader=DeferredModelLoad(load)
        try:
            self.assertFalse(loader.ready());self.assertTrue(entered.wait(4))
            for _ in range(100):self.assertFalse(loader.ready())
            self.assertTrue(loader.pending);self.assertEqual(calls,[1])
        finally:release.set();wait(lambda:not loader.pending)
        self.assertTrue(loader.ready())

    def test_a_load_failure_has_a_cooldown_without_stopping_fresh_work(self):
        calls=[];clock=[0.]
        def load():
            calls.append(1)
            if len(calls)==1:raise OSError('fixture')
        with patch('model_loading.time',SimpleNamespace(monotonic=lambda:clock[0])):
            loader=DeferredModelLoad(load)
            try:loader.ready()
            except OSError:pass
            wait(lambda:not loader.pending)
            for _ in range(2):
                with self.assertRaises(OSError):loader.ready()
            self.assertEqual(len(calls),1);clock[0]=121
            loader.ready();wait(lambda:not loader.pending)
            self.assertTrue(loader.ready());self.assertEqual(len(calls),2)

    def test_a_failed_loader_releases_its_partial_model_objects(self):
        import gc,weakref
        references=[]
        class PartialModel:pass
        def load():
            partial=PartialModel();references.append(weakref.ref(partial));raise RuntimeError('fixture')
        loader=DeferredModelLoad(load)
        try:loader.ready()
        except RuntimeError:pass
        wait(lambda:not loader.pending)
        with self.assertRaises(RuntimeError):loader.ready()
        gc.collect();self.assertIsNone(references[0]())

    def test_new_first_pass_is_admitted_while_acoustic_model_is_still_loading(self):
        with tempfile.TemporaryDirectory() as temporary:
            previous=os.environ.get('OSTROVOK_TIMING_ROOT');os.environ['OSTROVOK_TIMING_ROOT']=temporary
            try:
                spec=importlib.util.spec_from_file_location('cold_queue_fixture',Path(__file__).with_name('metadata_server.py'))
                api=importlib.util.module_from_spec(spec);spec.loader.exec_module(api)
            finally:
                if previous is None:os.environ.pop('OSTROVOK_TIMING_ROOT',None)
                else:os.environ['OSTROVOK_TIMING_ROOT']=previous
            entered=threading.Event();release=threading.Event();first=[threading.Event(),threading.Event()];calls=[];load_calls=[]
            refiner=AcousticRefiner(Path(temporary))
            def load():load_calls.append(1);entered.set();release.wait(20);refiner.loaded=object()
            refiner.load=load
            refiner.line=lambda samples,row,offset:calls.append(row['start']) or [{'seconds':row['start']+.1,'endSeconds':row['start']+.5,'start':0,'length':4}]
            class Samples:
                def __len__(self):return 160000
                def __getitem__(self,key):return self
            class Processor:
                def __init__(self,*args,**kwargs):
                    self.aligner=object();self.phonetic_model=None;self.playback=lambda:0.
                    kwargs['resources']['refiner']=refiner
                def warmup(self):pass
                def resolve(self,track,publish):
                    result={'lines':[{'start':1.,'end':3.,'text':'один','words':[]}],'language':'ru'}
                    publish(result);first[int(track['id'])].set()
                    return RefinementContinuation(RefinementSession(refiner,Samples()),result,async_model=True)
            api.TrackProcessor=Processor;stop=threading.Event();thread=threading.Thread(target=api.worker,args=(stop,),daemon=True);thread.start();keys=[]
            def enqueue(index):
                track={'provider':'yandex','id':str(index),'title':'Fixture','artist':'Fixture','duration':10.};key=api.key_for(track);keys.append(key)
                with api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'queued',NULL,?)",(key,time.time()))
                api.JOBS.put((key,track,False))
            try:
                enqueue(0);self.assertTrue(first[0].wait(6));self.assertTrue(entered.wait(6))
                enqueue(1);self.assertTrue(first[1].wait(6))
                self.assertFalse(release.is_set());self.assertEqual(calls,[]);self.assertEqual(load_calls,[1])
                release.set();wait(lambda:all(api.snapshot(key)['status']=='ready' for key in keys),30)
                self.assertTrue(all(api.snapshot(key)['result']['qualityComplete'] for key in keys))
            finally:
                release.set();stop.set();thread.join(6)
                if thread.is_alive():self.fail('model-loading fixture worker did not stop')
