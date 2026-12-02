import threading
import time
import unittest
from concurrent.futures import ThreadPoolExecutor
from cooperative_worker import CooperativeGate


class CooperativeWorker(unittest.TestCase):
    def wait(self,predicate):
        deadline=time.monotonic()+3
        while not predicate():
            if time.monotonic()>deadline:self.fail('cooperative worker fixture timed out')
            time.sleep(.001)

    def test_new_song_gets_first_rows_before_old_song_completes(self):
        gate=CooperativeGate();events=[];first=threading.Event();release=threading.Event()
        def old():
            with gate.acquire() as ticket:
                events.append('old-first');first.set();release.wait(3)
                ticket.checkpoint(delivered=True)
                events.append('old-finished')
        def new():
            with gate.acquire() as ticket:
                events.append('new-first');ticket.checkpoint(delivered=True)
        with ThreadPoolExecutor(2) as pool:
            a=pool.submit(old);self.assertTrue(first.wait(3));b=pool.submit(new)
            self.wait(gate.has_fresh_waiter);release.set();a.result(3);b.result(3)
        self.assertLess(events.index('new-first'),events.index('old-finished'))

    def test_only_one_model_inference_is_active_across_interleaved_songs(self):
        gate=CooperativeGate();active=0;maximum=0;outputs=[[],[],[]]
        lock=threading.Lock();ready=threading.Barrier(3)
        def song(index):
            nonlocal active,maximum
            ready.wait(3)
            with gate.acquire() as ticket:
                for word in range(6):
                    with lock:active+=1;maximum=max(maximum,active)
                    time.sleep(.002);outputs[index].append((index,word))
                    with lock:active-=1
                    ticket.checkpoint(delivered=True)
        with ThreadPoolExecutor(3) as pool:
            jobs=[pool.submit(song,index) for index in range(3)]
            for job in jobs:job.result(3)
        self.assertEqual(maximum,1)
        self.assertEqual(outputs,[[(i,w) for w in range(6)] for i in range(3)])

    def test_exception_releases_permit_for_the_next_request(self):
        gate=CooperativeGate()
        with self.assertRaises(ValueError):
            with gate.acquire():raise ValueError('fixture')
        with gate.acquire() as ticket:ticket.checkpoint()

    def test_slow_cache_http_does_not_hold_the_acoustic_permit(self):
        gate=CooperativeGate();entered=threading.Event();release=threading.Event();fresh=threading.Event();events=[]
        def network():
            entered.set()
            if not release.wait(3):raise TimeoutError('fixture HTTP')
            return 'metadata'
        def cache():
            with gate.acquire(2) as ticket:
                self.assertEqual(ticket.source_call(network),'metadata');events.append('cache-inference')
        def song():
            with gate.acquire():events.append('first-rows');fresh.set()
        with ThreadPoolExecutor(2) as pool:
            a=pool.submit(cache)
            try:
                self.assertTrue(entered.wait(3));b=pool.submit(song)
                self.assertTrue(fresh.wait(1));self.assertFalse(a.done());b.result(1)
            finally:release.set()
            a.result(3)
        self.assertEqual(events,['first-rows','cache-inference'])

    def test_source_exception_reacquires_before_unwinding_and_leaves_gate_usable(self):
        gate=CooperativeGate()
        with self.assertRaisesRegex(OSError,'HTTP fixture'):
            with gate.acquire(2) as ticket:
                ticket.source_call(lambda:(_ for _ in ()).throw(OSError('HTTP fixture')))
        with gate.acquire():self.assertIsNotNone(gate.active)
        self.assertIsNone(gate.active);self.assertEqual(gate.waiting,[])

    def test_processors_share_models_but_keep_song_rejections_separate(self):
        from provider import TrackProcessor
        weights=object();phonetic=object();source=object()
        resources={'aligner':weights,'phonetic':phonetic,'source':source}
        first=TrackProcessor('.',resources=resources);second=TrackProcessor('.',resources=resources)
        self.assertIs(first.aligner,second.aligner);self.assertIs(first.source,second.source)
        self.assertIs(first.phonetic_model,second.phonetic_model)
        first.phonetic_rejections.append({'start':1})
        self.assertEqual(second.phonetic_rejections,[])

    def test_background_work_yields_to_fresh_song(self):
        gate=CooperativeGate();entered=threading.Event();release=threading.Event();order=[]
        def background():
            with gate.acquire(2) as ticket:
                entered.set();release.wait(3);ticket.checkpoint();order.append('background')
        def foreground():
            with gate.acquire():order.append('foreground')
        with ThreadPoolExecutor(2) as pool:
            a=pool.submit(background);self.assertTrue(entered.wait(3));b=pool.submit(foreground)
            self.wait(gate.has_fresh_waiter);release.set();a.result(3);b.result(3)
        self.assertEqual(order,['foreground','background'])

    def test_refinement_demotes_itself_before_continuing_acoustic_work(self):
        gate=CooperativeGate();entered=threading.Event();release=threading.Event();order=[]
        def song():
            with gate.acquire() as ticket:
                entered.set();release.wait(3);ticket.background()
                order.append('quality');self.assertEqual(ticket.priority,2)
        def fresh():
            with gate.acquire():order.append('first-rows')
        with ThreadPoolExecutor(2) as pool:
            a=pool.submit(song);self.assertTrue(entered.wait(3));b=pool.submit(fresh)
            self.wait(gate.has_fresh_waiter);release.set();a.result(3);b.result(3)
        self.assertEqual(order,['first-rows','quality'])


if __name__=='__main__':unittest.main()
