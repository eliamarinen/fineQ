"""In-memory, non-persistent rate limiting.

Keys are HMACs of client addresses, never raw addresses, and nothing is
written to disk.  Limits reset when the process restarts.
"""

from __future__ import annotations

import hashlib
import hmac
import os
import threading
import time
from collections import deque


class RateLimiter:
    def __init__(self) -> None:
        self._lock = threading.Lock()
        self._buckets: dict[str, deque[float]] = {}
        self._secret = os.urandom(32)

    def key_for(self, value: str) -> str:
        return hmac.new(
            self._secret, value.encode("utf-8", "replace"), hashlib.sha256
        ).hexdigest()[:24]

    def hit(self, key: str, *, limit: int, window_s: float) -> bool:
        """Record one event.  Returns False when the limit is exceeded."""
        now = time.monotonic()
        with self._lock:
            bucket = self._buckets.setdefault(key, deque())
            cutoff = now - window_s
            while bucket and bucket[0] <= cutoff:
                bucket.popleft()
            if len(bucket) >= limit:
                return False
            bucket.append(now)
            return True

    def prune(self, *, max_age_s: float = 86400.0) -> None:
        now = time.monotonic()
        with self._lock:
            stale = []
            for key, bucket in self._buckets.items():
                while bucket and bucket[0] <= now - max_age_s:
                    bucket.popleft()
                if not bucket:
                    stale.append(key)
            for key in stale:
                self._buckets.pop(key, None)
