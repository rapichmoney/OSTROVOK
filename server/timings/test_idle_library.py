import importlib.util,json,os,tempfile,threading,time,unittest
from pathlib import Path
from idle_library import IdleLibrary


def wait(predicate,seconds=5):
    deadline=time.monotonic()+seconds
    while not predicate():
        if time.monotonic()>deadline:raise TimeoutError('idle library fixture')
        time.sleep(.01)


def track(index):return dict(provider='yandex',id=str(index),title='Fixture',artist='Fixture',duration=10.)


class IdleLibraryTests(unittest.TestCase):
    def test_disabled_default_does_not_read_account(self):
        with tempfile.TemporaryDirectory() as folder:
            pool=IdleLibrary(folder,load_ids=lambda:self.fail('unexpected account access'))
            try:self.assertIsNone(pool.next_track(lambda row:True));self.assertFalse(pool.status()['enabled'])
            finally:pool.close()

    def test_cursor_survives_restart_and_cached_tracks_are_skipped(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'processing.json').write_text('{"idleLikedLibrary":true}')
            calls=[]
            pool=IdleLibrary(root,load_ids=lambda:list(map(str,range(25))),load_tracks=lambda ids:calls.append(ids) or [track(i) for i in ids])
            try:
                self.assertIsNone(pool.next_track(lambda row:False))
                wait(lambda:pool.future.done())
                selected=pool.next_track(lambda row:row['id']=='3')
                self.assertEqual(selected,track(3));self.assertEqual(len(calls[0]),20)
                pool.claim('owned-key');pool.consumed(selected)
            finally:pool.close()
            other=IdleLibrary(root,load_ids=lambda:self.fail('unnecessary playlist reload'))
            try:
                self.assertEqual(other.next_track(lambda row:True),track(4))
                self.assertTrue(other.is_background('owned-key'))
                other.promote('owned-key');self.assertFalse(other.is_background('owned-key'))
            finally:other.close()

    def test_metadata_io_does_not_block_worker_and_failure_has_cooldown(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'processing.json').write_text('{"idleLikedLibrary":true}')
            entered=threading.Event();release=threading.Event();calls=[]
            def load():calls.append(1);entered.set();release.wait(3);raise OSError('fixture')
            pool=IdleLibrary(root,load_ids=load)
            try:
                self.assertIsNone(pool.next_track(lambda row:True));self.assertTrue(entered.wait(2))
                self.assertIsNone(pool.next_track(lambda row:True));release.set();wait(lambda:pool.future.done())
                self.assertIsNone(pool.next_track(lambda row:True));self.assertEqual(pool.status()['error'],'OSError')
                self.assertIsNone(pool.next_track(lambda row:True));self.assertEqual(calls,[1])
            finally:release.set();pool.close()

    def test_empty_playlist_waits_until_daily_refresh(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'processing.json').write_text('{"idleLikedLibrary":true}')
            calls=[];pool=IdleLibrary(root,load_ids=lambda:calls.append(1) or [])
            try:
                pool.next_track(lambda row:True);wait(lambda:pool.future.done())
                for _ in range(10):self.assertIsNone(pool.next_track(lambda row:True))
                self.assertEqual(calls,[1])
            finally:pool.close()

    def test_real_request_runs_while_library_is_parked_then_library_resumes(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'data').mkdir();(root/'data/processing.json').write_text('{"idleLikedLibrary":true,"idleLibraryQuietSeconds":30}')
            previous=os.environ.get('OSTROVOK_TIMING_ROOT');os.environ['OSTROVOK_TIMING_ROOT']=folder
            try:
                spec=importlib.util.spec_from_file_location('idle_worker_fixture',Path(__file__).with_name('metadata_server.py'))
                api=importlib.util.module_from_spec(spec);spec.loader.exec_module(api)
            finally:
                if previous is None:os.environ.pop('OSTROVOK_TIMING_ROOT',None)
                else:os.environ['OSTROVOK_TIMING_ROOT']=previous
            pool=api.IDLE_LIBRARY;pool.load_ids=lambda:['1'];pool.load_tracks=lambda ids:[track(1)]
            api.LAST_CLIENT_REQUEST=time.monotonic()-60
            started=threading.Event();release=threading.Event();fresh=threading.Event();resumed=threading.Event()
            class Processor:
                def __init__(self,*args,**kwargs):self.aligner=object();self.checkpoint=kwargs.get('checkpoint',lambda:None)
                def warmup(self):pass
                def resolve(self,row,publish):
                    if row['id']=='1':
                        started.set();release.wait(3);self.checkpoint();resumed.set()
                    else:fresh.set()
                    return {'lines':[],'qualityComplete':True}
            api.TrackProcessor=Processor;stop=threading.Event();worker=threading.Thread(target=api.worker,args=(stop,),daemon=True);worker.start()
            try:
                self.assertTrue(started.wait(5))
                api.LAST_CLIENT_REQUEST=time.monotonic()
                key=api.key_for(track(2))
                with api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'queued',NULL,0)",(key,))
                api.JOBS.put((key,track(2),False));release.set()
                self.assertTrue(fresh.wait(3));self.assertFalse(resumed.is_set())
                api.LAST_CLIENT_REQUEST=time.monotonic()-60
                self.assertTrue(resumed.wait(3));wait(lambda:api.STATE['activeJobs']==0)
                self.assertEqual(api.snapshot(api.key_for(track(1)))['status'],'ready')
                self.assertEqual(api.JOBS.unfinished_tasks,0)
            finally:
                release.set();stop.set();worker.join(5);pool.close()
                self.assertFalse(worker.is_alive())


if __name__=='__main__':unittest.main()
