import unittest
from alignment import edition_key, validated_line


class AlignmentContract(unittest.TestCase):
    track = {"provider": "yandex", "id": "123", "title": "Song", "artist": "Artist", "duration": 90}
    lines = [{"start": 10., "end": 12., "text": "Hello world"}]

    def test_recordings_and_lyric_editions_do_not_collide(self):
        original = edition_key(self.track, self.lines)
        self.assertNotEqual(original, edition_key({**self.track, "duration": 91}, self.lines))
        self.assertNotEqual(original, edition_key({**self.track, "id": "124"}, self.lines))
        self.assertNotEqual(original, edition_key(self.track, [{**self.lines[0], "text": "Hello again"}]))

    def test_relative_times_become_absolute_and_keep_character_offsets(self):
        result = validated_line(self.lines[0], {"words": [{"word": " Hello", "start": 1., "end": 1.4}, {"word": " world", "start": 1.5, "end": 2.0}]}, 9.)
        self.assertEqual([word["seconds"] for word in result], [10., 10.5])
        self.assertEqual([word["start"] for word in result], [0, 6])

    def test_bad_alignment_is_never_cached(self):
        for words in ([], [{"word": "wrong", "start": 1, "end": 2}], [{"word": "Hello", "start": 2, "end": 2}, {"word": "world", "start": 2, "end": 3}], [{"word": "Hello", "start": 11, "end": 11.5}, {"word": "world", "start": 10, "end": 10.4}]):
            self.assertIsNone(validated_line(self.lines[0], {"words": words}, 0))

    def test_invalid_nan_is_rejected(self):
        with self.assertRaises(ValueError):
            edition_key({**self.track, "duration": float("nan")}, self.lines)

    def test_utf16_indices_match_wpf(self):
        line = {"start": 0., "end": 2., "text": "😀 Test"}
        result = validated_line(line, {"words": [{"word": "😀", "start": 0., "end": .4}, {"word": "Test", "start": .5, "end": 1.}]}, 0.)
        self.assertEqual(result[1]["start"], 3)


if __name__ == "__main__":
    unittest.main()
