import json
import tempfile
import unittest
import sys
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock,patch
from provider import YandexSource
from yandex_transport import make_client


class YandexTransport(unittest.TestCase):
    def test_source_checkpoints_do_not_mix_recordings_with_a_shared_client(self):
        from concurrent.futures import ThreadPoolExecutor
        from cooperative_worker import CooperativeGate
        import threading
        class Array:
            def __init__(self,identity):self.identity=identity
            def __len__(self):return 32000
            def reshape(self,*args):return self
            def astype(self,*args):return self
            def __truediv__(self,*args):return self
        class Frame:
            def __init__(self,identity):self.identity=identity
            def to_ndarray(self):return Array(self.identity)
        class Resampler:
            def __init__(self,**kwargs):pass
            def resample(self,frame):return [frame] if frame else []
        class Container:
            def __init__(self,audio):self.identity=audio.read().decode()
            def __enter__(self):return self
            def __exit__(self,*args):pass
            def decode(self,**kwargs):yield Frame(self.identity)
        class NotFoundError(Exception):pass
        class Track:
            codec='mp3';preview=False;bitrate_in_kbps=128;duration_ms=2000
            def __init__(self,identity):self.id=self.real_id=identity
            def get_lyrics(self,**kwargs):return SimpleNamespace(download_url=self.id)
            def get_download_info(self,**kwargs):return [self]
            def download_bytes(self,**kwargs):return self.id.encode()
        client=SimpleNamespace(tracks=lambda identity,**kwargs:[Track(identity)],
            request=SimpleNamespace(retrieve=lambda identity,**kwargs:('[00:00.00]Song '+identity).encode()))
        modules={'av':SimpleNamespace(open=Container,AudioResampler=Resampler),
            'numpy':SimpleNamespace(concatenate=lambda arrays:arrays[0],float32=object()),
            'yandex_music.exceptions':SimpleNamespace(NotFoundError=NotFoundError)}
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/'data').mkdir();(root/'data/yandex-auth.json').write_text('{}')
            source=YandexSource(root);gate=CooperativeGate();ready=threading.Barrier(2)
            def recording(identity):
                ready.wait(3)
                with gate.acquire() as permit:
                    return source.fetch_checkpointed({'id':identity,'duration':2},permit.checkpoint)
            with patch.dict(sys.modules,modules),patch.object(source,'authorized_client',return_value=client),patch('provider.lyric_language',return_value='en'),ThreadPoolExecutor(2) as pool:
                a=pool.submit(recording,'101');b=pool.submit(recording,'102')
                first,second=a.result(3),b.result(3)
            self.assertEqual((first[0].identity,first[1][0]['text']),('101','Song 101'))
            self.assertEqual((second[0].identity,second[1][0]['text']),('102','Song 102'))

    def test_pool_preserves_sdk_request_options_and_closes_response(self):
        class Timeout(Exception):pass
        class RequestError(Exception):pass
        class NetworkError(Exception):pass
        class TimedOutError(Exception):pass
        class Request:
            def _prepare_kwargs(self,kwargs):return {**kwargs,"headers":{"Authorization":"fixture-only"}}
            def _handle_error_response(self,status,content):raise ValueError(status)
        class Client:
            def __init__(self,token,request):self.request=request
            def init(self,timeout):return self
        response=SimpleNamespace(status_code=200,content=b"result",close=Mock())
        session=SimpleNamespace(request=Mock(return_value=response),close=Mock())
        modules={"requests":SimpleNamespace(Session=lambda:session,Timeout=Timeout,RequestException=RequestError),
                 "yandex_music":SimpleNamespace(Client=Client),"yandex_music.utils.request":SimpleNamespace(Request=Request,set_current_endpoint=Mock()),
                 "yandex_music.exceptions":SimpleNamespace(NetworkError=NetworkError,TimedOutError=TimedOutError)}
        with patch.dict(sys.modules,modules):
            client=make_client("fixture")
            self.assertEqual(client.request._request_wrapper("GET","https://fixture.invalid",timeout=15),b"result")
            session.request.assert_called_once_with("GET","https://fixture.invalid",timeout=15,headers={"Authorization":"fixture-only"})
            response.close.assert_called_once()
            response.status_code=403
            with self.assertRaises(ValueError):client.request._request_wrapper("GET","https://fixture.invalid")
            self.assertEqual(response.close.call_count,2)
            session.request.side_effect=Timeout()
            with self.assertRaises(TimedOutError):client.request._request_wrapper("GET","https://fixture.invalid")
            client.request.close();session.close.assert_called_once()
    def test_client_initialization_is_reused_until_authorization_changes(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/"data").mkdir()
            path=root/"data/yandex-auth.json";path.write_text(json.dumps({"access_token":"fixture-one"}))
            first=SimpleNamespace(request=SimpleNamespace(close=Mock()))
            second=SimpleNamespace(request=SimpleNamespace(close=Mock()))
            source=YandexSource(root)
            with patch("yandex_transport.make_client",side_effect=[first,second]) as create:
                self.assertIs(source.authorized_client(),first)
                self.assertIs(source.authorized_client(),first)
                self.assertEqual(create.call_count,1)
                path.write_text(json.dumps({"access_token":"fixture-two"}))
                self.assertIs(source.authorized_client(),second)
                first.request.close.assert_called_once()

    def test_failed_client_creation_does_not_poison_next_attempt(self):
        with tempfile.TemporaryDirectory() as folder:
            root=Path(folder);(root/"data").mkdir()
            (root/"data/yandex-auth.json").write_text(json.dumps({"access_token":"fixture"}))
            source=YandexSource(root);client=object()
            with patch("yandex_transport.make_client",side_effect=[RuntimeError("network"),client]):
                with self.assertRaises(RuntimeError):source.authorized_client()
                self.assertIs(source.authorized_client(),client)


if __name__=="__main__":unittest.main()
