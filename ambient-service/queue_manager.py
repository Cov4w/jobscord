import time
from collections import deque


class PriorityQueueManager:
    def __init__(self, clock=time.monotonic):
        self.clock = clock
        self.queues = {p: deque() for p in ("P0", "P1", "P2")}
        self.last_promotion = float("-inf")

    def enqueue(self, priority, payload, dedup_key=None):
        queue = self.queues[priority]
        if dedup_key is not None and any(j["dedup_key"] == dedup_key for j in queue):
            return True
        if sum(map(len, self.queues.values())) >= (64 if priority == "P0" else 56):
            return False
        queue.append(dict(priority=priority, payload=payload, dedup_key=dedup_key,
                          queued_at=self.clock()))
        return True

    def dequeue(self):
        now = self.clock()
        low = self.queues["P2"]
        if low and now - max(low[0]["queued_at"], self.last_promotion) >= 15:
            self.last_promotion = now
            return low.popleft()
        return next((q.popleft() for q in self.queues.values() if q), None)
