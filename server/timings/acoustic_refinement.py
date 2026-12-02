"""Optional second acoustic pass. First-pass delivery never waits for this model."""
import re
import time
import threading
from alignment import configure_threads
from word_policy import accepted_words,interpolate,statistics,missing_words

QUALITY_POLICY='ru-ctc-refinement-v1'
REFINEMENT_SCHEDULER='incremental-rows-v1'


class AcousticRefiner:
    def __init__(self,root):
        self.root=root;self.loaded=None;self.seconds_per_audio=None;self.model_lock=threading.Lock();self.loader_lock=threading.Lock();self.loader=None

    @property
    def loading(self):return self.loader is not None and self.loader.pending

    def ready_async(self):
        if self.loaded is not None:return True
        with self.loader_lock:
            if self.loader is None:
                from model_loading import DeferredModelLoad
                self.loader=DeferredModelLoad(self.load)
            loader=self.loader
        if not loader.ready():return False
        if self.loaded is None:raise ValueError('acoustic-model-not-loaded')
        return True

    def load(self):
        with self.model_lock:
            if self.loaded is not None:return self.loaded
            import torchaudio,whisperx
            configure_threads()
            from model_cache import cached_snapshot
            cache=self.root/'models/ctc'
            cached=cached_snapshot(cache,'jonatasgrosman/wav2vec2-large-xlsr-53-russian',('config.json','preprocessor_config.json','vocab.json','special_tokens_map.json'),('model.safetensors','pytorch_model.bin'))
            model,metadata=whisperx.load_align_model('ru','cpu',model_name=cached,model_dir=str(cache))
            self.loaded=model,metadata['dictionary'],torchaudio.pipelines.MMS_FA.get_aligner()
        return self.loaded

    def line(self,samples,line,offset):
        import torch
        model,dictionary,align=self.load()
        words=re.findall(r'\S+',line['text'])
        characters=[[c for c in word.lower() if c.isalnum()] for word in words]
        supported=[i for i,word in enumerate(characters) if word and all(c in dictionary for c in word)]
        if not supported:return []
        with torch.inference_mode():
            emissions=model(torch.as_tensor(samples).unsqueeze(0))[0].log_softmax(-1)
            spans=align(emissions[0],[[dictionary[c] for c in characters[i]] for i in supported])
        groups=dict(zip(supported,spans));step=len(samples)/16000/emissions.shape[1]
        stamped=[{'word':word,'start':group[0].start*step if group else 0,'end':group[-1].end*step if group else 0,
            'probability':sum(s.score*(s.end-s.start) for s in group)/max(1,sum(s.end-s.start for s in group))}
            for i,word in enumerate(words) for group in [groups.get(i,[])]]
        return accepted_words(line,{'words':stamped},offset,minimum_confidence=.03)

    def refine(self,samples,result,publish,checkpoint=lambda:None,playback=lambda:0.):
        return RefinementSession(self,samples,playback,checkpoint).finish(result,publish)

    def expected_seconds(self,audio_seconds):
        # Until the first measurement, allow a full acoustic window to finish.
        return max(2.,audio_seconds*(self.seconds_per_audio if self.seconds_per_audio is not None else 1.5))

    def observe_seconds(self,audio_seconds,elapsed):
        ratio=elapsed/max(.1,audio_seconds)
        self.seconds_per_audio=ratio if self.seconds_per_audio is None else self.seconds_per_audio*.7+ratio*.3


