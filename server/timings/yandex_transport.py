"""Reuse HTTPS connections in the server-only, single-worker Yandex client."""


def make_client(token):
    import requests
    from yandex_music import Client
    from yandex_music.utils.request import Request, set_current_endpoint
    from yandex_music.exceptions import NetworkError, TimedOutError

    class PooledRequest(Request):
        def __init__(self):
            super().__init__()
            self.session=requests.Session()

        def _request_wrapper(self,*args,**kwargs):
            set_current_endpoint(*args[:2])
            kwargs=self._prepare_kwargs(kwargs)
            try:
                response=self.session.request(*args,**kwargs)
            except requests.Timeout as error:
                raise TimedOutError from error
            except requests.RequestException as error:
                raise NetworkError(error) from error
            try:
                if not 200<=response.status_code<300:
                    self._handle_error_response(response.status_code,response.content)
                return response.content
            finally:
                response.close()

        def close(self):self.session.close()

    request=PooledRequest()
    try:return Client(token,request=request).init(timeout=15)
    except Exception:
        request.close()
        raise
