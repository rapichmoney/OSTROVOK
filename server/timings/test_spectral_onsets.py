import unittest

import numpy as np

from spectral_onsets import correct, envelope, features, train_excluding, score_inside


class SpectralTests(unittest.TestCase):
    def test_silence_and_missing_votes(self):
        env = envelope(np.zeros(16000))
        self.assertTrue(np.all(np.isfinite(features(env, 0, [None, .1, None], .4, 0))))

    def test_no_self_training(self):
        a = ("a", [1., 2.], .1)
        b = ("b", [2., 1.], -.1)
        with self.assertRaises(ValueError):
            train_excluding([a], "a")
        np.testing.assert_array_equal(train_excluding([a, b], "a"), train_excluding([b], "a"))

    def test_missing_is_a_miss(self):
        result = score_inside([([0, 1, 2], [None, 1, None]), ([0], [0])])
        self.assertEqual(result["words"], 2)
        self.assertEqual(result["within100ms"], .5)
        with self.assertRaises(ValueError):
            score_inside([([0, 1], [1])])

    def test_bounded_and_non_overlapping(self):
        words = [dict(seconds=0., endSeconds=.5), dict(seconds=.5, endSeconds=.9)]
        result = correct(words, [.04, -.5])
        self.assertAlmostEqual(result[1]["seconds"], .42)
        self.assertEqual(result[0]["endSeconds"], result[1]["seconds"])
        self.assertEqual(result[0]["seconds"], 0.)
        self.assertEqual(words[0]["endSeconds"], .5)
        words[1]["estimated"] = True
        self.assertEqual(correct(words, [.08, .08]), words)
        with self.assertRaises(ValueError):
            correct(words, [])
