import unittest

from onset_cache import OnsetCache
from onset_consensus import refine_onsets


class OnsetTests(unittest.TestCase):
    def setUp(self):
        self.line = dict(text="Du hast", start=0, end=3)
        self.a = dict(start=0, length=2, seconds=.1, endSeconds=.8)
        self.b = dict(start=3, length=4, seconds=1., endSeconds=2.)
        self.other = [dict(self.a, seconds=.4), self.b]
        self.primary = [self.a, self.b]

    def test_vote_preserves_input(self):
        words = refine_onsets(self.line, self.primary, self.other, [.3, 1.])
        self.assertEqual(words[0]["seconds"], .3)
        self.assertEqual(self.a["seconds"], .1)

    def test_missing_or_untrusted_vote(self):
        for phones in ([], [float("nan"), 1.], [8, 1.]):
            self.assertEqual(refine_onsets(self.line, self.primary, self.other, phones), self.primary)
        estimated = [dict(self.other[0], estimated=True), self.b]
        self.assertEqual(refine_onsets(self.line, self.primary, estimated, [.4, 1.]), self.primary)

    def test_fill_only_never_moves_anchor(self):
        initial = [self.a, dict(self.b, estimated=True)]
        words = refine_onsets(self.line, initial, self.other, [.4, 1.05], fill_only=True)
        self.assertEqual(words, self.primary)
        self.assertEqual(refine_onsets(self.line, initial, self.other, [.4, 1.5], fill_only=True), initial)

    def test_overlap_rolls_back(self):
        other = [self.a, dict(self.b, seconds=.7)]
        self.assertEqual(refine_onsets(self.line, [self.a], other, [.1, .7], fill_only=True), [self.a])

    def test_cache_respects_priority_and_identity(self):
        cache = OnsetCache(":memory:")
        self.addCleanup(cache.close)
        args = ("id", "rev", self.line, self.primary)
        infer = lambda: (self.other, [.3, 1.])
        self.assertEqual(cache.improve(*args, self.fail, lambda: False), self.primary)
        self.assertEqual(cache.improve(*args, infer, iter([True, False]).__next__), self.primary)
        self.assertEqual(cache.improve(*args, self.fail, lambda: False), self.primary)
        expected = cache.improve(*args, infer, lambda: True)
        self.assertNotEqual(expected, self.primary)
        self.assertEqual(cache.improve(*args, self.fail, lambda: False), expected)
        for changes in (("id2", "rev"), ("id", "rev2")):
            self.assertEqual(cache.improve(*changes, *args[2:], self.fail, lambda: False), self.primary)