class RefinementSession:
    """Per-recording acoustic state; only closed, committed source rows are used."""
    def __init__(self,refiner,samples,playback=lambda:0.,checkpoint=lambda:None):
        self.refiner=refiner;self.samples=samples;self.playback=playback;self.checkpoint=checkpoint
        self.accepted={};self.attempted=set();self.failures=0;self.last_cost=0.;self.started=False
        self.disabled=False;self.error=None

    @staticmethod
    def context(rows,index):
        original=rows[index]
        end=max(original['end'],rows[index+1]['start'] if index+1<len(rows) else original['end'])
        return {**original,'end':end}

    @staticmethod
    def key(line):return line['start'],line['end'],line['text']

    def reusable_row(self,rows,index):
        row=self.accepted.get(self.key(self.context(rows,index)))
        if row and row.get('words') and not any(word.get('estimated') for word in row['words']) and not missing_words(row,row['words']):
            return row
        return None

    def overlay(self,result,complete=False):
        if not self.started:return result
        rows=[self.accepted.get(self.key(self.context(result['lines'],i)),row) for i,row in enumerate(result['lines'])]
        return {**result,'lines':rows,'qualityPolicy':QUALITY_POLICY,'qualityComplete':complete,
            'refinement':{'rows':len(self.accepted),'failures':self.failures,'scheduler':REFINEMENT_SCHEDULER},'wordStats':statistics(rows)}

    def choose(self,result,upcoming_only):
        if self.disabled:return None
        rows=result['lines'];eligible=[]
        for index in range(len(rows)-(1 if upcoming_only and result.get('growingGrid') else 0)):
            line=self.context(rows,index)
            a=max(0,line['start']-.25);b=min(len(self.samples)/16000,line['end']+.25)
            if self.key(line) not in self.attempted and any(c.isalnum() for c in line['text']) and 0<b-a<=30:eligible.append(index)
        if not eligible:return None
        position=self.playback()
        def can_finish(index):
            line=self.context(rows,index)
            duration=min(len(self.samples)/16000,line['end']+.25)-max(0,line['start']-.25)
            return rows[index]['start']>=position+self.refiner.expected_seconds(duration) if position>0 else True
        upcoming=next((i for i in eligible if can_finish(i)),None)
        return upcoming if upcoming is not None else None if upcoming_only else eligible[0]

    def step(self,result,upcoming_only=False):
        if self.choose(result,upcoming_only) is None:return False
        self.checkpoint()
        self.refiner.load()
        # A cold model load may outlast the first prefix. Re-read the live clock
        # before choosing a row, rather than spending time on an expired line.
        index=self.choose(result,upcoming_only)
        if index is None:return False
        self.started=True;context=self.context(result['lines'],index);key=self.key(context)
        self.attempted.add(key);a=max(0,context['start']-.25);b=min(len(self.samples)/16000,context['end']+.25)
        began=time.monotonic()
        try:anchors=self.refiner.line(self.samples[int(a*16000):int(b*16000)],context,a)
        except (ValueError,RuntimeError):self.failures+=1;return True
        self.last_cost=time.monotonic()-began
        self.refiner.observe_seconds(b-a,self.last_cost)
        if anchors:self.accepted[key]={**context,'words':interpolate(context,anchors)}
        return True

    def finish(self,result,publish):
        while self.step(result):publish(self.overlay(result))
        if self.disabled:return {**self.overlay(result),'qualityComplete':False,'refinementError':self.error}
        self.started=True
        return self.overlay(result,complete=True)


