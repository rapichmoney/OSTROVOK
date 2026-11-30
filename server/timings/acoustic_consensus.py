"""Combine two independently aligned copies of the same validated lyric line.

The caller must verify recording identity and line text before alignment. This
module never shifts a line grid or treats a missing word as a zero timestamp.
"""
from word_policy import accepted_words, spans
from alignment import normalized


def combine_words(line,first,second):
    tokens=[(match,start,length) for match,start,length in spans(line) if normalized(match.group())]
    def indexed(words):
        return {(word['start'],word['length']):word for word in words if not word.get('estimated',False)}
    a,b=indexed(first),indexed(second)
    raw=[]
    for match,start,length in tokens:
        left,right=a.get((start,length)),b.get((start,length))
        if left is not None and right is not None:
            onset=(left['seconds']+right['seconds'])/2
            offset=(left['endSeconds']+right['endSeconds'])/2
        elif (word:=left if left is not None else right) is not None:
            onset,offset=word['seconds'],word['endSeconds']
        else:onset=offset=line['start']
        raw.append({'word':match.group(),'start':onset,'end':offset})
    return accepted_words(line,{'words':raw})
