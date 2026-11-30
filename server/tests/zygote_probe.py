"""A child for tests/test_zygote.py: run as ``python -m tests.zygote_probe <out> [mode]``, it writes what it sees."""

import json
import os
import sys
import time

if __name__ == "__main__":
    out, mode = sys.argv[1], (sys.argv[2] if len(sys.argv) > 2 else "")
    for f in (0.5, 1.0):
        print(f"progress {f}", flush=True)
    from threadpoolctl import threadpool_info

    seen = {
        "argv": sys.argv[1:], "cwd": os.getcwd(), "name": __name__,
        "env": os.environ.get("NF_PROBE"), "oom": open("/proc/self/oom_score_adj").read().strip(),
        "pools": sorted({(i["user_api"], i["num_threads"]) for i in threadpool_info()}),
    }
    with open(out, "w") as f:
        json.dump(seen, f)
    if mode == "fail":
        print("the probe failed on purpose", file=sys.stderr)
        sys.exit(3)
    if mode == "sleep":
        time.sleep(60)
