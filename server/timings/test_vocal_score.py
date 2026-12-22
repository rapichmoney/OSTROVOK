import unittest
from vocal_score import decide


class ScoreTests(unittest.TestCase):
    parts = ["утром почтальон забрал письма из ящика на площади",
             "вечером механик менял колеса возле старого вокзала"]
    right = " ".join(parts)
    wrong = "океан шторм волны звезды рыбаки"

    def test_match(self):
        self.assertEqual(decide(self.parts,[self.right,self.wrong])["status"],"match")

    def test_replace(self):
        self.assertEqual(decide(self.parts,[self.wrong,self.right])["status"],"replace")

    def test_repeated(self):
        self.assertEqual(decide(["утром снова"]*8,["утром снова"])["status"],"uncertain")

    def test_ambiguous(self):
        self.assertEqual(decide(self.parts,[self.right,self.right+" завтра"])["status"],"uncertain")

    def test_mismatch(self):
        self.assertEqual(decide(self.parts,[self.wrong])["status"],"suspect")

    def test_reordered(self):
        self.assertNotEqual(decide([self.right],[" ".join(reversed(self.right.split()))])["status"],"match")

    def test_silence(self):
        self.assertEqual(decide([""],[self.right])["status"],"uncertain")
