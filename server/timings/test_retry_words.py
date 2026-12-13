import unittest
from types import SimpleNamespace
from provider import TrackProcessor
from retry_words import repair


class PlaybackPriority(unittest.TestCase):
    def test_seek_publishes_current_first_without_reordering_grid(self):
        rows=[dict(start=i,end=i+1,text='word') for i in range(5)]
        processor=TrackProcessor('.',playback=lambda:3.2)
        def align(samples,context,offset,language):
            row=context[0]
            return [{**row,'words':[dict(start=0,length=4,seconds=row['start'],endSeconds=row['end'])]}]
        processor.aligner=SimpleNamespace(align=align)
        seen=[]
        result=processor.resolve({},seen.append,inputs=(bytes(80000),rows,'','en'))
        self.assertEqual([bool(row['words']) for row in seen[0]['lines']],[False,False,False,True,False])
        self.assertEqual([r['start'] for r in result['lines']],list(range(5)))

    def test_repeat_requires_two_matching_windows_and_fixed_anchor(self):
        first=dict(start=0,length=2,seconds=1.,endSeconds=1.3)
        second=dict(start=3,length=2,seconds=2.,endSeconds=2.3)
        row=dict(start=1.,end=3.,text='du du',words=[first])
        result=repair(row,lambda r,p:[first,second])
        self.assertEqual(result['words'],[first,second])
        self.assertIs(repair(row,lambda r,p:[first,{**second,'seconds':1.5+p}]),row)
        self.assertIs(repair(row,lambda r,p:[second]),row)
        self.assertIs(repair(result,lambda *_:self.fail('complete row reprocessed')),result)