class RefinementContinuation:
    """One acoustic row per dispatch; the executor is released between rows."""
    def __init__(self,session,result,async_model=False,plain_gaps=None,plain_checked=False,cache_repair=False):
        self.session=session;self.result=result;self.async_model=async_model
        self.cache_repair=cache_repair
        self.plain_gaps=list(plain_gaps or []);self.plain_checked=plain_checked or bool(self.plain_gaps)
        self.plain_repaired=0;self.plain_failed=0

    def plain_status(self,result):
        if not self.plain_checked:return result
        from plain_recovery import PLAIN_RECOVERY_POLICY
        return {**result,'plainRecovery':{'policy':PLAIN_RECOVERY_POLICY,'pending':len(self.plain_gaps),
                                         'repaired':self.plain_repaired,'failed':self.plain_failed},
                **({'refinement':self.result.get('refinement',result.get('refinement')),
                    'cacheRepair':{'contexts':self.plain_repaired,'failed':self.plain_failed,'pending':len(self.plain_gaps)}} if self.cache_repair else {}),
                **({'qualityComplete':False} if self.plain_gaps else {})}

    def snapshot(self):return self.plain_status(self.session.overlay(self.result))

    def repair_plain(self):
        from plain_recovery import recovery_context,materialize_recovery
        gap=self.plain_gaps.pop(0)
        current=self.session.overlay(self.result)['lines']
        duration=len(self.session.samples)/16000
        context=recovery_context(current,gap,duration)
        if context is None:self.plain_failed+=1;return
        self.session.checkpoint();began=time.monotonic()
        try:
            a,b=context['left'],context['right']
            anchors=self.session.refiner.line(self.session.samples[int(a*16000):int(b*16000)],context['line'],a)
            updated=materialize_recovery(current,gap,anchors,duration)
        except (ValueError,RuntimeError):updated=None
        self.session.last_cost=time.monotonic()-began
        self.session.refiner.observe_seconds(context['right']-context['left'],self.session.last_cost)
        if updated is None:self.plain_failed+=1;return
        old_accepted=list(self.session.accepted.values())
        self.result={**self.result,'lines':updated}
        self.session.accepted={}
        for index,row in enumerate(updated):
            if context['before']<=index<context['before']+len(context['texts']) or any(row==old for old in old_accepted):
                key=self.session.key(self.session.context(updated,index))
                self.session.accepted[key]=row;self.session.attempted.add(key)
        self.session.started=True;self.plain_repaired+=1

    def advance(self,checkpoint=lambda:None,playback=lambda:0.):
        self.session.checkpoint=checkpoint;self.session.playback=playback
        try:
            if self.session.disabled:return {**self.snapshot(),'qualityComplete':False,'refinementError':self.session.error}
            normal=self.session.choose(self.result,False) is not None
            if self.async_model and (normal or self.plain_gaps) and not self.session.refiner.ready_async():return self
            # The first short acoustic row is still delivered before an optional
            # longer recovery context. Each dispatch performs at most one call.
            if self.plain_gaps and (self.session.attempted or not normal):self.repair_plain()
            else:self.session.step(self.result)
            if self.plain_gaps or self.session.choose(self.result,False) is not None:return self
            if self.session.disabled:return {**self.snapshot(),'qualityComplete':False,'refinementError':self.session.error}
            self.session.started=True
            return self.plain_status(self.session.overlay(self.result,complete=True))
        except (ValueError,RuntimeError,OSError) as error:
            return {**self.snapshot(),'qualityComplete':False,'refinementError':type(error).__name__}

    def export(self):
        return {'result':self.result,'asyncModel':self.async_model,'cacheRepair':self.cache_repair,'plainGaps':self.plain_gaps,'plainChecked':self.plain_checked,
            'plainRepaired':self.plain_repaired,'plainFailed':self.plain_failed,
            'accepted':list(self.session.accepted.values()),'attempted':[list(key) for key in self.session.attempted],
            'failures':self.session.failures,'started':self.session.started,'disabled':self.session.disabled,'error':self.session.error}

    @classmethod
    def restore(cls,refiner,samples,state):
        session=RefinementSession(refiner,samples)
        session.accepted={session.key(row):row for row in state['accepted']}
        session.attempted={tuple(key) for key in state['attempted']}
        session.failures=state['failures'];session.started=state['started'];session.disabled=state['disabled'];session.error=state['error']
        result=cls(session,state['result'],async_model=state.get('asyncModel',False),plain_gaps=state.get('plainGaps'),plain_checked=state.get('plainChecked',False),cache_repair=state.get('cacheRepair',False))
        result.plain_repaired=state.get('plainRepaired',0);result.plain_failed=state.get('plainFailed',0)
        return result
