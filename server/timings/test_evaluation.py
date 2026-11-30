import unittest
from evaluate_alignment import score,reference_rows


class Evaluation(unittest.TestCase):
    def test_missing_words_count_as_misses_not_as_zero_error(self):
        result=score([1,2,3],[1.05,None,3.4])
        self.assertEqual(result["words"],3);self.assertEqual(result["matched"],2)
        self.assertAlmostEqual(result["maeMs"],225)
        self.assertAlmostEqual(result["within100ms"],1/3)
        self.assertAlmostEqual(result["within300ms"],1/3)

    def test_no_matches_cannot_claim_perfect_accuracy(self):
        result=score([1,2],[None,None])
        self.assertIsNone(result["maeMs"]);self.assertEqual(result["within300ms"],0)

    def test_invalid_or_incomplete_prediction_is_not_silently_scored(self):
        result=score([1,2],[float('nan'),2])
        self.assertEqual(result['matched'],1);self.assertEqual(result['within100ms'],.5)
        with self.assertRaises(ValueError):score([1,2],[1])

    def test_lrc_input_does_not_leak_gold_last_word_offset(self):
        track={"lines":[{"start":1.,"end":2.,"text":"one"},{"start":4.,"end":5.,"text":"two"}],
               "words":[{"start":1.,"end":2.,"text":"one","line_end":True},{"start":4.,"end":5.,"text":"two","line_end":True}]}
        rows=reference_rows(track,2)
        self.assertEqual(rows[0][0]["end"],4.)
        self.assertEqual(rows[0][1][0]["end"],2.)


if __name__=="__main__":unittest.main()
