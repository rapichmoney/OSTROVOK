"""Isolated secondary cache. A caller supplies idle checks and model callbacks."""
import hashlib
import json
import sqlite3

from alignment import normalized
from onset_consensus import refine_onsets
from word_policy import spans


class OnsetCache:
    def __init__(self, path):
        self.db = sqlite3.connect(path)
        self.db.execute("CREATE TABLE IF NOT EXISTS onset_v1 (id TEXT PRIMARY KEY, words TEXT NOT NULL)")

    def close(self):
        self.db.close()

    def improve(self, recording, revision, line, primary, infer, idle, *, fill_only=False):
        if not recording or not revision:
            raise ValueError("recording and model revision required")
        key = hashlib.sha256(json.dumps(
            [recording, revision, line["text"], line["start"], line["end"], primary, fill_only],
            sort_keys=True, allow_nan=False).encode()).hexdigest()
        cached = self.db.execute("SELECT words FROM onset_v1 WHERE id=?", (key,)).fetchone()
        if cached:
            return json.loads(cached[0])
        if not idle():
            return primary
        secondary, phones = infer()
        if not idle() or len(phones) != sum(bool(normalized(t.group())) for t, _, _ in spans(line)):
            return primary
        words = refine_onsets(line, primary, secondary, phones, fill_only=fill_only)
        if words != primary:
            with self.db:
                self.db.execute("INSERT OR IGNORE INTO onset_v1 VALUES (?,?)",
                                (key, json.dumps(words, allow_nan=False)))
        return words
