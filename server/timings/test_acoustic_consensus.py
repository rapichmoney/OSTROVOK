import unittest
from acoustic_consensus import combine_words


class Consensus(unittest.TestCase):
    line={'start':1.,'end':3.,'text':'Du hast mich'}
    def word(self,start,length,a,b,**extra):return {'start':start,'length':length,'seconds':a,'endSeconds':b,**extra}

    def test_average_both_boundaries_and_retain_single_model_word(self):
        first=[self.word(0,2,1.1,1.4),self.word(3,4,1.8,2.)]
        second=[self.word(0,2,1.,1.2),self.word(3,4,1.6,1.9),self.word(8,4,2.4,2.7)]
        result=combine_words(self.line,first,second)
        self.assertEqual([(w['seconds'],w['endSeconds']) for w in result],[(1.05,1.3),(1.7,1.95),(2.4,2.7)])

    def test_estimates_are_not_counted_as_independent_acoustic_evidence(self):
        result=combine_words(self.line,[self.word(0,2,1.1,1.4)],[self.word(0,2,2.,2.4,estimated=True)])
        self.assertEqual(result[0]['seconds'],1.1)

    def test_overlap_from_a_single_model_word_is_not_passed_to_client(self):
        first=[self.word(0,2,1.,1.8),self.word(3,4,1.9,2.1)]
        second=[self.word(0,2,1.,1.2),self.word(8,4,1.6,2.5)]
        result=combine_words(self.line,first,second)
        self.assertTrue(all(a['endSeconds']<=b['seconds']+.02 for a,b in zip(result,result[1:])))

    def test_missing_acoustic_evidence_stays_missing(self):
        self.assertEqual(combine_words(self.line,[],[]),[])


if __name__=='__main__':unittest.main()
