"""게임 프레임을 0.1초 틱으로 바꾼다."""

from __future__ import annotations

import time


class TickPacer:
    """초당 열 번만 틱을 준다. 1초 넘게 멈췄으면 밀린 것을 몰아 주지 않고 지금부터 다시 센다."""

    PERIOD = 0.1

    def __init__(self, start: int = 0):
        self.tick = start
        self._due = time.monotonic() + self.PERIOD

    def next(self) -> int | None:
        """틱이 됐으면 그 번호, 아니면 None."""
        now = time.monotonic()
        if now < self._due:
            return None
        self._due = now + self.PERIOD if now - self._due > 1 else self._due + self.PERIOD
        self.tick += 1
        return self.tick

    def wait(self) -> int:
        """다음 틱까지 자고 그 번호를 준다."""
        while (tick := self.next()) is None:
            time.sleep(max(0.0, self._due - time.monotonic()))
        return tick
