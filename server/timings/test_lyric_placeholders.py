import json
import sys
import unittest
from pathlib import Path
from types import SimpleNamespace,ModuleType
from unittest.mock import patch,PropertyMock
from provider import YandexSource,SourceUnavailable,lyric_language,fallback_lyrics


class ReachedAudio(Exception):pass


class LyricPlaceholders(unittest.TestCase):
    def setUp(self):
        self.calls=[];self.classified=[];self.track={'provider':'yandex','id':'123','title':'Fixture','artist':'Fixture','duration':10.}
        self.grid=[{'start':1.,'end':4.,'text':'Первый текст'},{'start':4.,'end':10.,'text':'Вторая строка'}]
        self.contents={'LRC':'[00:00.00] ...\n[00:04.00] ♪','TEXT':'...'}
        def audio(**kwargs):self.calls.append('audio');raise ReachedAudio()
        recording=SimpleNamespace(duration_ms=10000,real_id='123',id='123',
            get_lyrics=lambda format_,**kwargs:SimpleNamespace(download_url=format_),get_download_info=audio)
        client=SimpleNamespace(tracks=lambda *args,**kwargs:[recording],request=SimpleNamespace(retrieve=lambda url,**kwargs:self.contents[url].encode('utf-8')))
        self.source=YandexSource(Path('.'));self.source.authorized_client=lambda:client
        package=ModuleType('yandex_music');exceptions=ModuleType('yandex_music.exceptions');exceptions.NotFoundError=type('NotFoundError',(Exception,),{})
        self.modules={'av':ModuleType('av'),'numpy':ModuleType('numpy'),'yandex_music':package,'yandex_music.exceptions':exceptions}

    def fetch(self,fallback,language=lambda text:'ru'):
        def classify(text):self.calls.append('language');self.classified.append(text);return language(text)
        with patch.dict(sys.modules,self.modules),patch.object(YandexSource,'authorized',new_callable=PropertyMock,return_value=True),\
            patch('provider.fallback_lyrics',side_effect=lambda *args:self.calls.append('fallback') or fallback),\
            patch('provider.lyric_language',side_effect=classify):
            return self.source.fetch(self.track)

    def test_nonempty_punctuation_placeholder_uses_verified_fallback_before_audio(self):
        with self.assertRaises(ReachedAudio):self.fetch((self.grid,''))
        self.assertEqual(self.calls,['fallback','language','audio'])
        self.assertEqual(self.classified,['Первый текст Вторая строка'])

    def test_nonempty_plain_text_is_kept_without_fallback(self):
        self.contents['TEXT']='Да'
        with self.assertRaises(ReachedAudio):self.fetch(([],''))
        self.assertEqual(self.calls,['language','audio'])

    def test_valid_synced_lines_keep_musical_pauses_and_do_not_use_fallback(self):
        self.contents['LRC']='[00:00.00] ♪\n[00:04.00] Первый текст'
        with self.assertRaises(ReachedAudio):self.fetch(([],''))
        self.assertEqual(self.calls,['language','audio'])

    def test_absent_words_stop_before_language_model_and_audio_download(self):
        with self.assertRaisesRegex(SourceUnavailable,'lyrics-unavailable'):self.fetch(([],''))
        self.assertEqual(self.calls,['fallback'])

    def test_uncertain_language_still_rejects_without_fetching_audio(self):
        self.contents['TEXT']='Некоторый текст'
        with self.assertRaisesRegex(SourceUnavailable,'lyrics-language-uncertain'):
            self.fetch(([],''),lambda text:lyric_language(text,classifier=lambda unused:('ru',.2)))
        self.assertEqual(self.calls,['language'])

    def test_fallback_skips_matching_placeholder_and_uses_next_matching_source(self):
        placeholder={'duration':10.,'trackName':'Fixture','artistName':'Fixture','plainLyrics':'...','syncedLyrics':'[00:00.00] ♪'}
        valid={**placeholder,'plainLyrics':'Полный текст','syncedLyrics':None}
        class Response:
            def __init__(self,value):self.value=value
            def __enter__(self):return self
            def __exit__(self,*args):pass
            def read(self,*args):return json.dumps(self.value).encode()
        with patch('provider.urlopen',side_effect=[Response(placeholder),Response([valid])]) as request:
            lines,plain=fallback_lyrics(self.track,10.)
        self.assertEqual((lines,plain),([],'Полный текст'));self.assertEqual(request.call_count,2)

    def test_fallback_keeps_identity_and_duration_checks_for_placeholder_recovery(self):
        other={'duration':11.,'trackName':'Other','artistName':'Fixture','plainLyrics':'Полный текст'}
        class Response:
            def __enter__(self):return self
            def __exit__(self,*args):pass
            def read(self,*args):return json.dumps(other).encode()
        with patch('provider.urlopen',return_value=Response()):self.assertEqual(fallback_lyrics(self.track,10.),([],''))
