"""Serialize acoustic work but let fresh tracks run at committed checkpoints.

Each task keeps its own Python stack, audio and text. A permit covers source
access and model inference. At a checkpoint no inference remains in flight;
weights may be shared while all per-song alignment state stays in that task.
"""
import heapq
import itertools
import threading


class CooperativeGate:
    def __init__(self):
        self.changed=threading.Condition()
        self.waiting=[]
        self.order=itertools.count()
        self.active=None

    def _wait(self,ticket):
        while self.active is not None or self.waiting[0][2] is not ticket:
            self.changed.wait()
        heapq.heappop(self.waiting)
        self.active=ticket

    def acquire(self,priority=0):
        ticket=Ticket(self,priority)
        with self.changed:
            heapq.heappush(self.waiting,(priority,next(self.order),ticket))
            self._wait(ticket)
        return ticket

    def has_fresh_waiter(self):
        with self.changed:return bool(self.waiting and self.waiting[0][0]==0)

    def _checkpoint(self,ticket,delivered):
        with self.changed:
            if self.active is not ticket:raise RuntimeError('checkpoint without acoustic permit')
            if delivered and ticket.priority==0:ticket.priority=1
            if not self.waiting:return
            # A ready foreground continuation precedes an optional cache refresh.
            if self.waiting[0][0]>ticket.priority:return
            self.active=None
            heapq.heappush(self.waiting,(ticket.priority,next(self.order),ticket))
            self.changed.notify_all()
            self._wait(ticket)

    def _release(self,ticket):
        with self.changed:
            if self.active is not ticket:raise RuntimeError('release without acoustic permit')
            self.active=None
            self.changed.notify_all()

    def _source_call(self,ticket,operation):
        # A cache check uses its own HTTP client. Network I/O need not retain
        # the acoustic permit while a new recording is ready for inference.
        with self.changed:
            if self.active is not ticket:raise RuntimeError('source call without acoustic permit')
            self.active=None;self.changed.notify_all()
        try:return operation()
        finally:
            with self.changed:
                heapq.heappush(self.waiting,(ticket.priority,next(self.order),ticket))
                self._wait(ticket)


class Ticket:
    def __init__(self,gate,priority):self.gate=gate;self.priority=priority
    def checkpoint(self,delivered=False):self.gate._checkpoint(self,delivered)
    def background(self):
        self.priority=2
        self.checkpoint()
    def source_call(self,operation):return self.gate._source_call(self,operation)
    def close(self):self.gate._release(self)
    def __enter__(self):return self
    def __exit__(self,*error):self.close()
