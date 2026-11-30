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
