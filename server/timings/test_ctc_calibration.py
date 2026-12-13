import unittest

from ctc_calibration import adjust, estimate_shift, evaluate, quiet_references


class CalibrationTests(unittest.TestCase):
    def test_keep_first_estimated_and_overlapping(self):
        words = [dict(start=0, seconds=0., endSeconds=.5),
                 dict(start=2, seconds=.51, endSeconds=.8),
                 dict(start=4, seconds=1., endSeconds=1.2, estimated=True),
                 dict(start=6, seconds=1.5, endSeconds=1.7)]
        result = adjust(words, -.04)
        self.assertEqual(result[:3], words[:3])
        self.assertEqual(result[-1]["seconds"], 1.46)
        self.assertEqual(words[-1]["seconds"], 1.5)
        with self.assertRaises(ValueError):
            adjust(words, float("nan"))

    def test_exclude_first_and_limit_shift(self):
        row = dict(offsets=[0, 2], ref=[1., 2.], ctcRaw=[dict(start=0, seconds=0.),
                                                       dict(start=2, seconds=2.5)])
        self.assertEqual(estimate_shift([row]), 0.)
        self.assertEqual(estimate_shift([row]*30), -.08)

    def test_independent_recordings(self):
        with self.assertRaises(ValueError):
            evaluate([dict(key="x")], [dict(key="x")])

    def test_quiet_references_only_flagged(self):
        refs = [0., .6]
        self.assertEqual(quiet_references([.5]*8000+[0.]*8000, refs), [1])
        self.assertEqual(refs, [0., .6])
