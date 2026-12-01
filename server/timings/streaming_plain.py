"""Progress snapshots from stable-ts 2.19.1's committed word batches."""
import re
from alignment import normalized
from word_policy import accepted_words, interpolate


class PlainPrefix:
    def __init__(self, text, publish):
        self.lines=[line.strip() for line in text.splitlines() if line.strip()]
        self.publish=publish
        self.words=[]
        self.output=[]
        self.consumed=0
        self.last_batch=None
        self.mismatch=False
        self.index=0

    def consume(self, batch):
        signature=tuple((word["word"],word["start"],word["end"]) for word in batch)
        if not batch or signature==self.last_batch or self.mismatch:return
        self.last_batch=signature;self.words.extend(word for word in batch if normalized(word["word"]))
        changed=False
        while self.index<len(self.lines):
            text=self.lines[self.index];tokens=[token for token in re.findall(r"\S+",text) if normalized(token)]
            if not tokens:self.index+=1;continue
            if len(self.words)-self.consumed<len(tokens):break
            raw=self.words[self.consumed:self.consumed+len(tokens)]
            if any(normalized(token)!=normalized(word["word"]) for token,word in zip(tokens,raw)):
                self.mismatch=True;break
            a,b=round(raw[0]["start"],3),round(raw[-1]["end"],3)
            if a==b and a>=0 and all(word['start']==word['end']==raw[0]['start'] for word in raw):
                # stable-ts retains failed rows as instant words. The completed
                # result omits these rows too; they must not hold later committed
                # rows until the entire recording finishes. Do not invent times.
                self.consumed+=len(tokens);self.index+=1;continue
            if b<=a or a<0 or self.output and a<self.output[-1]["end"]:break
            line={"start":a,"end":b,"text":text}
            words=interpolate(line,accepted_words(line,{"words":raw}))
            if not words:break
            self.output.append({**line,"words":words});self.consumed+=len(tokens);self.index+=1;changed=True
        if changed:self.publish(list(self.output))


def align_plain(model, samples, text, language, on_prefix, on_checkpoint=lambda:None):
    # Reuse the library's tokenizer and inference; no ASR model or weights change.
    from stable_whisper.alignment import as_vanilla, get_alignment_tokenizer, get_whisper_alignment_func, AllOptions, SAMPLE_RATE, TOKENS_PER_SECOND, N_SAMPLES
    from stable_whisper.non_whisper.alignment import Aligner
    model=as_vanilla(model)
    tokenizer,_=get_alignment_tokenizer(model,True,text,language,None)
    options=AllOptions({"verbose":None,"suppress_silence":False},vanilla_align=False)
    inference=get_whisper_alignment_func(model,tokenizer,"fw",options)
    prefix=PlainPrefix(text,on_prefix)

    class PublishingAligner(Aligner):
        def _update_pbar(self, bar, last_ts, finish=False):
            super()._update_pbar(bar,last_ts,finish)
            # This hook is version-pinned. Only batches about to be appended to
            # the library result are exposed, never provisional attention scores.
            batch=[{"word":word.word,"start":word.start,"end":word.end,"probability":getattr(word,"probability",1)} for word in getattr(self,"_curr_words",[])]
            prefix.consume(batch)
            on_checkpoint()

    aligner=PublishingAligner(inference_func=inference,decode=tokenizer.decode,encode=tokenizer.encode,
        split_words_by_space=language not in {"zh","ja","th","lo","my"},sample_rate=SAMPLE_RATE,
        tokens_per_sec=TOKENS_PER_SECOND,max_segment_length=N_SAMPLES,remove_instant_words=False,
        token_step=100,original_split=True,word_dur_factor=2.,max_word_dur=3.,nonspeech_skip=5.,fast_mode=False,
        failure_threshold=None,all_options=options)
    return aligner.align(samples,text),prefix.output
