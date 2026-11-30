"""Optional second acoustic pass. First-pass delivery never waits for this model."""
import re
import time
from alignment import configure_threads
from word_policy import accepted_words,interpolate,statistics

QUALITY_POLICY='ru-ctc-refinement-v1'


class AcousticRefiner:
    def __init__(self,root):self.root=root;self.loaded=None

    def load(self):
        if self.loaded is None:
            import torchaudio,whisperx
            configure_threads()
            model,metadata=whisperx.load_align_model('ru','cpu',model_dir=str(self.root/'models/ctc'))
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
        # Source text and line starts remain immutable. The existing client stages
        # each new grid at the next line, retaining the current highlighted word.
        self.load()
        rows=list(result['lines']);failures=0;refined=0;pending=set(range(len(rows)));last_cost=0.
        while pending:
            checkpoint()
            position=playback();lookahead=position+max(2.,last_cost) if position>0 else 0
            index=next((i for i in sorted(pending) if rows[i]['start']>=lookahead),min(pending));pending.remove(index)
            original=rows[index]
            end=max(original['end'],rows[index+1]['start'] if index+1<len(rows) else original['end'])
            context={**original,'end':end}
            a=max(0,original['start']-.25);b=min(len(samples)/16000,end+.25)
            if not any(c.isalnum() for c in original['text']) or not 0<b-a<=30:continue
            began=time.monotonic()
            try:anchors=self.line(samples[int(a*16000):int(b*16000)],context,a)
            except (ValueError,RuntimeError):failures+=1;continue
            last_cost=time.monotonic()-began
            if anchors:
                # Preserve a first-pass row when the acoustic model has no
                # evidence. Holes within accepted acoustic rows remain estimates.
                rows[index]={**context,'words':interpolate(context,anchors)};refined+=1
                current={**result,'lines':list(rows),'qualityPolicy':QUALITY_POLICY,'qualityComplete':False,
                    'refinement':{'rows':refined,'failures':failures},'wordStats':statistics(rows)}
                publish(current)
        return {**result,'lines':rows,'qualityPolicy':QUALITY_POLICY,'qualityComplete':True,
            'refinement':{'rows':refined,'failures':failures},'wordStats':statistics(rows)}
