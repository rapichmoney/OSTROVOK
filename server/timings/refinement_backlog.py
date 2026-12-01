"""Bounded resident PCM with metadata-only restart checkpoints on the server."""
import hashlib
import json
import re
import threading
import time
from collections import OrderedDict
from alignment import MODEL_REVISION,canonical
from word_policy import WORD_POLICY
from acoustic_refinement import QUALITY_POLICY,RefinementContinuation


class RefinementBacklog:
    def __init__(self,folder,resident_limit=8,byte_limit=96*1024*1024):
        self.folder=folder;folder.mkdir(parents=True,exist_ok=True)
        self.resident_limit=resident_limit;self.byte_limit=byte_limit;self.pending=OrderedDict();self.resident=OrderedDict();self.lock=threading.Lock()
        for path in folder.glob('*.json'):
            try:
                entry=self.read(path.stem)
                self.pending[path.stem]=self.metadata(entry)
            except (OSError,ValueError,KeyError,TypeError):continue

    @staticmethod
    def metadata(entry):return {key:entry[key] for key in ('key','track','refresh','elapsed','firstPartial')}

    def path(self,key):
        if not re.fullmatch('[a-f0-9]{64}',key):raise ValueError('invalid continuation key')
        return self.folder/(key+'.json')

    def read(self,key):
        envelope=json.loads(self.path(key).read_text(encoding='utf-8'))
        entry=envelope['entry']
        if envelope['sha256']!=hashlib.sha256(canonical(entry).encode()).hexdigest():raise ValueError('checkpoint checksum')
        if entry['key']!=key or entry['model']!=MODEL_REVISION or entry['wordPolicy']!=WORD_POLICY or entry['qualityPolicy']!=QUALITY_POLICY:raise ValueError('checkpoint policy')
        track=entry['track']
        expected=hashlib.sha256(canonical([MODEL_REVISION,track['provider'],track['id'],round(track['duration'],2)]).encode()).hexdigest()
        if expected!=key:raise ValueError('checkpoint recording')
        if not isinstance(entry['work'],dict) or not isinstance(entry['work']['result']['lines'],list):raise ValueError('checkpoint state')
        return entry

    def put(self,key,track,refresh,work,elapsed,first_partial):
        entry={'key':key,'track':track,'refresh':refresh,'elapsed':elapsed,'firstPartial':first_partial,
            'model':MODEL_REVISION,'wordPolicy':WORD_POLICY,'qualityPolicy':QUALITY_POLICY,'work':work.export()}
        encoded=canonical({'entry':entry,'sha256':hashlib.sha256(canonical(entry).encode()).hexdigest()})
        with self.lock:
            path=self.path(key);temporary=path.with_suffix('.tmp');temporary.write_text(encoded,encoding='utf-8');temporary.replace(path)
            self.pending[key]=self.metadata(entry);self.resident[key]=work;self.resident.move_to_end(key)
            while len(self.resident)>self.resident_limit or sum(len(item.session.samples)*4 for item in self.resident.values())>self.byte_limit:
                self.resident.popitem(last=False)

    def take(self,preferred=lambda key:False):
        with self.lock:
            if not self.pending:return None
            key=next((key for key in self.pending if preferred(key)),next(iter(self.pending)))
            entry=self.pending.pop(key)
            entry['work']=self.resident.pop(key,None)
            if entry['work'] is None:
                try:entry['work']=self.read(key)['work']
                except (OSError,ValueError,KeyError,TypeError):entry['work']={}
            return entry

    def keys(self):
        with self.lock:return list(self.pending)

    def refreshing_keys(self):
        with self.lock:return [key for key,entry in self.pending.items() if entry['refresh']]

    def __len__(self):
        with self.lock:return len(self.pending)

    def resident_bytes(self):
        with self.lock:return sum(len(item.session.samples)*4 for item in self.resident.values())

    def discard(self,key):
        with self.lock:
            self.pending.pop(key,None);self.resident.pop(key,None);self.path(key).unlink(missing_ok=True)

    def quarantine(self,key,reason):
        with self.lock:
            path=self.path(key);self.pending.pop(key,None);self.resident.pop(key,None)
            failed=self.folder.parent/'refinement-failed';failed.mkdir(parents=True,exist_ok=True)
            if path.exists():path.replace(failed/(key+'.json'))
            (failed/(key+'.failure.json')).write_text(json.dumps({'reason':reason,'time':time.time()}),encoding='utf-8')
