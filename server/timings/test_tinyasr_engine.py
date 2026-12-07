import unittest
from tinyasr_engine import match_lines, OptionalFirstPass


class MatchingTests(unittest.TestCase):
    def test_exact_words_keep_utf16_offsets(self):
        line = {'text': '🎵 Du hast', 'start': 10, 'end': 12}
        rows = match_lines([line], [{'text':'Du','start':0,'end':.4}, {'text':'hast','start':.5,'end':1}], 10)
        self.assertEqual(rows[0]['words'][0]['start'], 3)
        self.assertEqual(rows[0]['words'][1]['seconds'], 10.5)

    def test_missing_repeated_word_is_rejected(self):
        self.assertEqual(match_lines([{'text':'Du du hast','start':0,'end':2}],
                                     [{'text':'Du','start':0,'end':.5}, {'text':'hast','start':1,'end':1.5}], 0), [])

    def test_nonmonotonic_intervals_are_rejected(self):
        self.assertEqual(match_lines([{'text':'one two','start':0,'end':3}],
                                     [{'text':'one','start':1,'end':2}, {'text':'two','start':.5,'end':1}], 0), [])

    def test_missing_native_library_falls_back(self):
        class Fallback:
            def align(self, *args): return ['fallback']
        engine = OptionalFirstPass('missing-tinyasr-model', Fallback())
        self.assertEqual(engine.align([], [], 0, 'ru'), ['fallback'])
        self.assertTrue(engine.failed)


if __name__ == '__main__': unittest.main()
