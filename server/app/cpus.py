"""How many CPUs this process may really use.

``os.cpu_count()`` is the machine's count. In a container capped by a CPU quota (Railway gives the worker 8 of a
much larger host) it is far more than the quota, and a thread pool sized from it oversubscribes: onnxruntime's
threads spin, the kernel throttles the container for the rest of each period, and a song's separation ran at
half speed (CPU use swinging between 5 and 10 against a limit of 8). The quota, rounded up, is the count to size
pools by; the affinity mask and the machine's count are ceilings on it.
"""

from __future__ import annotations

import math
import os
from pathlib import Path

_CGROUP_V2 = Path("/sys/fs/cgroup/cpu.max")
_CGROUP_V1_QUOTA = Path("/sys/fs/cgroup/cpu/cpu.cfs_quota_us")
_CGROUP_V1_PERIOD = Path("/sys/fs/cgroup/cpu/cpu.cfs_period_us")


def quota(v2: Path = _CGROUP_V2, v1_quota: Path = _CGROUP_V1_QUOTA, v1_period: Path = _CGROUP_V1_PERIOD) -> float | None:
    """The container's CPU quota in CPUs (``2.5`` for 250 ms a 100 ms period), or None when it has none."""
    try:
        limit, period = v2.read_text().split()[:2]
        if limit != "max" and int(period) > 0:
            return int(limit) / int(period)
        return None
    except (OSError, ValueError):
        pass
    try:
        limit, period = int(v1_quota.read_text()), int(v1_period.read_text())
        if limit > 0 and period > 0:
            return limit / period
    except (OSError, ValueError):
        pass
    return None


def seen() -> int:
    """The CPUs this process is scheduled on: the affinity mask where there is one, else the machine's count."""
    try:
        return len(os.sched_getaffinity(0)) or 1
    except (AttributeError, OSError):
        return os.cpu_count() or 1


def available() -> int:
    """The CPUs to size a thread pool by: the quota rounded up, never more than :func:`seen`, at least one."""
    count = seen()
    if (q := quota()) is not None:
        count = min(count, max(1, math.ceil(q)))
    return max(1, count)
