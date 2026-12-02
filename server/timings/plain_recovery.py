"""Bounded acoustic contexts for source rows omitted by plain-text alignment."""
import math,difflib
from alignment import normalized
from word_policy import spans,interpolate

PLAIN_RECOVERY_POLICY='ctc-plain-context-v1'


def gaps_from_cached_text(text,rows):
    key=lambda value:tuple(normalized(token.group()) for token,_,_ in spans({'text':value}) if normalized(token.group()))
    source=[line.strip() for line in text.splitlines() if key(line)]
    cached=[row for row in rows if key(row['text'])]
    a,b=[key(line) for line in source],[key(row['text']) for row in cached]
    if tuple(word for line in a for word in line)==tuple(word for line in b for word in line):return []
    gaps=[]
    for operation,i,j,k,l in difflib.SequenceMatcher(None,a,b,autojunk=False).get_opcodes():
        if operation=='equal':continue
        if operation!='delete' or not 0<i<j<len(a) or j-i>4 or k==0 or k==len(b):return None
        pattern=a[i-1:j+1]
        if sum(a[start:start+len(pattern)]==pattern for start in range(len(a)-len(pattern)+1))!=1:return None
        before,after=cached[k-1],cached[k]
        gap={'beforeStart':before['start'],'beforeText':before['text'],'afterStart':after['start'],
             'afterText':after['text'],'texts':source[i:j]}
        gaps.append(gap)
    return gaps


def gaps_from_segments(segments):
    gaps=[];index=0
    while index<len(segments):
        row=segments[index]
        if row['end']>row['start'] or not normalized(row['text']):index+=1;continue
        first=index
        while index<len(segments) and segments[index]['end']<=segments[index]['start']:index+=1
        if first==0 or index==len(segments) or index-first>4:continue
        before,after=segments[first-1],segments[index]
        if before['end']<=before['start'] or after['end']<=after['start']:continue
        texts=[row['text'].strip() for row in segments[first:index] if normalized(row['text'])]
        if texts:gaps.append({'beforeStart':before['start'],'beforeText':before['text'].strip(),
                             'afterStart':after['start'],'afterText':after['text'].strip(),'texts':texts})
    return gaps


def recovery_context(rows,gap,duration):
    def find(prefix):
        matches=[i for i,row in enumerate(rows) if row['text']==gap[prefix+'Text'] and abs(row['start']-gap[prefix+'Start'])<=1]
        return matches[0] if len(matches)==1 else None
    before,after=find('before'),find('after')
    texts=gap.get('texts')
    if before is None or after!=before+1 or not isinstance(texts,list) or not 1<=len(texts)<=4:return None
    if not math.isfinite(duration) or any(not math.isfinite(rows[i]['start']+rows[i]['end']) or not 0<=rows[i]['start']<rows[i]['end']<=duration+.5 for i in (before,after)):return None
    if any(not isinstance(text,str) or not normalized(text) or len(text)>1000 for text in texts):return None
    left=max(0,rows[before]['start']-.85);right=min(duration,rows[after]['end']+.85)
    if not 0<right-left<=15:return None
    content=[rows[before]['text'],*texts,rows[after]['text']]
    return {'before':before,'after':after,'left':left,'right':right,'texts':content,
            'line':{'start':left,'end':right,'text':'\n'.join(content)}}


def materialize_recovery(rows,gap,anchors,duration):
    context=recovery_context(rows,gap,duration)
    if context is None or not anchors:return None
    allowed={(start,length) for token,start,length in spans(context['line']) if normalized(token.group())}
    previous=context['left']-.15;previous_character=0
    for word in anchors:
        try:
            a,b=word['seconds'],word['endSeconds']
            if ((word['start'],word['length']) not in allowed or word['start']<previous_character or not math.isfinite(a+b) or a<previous
                    or not .015<=b-a<=4 or a<context['left']-.15 or b>context['right']+.15 or word.get('estimated')):return None
            previous=b;previous_character=word['start']+word['length']
        except (KeyError,TypeError,ValueError):return None
    groups=[];offset=0
    for text in context['texts']:
        length=len(text.encode('utf-16-le'))//2
        group=[{**word,'start':word['start']-offset} for word in anchors if offset<=word['start']<offset+length]
        if not group:return None
        groups.append(group);offset+=length+1
    starts=[]
    for index,(text,words) in enumerate(zip(context['texts'],groups)):
        first=next(start for token,start,length in spans({'text':text}) if normalized(token.group()))
        # A missing leading word is an estimate bounded by acoustic neighbors.
        start=words[0]['seconds'] if words[0]['start']==first else groups[index-1][-1]['endSeconds'] if index else rows[context['before']]['start']
        starts.append(start)
    before,after=context['before'],context['after']
    if abs(starts[0]-rows[before]['start'])>1 or abs(starts[-1]-rows[after]['start'])>1:return None
    if before and starts[0]<rows[before-1]['start']:return None
    prior=[word['endSeconds'] for word in rows[before-1].get('words',[]) if not word.get('estimated')] if before else []
    if prior and max(prior)>starts[0]:return None
    limit=rows[after+1]['start'] if after+1<len(rows) else duration
    last_end=min(limit,max(rows[after]['end'],groups[-1][-1]['endSeconds']))
    if groups[-1][-1]['endSeconds']>last_end:return None
    recovered=[]
    for index,(text,words,start) in enumerate(zip(context['texts'],groups,starts)):
        end=starts[index+1] if index+1<len(starts) else last_end
        if not 0<=start<end<=duration+.5 or words[0]['seconds']<start or words[-1]['endSeconds']>end:return None
        line={'start':round(start,3),'end':round(end,3),'text':text}
        filled=interpolate(line,words)
        expected=sum(bool(normalized(token.group())) for token,_,_ in spans(line))
        if len(filled)!=expected:return None
        recovered.append({**line,'words':filled})
    return rows[:before]+recovered+rows[after+1:]
