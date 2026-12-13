import unittest
from compare_passes import choose, compare


class PairedAlignment(unittest.TestCase):
    def setUp(self):
        self.line = dict(text="one two three", start=0, end=3)
        self.words = [dict(start=p, length=n, seconds=i, endSeconds=i+.7)
                      for i, (p, n) in enumerate([(0, 3), (4, 3), (8, 5)])]
        self.row = dict(key="sample", i=0, ref=[0, 1, 2], offsets=[0, 4, 8],
                        line=self.line, baseTime=2, tinyTime=1,
                        baseRaw=self.words[:2], tinyRaw=self.words[1:])

    def test_complementary_anchors(self):
        data = compare([self.row])["total"]
        self.assertEqual(data["candidate"]["direct"], 3)
        self.assertEqual(data["retry"]["estimated"], 1)
        self.assertEqual(data["candidate"]["replaySeconds"], 3)

    def test_no_retry_for_complete_pass(self):
        data = compare([dict(self.row, tinyRaw=self.words)])["total"]
        self.assertEqual(data["candidate"]["replaySeconds"], 1)

    def test_disagreeing_repetition_not_merged(self):
        other = [dict(self.words[1], seconds=1.4), self.words[2]]
        result = choose(self.line, other, self.words[:2])
        self.assertEqual(sum(not w.get("estimated") for w in result), 2)

    def test_missing_and_invalid_records(self):
        r = dict(self.row, tinyRaw=[], baseRaw=[])
        self.assertEqual(compare([r])["total"]["candidate"]["missing"], 3)
        for items in ([], [r, r], [dict(r, ref=[0])], [dict(r, tinyTime=-1)]):
            with self.assertRaises(ValueError):
                compare(items)
