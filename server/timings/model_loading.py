"""One optional model loader, independent of the inference execution slots."""
import threading,time
from concurrent.futures import ThreadPoolExecutor

_executor=ThreadPoolExecutor(max_workers=1,thread_name_prefix='acoustic-model-load')


class DeferredModelLoad:
    def __init__(self,load):self.load=load;self.future=None;self.lock=threading.Lock();self.failed_at=None

    @property
    def pending(self):
        with self.lock:return self.future is not None and not self.future.done()

    def ready(self):
        with self.lock:
            if self.future is None or self.failed_at is not None and time.monotonic()-self.failed_at>=120:
                self.future=_executor.submit(self.load);self.failed_at=None
            future=self.future
        if not future.done():return False
        try:future.result()
        except Exception as error:
            with self.lock:
                if self.failed_at is None:self.failed_at=time.monotonic()
            # A failed Future must not retain partially constructed model tensors.
            error.__traceback__=None
            raise error from None
        return True
