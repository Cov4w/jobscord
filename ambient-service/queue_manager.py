import threading
import time
from collections import deque


class PriorityQueueManager:
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.queues = {p: deque() for p in ("P0", "P1", "P2")}
        self.last_promotion = float("-inf")
        self._lock = threading.Lock()

    def enqueue(self, priority, payload, dedup_key=None, *, coalesce_key=None,
                merge_fn=None, has_uttr_fn=None, max_batch=10):
        """Return (accepted, newly inserted job or None)."""
        with self._lock:
            queue = self.queues[priority]
            if coalesce_key is not None:
                latest = None
                for job in reversed(queue):
                    if job["coalesce_key"] != coalesce_key:
                        continue
                    if latest is None:
                        latest = job["payload"]
                    if has_uttr_fn and has_uttr_fn(job["payload"], payload):
                        return True, None
                if latest is not None and merge_fn and len(latest["events"]) < max_batch:
                    merge_fn(latest, payload)
                    return True, None
            if dedup_key is not None and any(j["dedup_key"] == dedup_key for j in queue):
                return True, None
            if sum(map(len, self.queues.values())) >= (64 if priority == "P0" else 56):
                return False, None
            queue.append(dict(priority=priority, payload=payload, dedup_key=dedup_key,
                              coalesce_key=coalesce_key, queued_at=self.clock()))
            return True, queue[-1]

    def dequeue(self):
        with self._lock:
            now = self.clock()
            low = self.queues["P2"]
            if low and now - max(low[0]["queued_at"], self.last_promotion) >= 15:
                self.last_promotion = now
                return low.popleft()
            return next((q.popleft() for q in self.queues.values() if q), None)
