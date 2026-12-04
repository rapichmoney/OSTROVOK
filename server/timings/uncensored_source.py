"""Resolve a content fingerprint against the deployed public recording catalog."""
import hashlib
import json
import re
from dataclasses import dataclass
from pathlib import Path
from urllib.request import HTTPRedirectHandler, Request, build_opener

URL_PATTERN = re.compile(r'https://raw\.githubusercontent\.com/(?:Hazzz895/FckCensorData|fcensor-data/FkCensorData(?:_0[1-9]|_[1-9][0-9])?|seuyh/FckCensorDataAdditional|kotzillac/FckCensorData|d1343243423234/FckCensorData|S4YN3X/FkCensorData|artikl95-source/FckCensorData|Iakovyt/Yandex-Music-UnCensored-Data)/(?:refs/heads/)?main/tracks/[0-9]{1,20}(?:\.mp3)?')


def validate_source(value):
    if not isinstance(value, dict) or set(value) != {'provider', 'id', 'sha256'}:
        raise ValueError('invalid-audio-source')
    if value['provider'] != 'uncensored' or not isinstance(value['id'], str) or not re.fullmatch(r'[0-9]{1,20}', value['id']) or re.fullmatch(r'6000000[0-9]{8}', value['id']):
        raise ValueError('unsupported-audio-source')
    if not isinstance(value['sha256'], str) or not re.fullmatch(r'[a-f0-9]{64}', value['sha256']):
        raise ValueError('invalid-audio-fingerprint')
    return value


@dataclass(frozen=True)
class ExternalRecording:
    requested: dict

    @property
    def duration_ms(self):
        return self.requested['duration'] * 1000


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        return None


def fetch_audio(root, source, checkpoint=lambda: None, opener=None):
    validate_source(source)
    catalog = json.loads((Path(root) / 'uncensored_catalog.json').read_text(encoding='utf-8-sig'))
    if catalog.get('schemaVersion') != 1 or not isinstance(catalog.get('tracks'), list):
        raise ValueError('uncensored-catalog-invalid')
    url = next((entry[1] for entry in catalog['tracks'] if isinstance(entry, list) and len(entry) == 2 and entry[0] == source['id']), None)
    if not isinstance(url, str) or not URL_PATTERN.fullmatch(url):
        raise ValueError('uncensored-source-not-found')
    opener = opener or build_opener(NoRedirect())
    request = Request(url, headers={'User-Agent': 'OSTROVOK/uncensored-timing'})
    digest, chunks, size = hashlib.sha256(), [], 0
    with opener.open(request, timeout=30) as response:
        if response.geturl() != url or response.status != 200:
            raise ValueError('uncensored-source-response')
        if int(response.headers.get('Content-Length', '0')) > 24 * 1024 * 1024:
            raise ValueError('audio-size-limit')
        while True:
            chunk = response.read(128 * 1024)
            if not chunk:
                break
            size += len(chunk)
            if size > 24 * 1024 * 1024:
                raise ValueError('audio-size-limit')
            digest.update(chunk); chunks.append(chunk); checkpoint()
    if digest.hexdigest() != source['sha256']:
        raise ValueError('uncensored-audio-changed')
    return b''.join(chunks)
