import json
import sqlite3
import tempfile
import unittest
from pathlib import Path
from vocal_worker import connect, commit, pick, valid


class AuditTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root=Path(tmp.name)
        (root/"data").mkdir()
        sqlite3.connect(root/"data/resolved.sqlite").close()
        self.db=connect(root)
        self.addCleanup(self.db.close)
        self.db.execute("create table cache.tracks(key primary key,status,result,updated)")
        self.old=dict(track={"id":"1"},model="test",lines=[{"text":"old"}])
        self.raw=json.dumps(self.old)
        self.new=dict(self.old,lines=[{"text":"corrected"}])
        self.db.execute("insert into cache.tracks values ('a','ready',?,1)",(self.raw,))
        self.db.commit()

    def test_change_during_inference(self):
        self.db.execute("update cache.tracks set updated=2")
        self.db.commit()
        self.assertFalse(commit(self.db,'a',1,self.raw,{"status":"replace"},self.new))
        self.assertEqual(pick(self.db),('a',2))

    def test_backup_and_idempotence(self):
        self.assertTrue(commit(self.db,'a',1,self.raw,{"status":"replace"},self.new))
        self.assertEqual(self.db.execute("select original from originals").fetchone()[0],self.raw)
        self.assertIsNone(pick(self.db))
        self.assertEqual(json.loads(self.db.execute("select result from cache.tracks").fetchone()[0])["lines"],self.new["lines"])

    def test_weak_evidence(self):
        commit(self.db,'a',1,self.raw,{"status":"uncertain"})
        self.assertEqual(self.db.execute("select result from cache.tracks").fetchone()[0],self.raw)
        self.assertIsNone(pick(self.db))
        self.db.execute("update cache.tracks set updated=3")
        self.assertEqual(pick(self.db),('a',3))

    def test_partial_not_eligible(self):
        self.db.execute("update cache.tracks set status='running'")
        self.assertIsNone(pick(self.db))

    def test_retry(self):
        commit(self.db,'a',1,self.raw,{"status":"retry"})
        self.assertIsNone(pick(self.db))
        self.db.execute("update audits set retry=0")
        self.assertEqual(pick(self.db),('a',1))

    def test_word_bounds(self):
        rows=[dict(start=0,end=2,text="hey",words=[dict(seconds=0,endSeconds=1,start=0,length=3)])]
        self.assertTrue(valid(rows,2))
        rows[0]["words"][0]["length"]=4
        self.assertFalse(valid(rows,2))
