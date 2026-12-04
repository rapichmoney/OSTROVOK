"""Deterministic queue-pressure fixture; never loads models or the live database."""
import hashlib
import importlib.util
import json
import os
import tempfile
import threading
import time
from pathlib import Path
from acoustic_refinement import AcousticRefiner,RefinementSession,RefinementContinuation
from alignment import canonical


def run(module_path=None,signed_http=False):
    with tempfile.TemporaryDirectory() as temporary:
        previous=os.environ.get('OSTROVOK_TIMING_ROOT');os.environ['OSTROVOK_TIMING_ROOT']=temporary
        try:
            spec=importlib.util.spec_from_file_location('queue_pressure_fixture',module_path or Path(__file__).with_name('metadata_server.py'))
            api=importlib.util.module_from_spec(spec);spec.loader.exec_module(api)
        finally:
            if previous is None:os.environ.pop('OSTROVOK_TIMING_ROOT',None)
            else:os.environ['OSTROVOK_TIMING_ROOT']=previous
        first=[threading.Event() for i in range(5)];completed=[];keys=[];inference_active=0;maximum=0;lock=threading.Lock()
        class Samples:
            def __len__(self):return 1600000
            def __getitem__(self,key):return self
        refiner=AcousticRefiner(Path(temporary));refiner.load=lambda:None
        def line(samples,row,offset):
            nonlocal inference_active,maximum
            with lock:inference_active+=1;maximum=max(maximum,inference_active)
            time.sleep(.008)
            with lock:inference_active-=1
            return [{'seconds':row['start']+.1,'endSeconds':row['start']+.5,'start':0,'length':1}]
        refiner.line=line
        class Processor:
            def __init__(self,*args,**kwargs):
                self.aligner=object();self.phonetic_model=None;self.checkpoint=kwargs.get('checkpoint',lambda:None)
                self.playback=kwargs.get('playback',lambda:0.);self.defer=kwargs.get('defer_refinement',False)
            def warmup(self):pass
            def resolve(self,track,publish):
                index=int(track['id']);rows=[{'start':float(start),'end':float(start+1),'text':'я','words':[]} for start in range(0,60,2)]
                result={'lines':rows,'language':'ru','growingGrid':False}
                publish(result);first[index].set()
                session=RefinementSession(refiner,Samples(),checkpoint=self.checkpoint)
                if self.defer:return RefinementContinuation(session,result)
                return session.finish(result,publish)
        api.TrackProcessor=Processor;stop=threading.Event();thread=threading.Thread(target=api.worker,args=(stop,),daemon=True);thread.start()
        server=http=None
        if signed_http:
            import base64,urllib.request
            from test_metadata_api import Signer
            signer=Signer();server=api.ThreadingHTTPServer(('127.0.0.1',0),api.Handler)
            http=threading.Thread(target=server.serve_forever,daemon=True);http.start()
            def post(path,payload):
                raw=json.dumps(payload).encode();request=urllib.request.Request('http://127.0.0.1:'+str(server.server_port)+path,data=raw,headers=signer.headers(path,raw))
                with urllib.request.urlopen(request,timeout=4) as response:return json.load(response)
            post('/v1/devices/register',{'publicKey':base64.b64encode(signer.public).decode()})
        def enqueue(index):
            track={'provider':'yandex','id':str(index),'title':'Fixture','artist':'Fixture','duration':100.};key=api.key_for(track);keys.append(key)
            if signed_http:post('/v1/resolve',{'track':track})
            else:
                with api.database() as db:db.execute("INSERT INTO tracks VALUES (?,'queued',NULL,?)",(key,time.time()))
                api.JOBS.put((key,track,False))
        try:
            for i in range(4):
                enqueue(i)
                if not first[i].wait(4):raise ValueError('initial job not admitted')
            began=time.monotonic();enqueue(4)
            if not first[4].wait(6):raise ValueError('fifth request not admitted')
            waited=time.monotonic()-began
            at_fifth=[index for index,key in enumerate(keys[:4]) if api.snapshot(key)['status']=='ready']
            # Completion includes 150 atomic checkpoint and SQLite writes. Keep
            # the admission deadline above strict; disk completion on a busy
            # deployment host is not a latency assertion for the scheduler.
            deadline=time.monotonic()+120
            while any(api.snapshot(key)['status']!='ready' for key in keys):
                if time.monotonic()>deadline:
                    states=[api.snapshot(key) for key in keys]
                    raise ValueError('fixture work did not finish: '+json.dumps({'states':[state['status'] for state in states],'active':api.STATE.get('activeJobs'),'queued':api.JOBS.qsize()}))
                time.sleep(.005)
            results=[api.snapshot(key)['result'] for key in keys]
            return {'signedHttp':signed_http,'firstFifthSeconds':waited,'oldTracksCompleteAtFifth':len(at_fifth),'maximumActiveInference':maximum,
                'readyTracks':len(results),'finalWordHashes':[hashlib.sha256(canonical(result['lines']).encode()).hexdigest() for result in results],
                'complete':all(result.get('qualityComplete') is True for result in results)}
        finally:
            stop.set();thread.join(6)
            if server:server.shutdown();server.server_close();http.join(3)
            if thread.is_alive():raise RuntimeError('queue fixture did not stop')


if __name__=='__main__':
    import sys
    print(json.dumps(run(next((value for value in sys.argv[1:] if value!='--http'),None),'--http' in sys.argv)))
