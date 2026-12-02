"""Opt-in liked-track preparation, with persistent metadata and no audio cache."""
import json
import math
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from provider import YandexSource


def liked_tracks(root):
    source=YandexSource(root)
    try:
        client=source.authorized_client()
        liked=client.users_likes_tracks(timeout=15)
        ids=[str(item.id) for item in (liked.tracks if liked else [])]
        return ids
    finally:source.close()


def track_batch(root,ids):
    source=YandexSource(root)
    try:
        rows=source.authorized_client().tracks(ids,timeout=15)
        output=[]
        for row in rows:
            duration=(row.duration_ms or 0)/1000
            identifier=str(row.real_id or row.id).split(':')[0]
            artist=', '.join(item.name for item in (row.artists or []) if item.name)
            title=row.title or ''
            if identifier.isascii() and identifier.isdigit() and 1<duration<=900 and math.isfinite(duration) and 0<len(title)<=300 and 0<len(artist)<=300:
                output.append(dict(provider='yandex',id=identifier,title=title,artist=artist,duration=duration))
        return output
    finally:source.close()


class IdleLibrary:
    def __init__(self,data,clock=time.time,load_ids=None,load_tracks=None):
        self.data=Path(data);self.path=self.data/'idle-library.json';self.clock=clock
        self.load_ids=load_ids or (lambda:liked_tracks(self.data.parent))
        self.load_tracks=load_tracks or (lambda ids:track_batch(self.data.parent,ids))
        self.executor=ThreadPoolExecutor(max_workers=1,thread_name_prefix='liked-metadata')
        self.future=None;self.next_attempt=0.;self.error=None;self.lock=threading.RLock()
        try:self.state=json.loads(self.path.read_text(encoding='utf-8'))
        except (OSError,ValueError):self.state={}
        self.state.setdefault('ids',[]);self.state.setdefault('cursor',0);self.state.setdefault('pending',[])
        self.state.setdefault('owned',[]);self.state.setdefault('refreshed',0)
        self.owned=set(self.state['owned'])

    def config(self):
        try:
            value=json.loads((self.data/'processing.json').read_text(encoding='utf-8-sig'))
            return value.get('idleLikedLibrary') is True,max(30,min(3600,int(value.get('idleLibraryQuietSeconds',120))))
        except (OSError,ValueError,TypeError,AttributeError):return False,120

    def save(self):
        self.state['owned']=sorted(self.owned)
        temporary=self.path.with_suffix('.tmp');temporary.write_text(json.dumps(self.state,ensure_ascii=False),encoding='utf-8');temporary.replace(self.path)

    def is_background(self,key):
        with self.lock:return key in self.owned

    def promote(self,key):
        with self.lock:
            if key in self.owned:self.owned.remove(key);self.save()

    def claim(self,key):
        with self.lock:self.owned.add(key);self.save()

    def _fetch(self):
        # This runs outside the acoustic executor and enqueue lock.
        state=self.state
        ids=state['ids'];cursor=state['cursor'];refreshed=state['refreshed']
        if not ids or self.clock()-refreshed>=86400:
            ids=list(dict.fromkeys(self.load_ids()))[:50000];cursor=0;refreshed=self.clock()
        selected=ids[cursor:cursor+20]
        tracks=self.load_tracks(selected) if selected else []
        return ids,cursor+len(selected),refreshed,tracks

    def next_track(self,eligible):
        with self.lock:
            enabled,_=self.config()
            if not enabled:return None
            if self.future is not None and self.future.done():
                try:
                    ids,cursor,refreshed,tracks=self.future.result()
                    self.state.update(ids=ids,cursor=cursor,refreshed=refreshed,pending=tracks)
                    self.error=None;self.save()
                except Exception as error:
                    self.error=type(error).__name__;self.next_attempt=self.clock()+300
                self.future=None
            while self.state['pending']:
                track=self.state['pending'][0]
                if eligible(track):return track
                self.state['pending'].pop(0);self.save()
            exhausted=self.state['cursor']>=len(self.state['ids']) and self.clock()-self.state['refreshed']<86400
            if self.future is None and not exhausted and self.clock()>=self.next_attempt:
                self.future=self.executor.submit(self._fetch)
            return None

    def consumed(self,track):
        with self.lock:
            self.state['pending']=[row for row in self.state['pending'] if row['id']!=track['id']];self.save()

    def status(self):
        enabled,quiet=self.config()
        with self.lock:return dict(enabled=enabled,quietSeconds=quiet,likedTracks=len(self.state['ids']),scanned=self.state['cursor'],metadataPending=len(self.state['pending']),backgroundKeys=len(self.owned),metadataLoading=self.future is not None,error=self.error)

    def close(self):self.executor.shutdown(wait=True)
