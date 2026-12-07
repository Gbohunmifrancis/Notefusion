"""SheetSage2 on one recording.  Run by ``app/pipeline/sheetsage.py`` with the Python of SheetSage2's own
virtual environment, so nothing of the worker is imported here and nothing here is imported by the worker:

    python -I sheetsage_child.py <model folder> <encoder folder> <wav> <out folder> <token cap> <threads>

The wav is one the worker decoded itself (SheetSage2 opens what it is given with a bare ffmpeg).  Its ``.lab``
files are left in the out folder for the worker to read.  Exit 3: the decode ran past the token cap (a runaway:
a clip it cannot make sense of decodes to its 5,120-token limit, minutes of work for nothing).
"""

import os
import sys
from pathlib import Path

RUNAWAY = 3


def main(argv: list[str]) -> int:
    model_dir, base_dir, wav, out, cap, threads = argv[0], argv[1], Path(argv[2]), Path(argv[3]), int(argv[4]), int(argv[5])
    # The models are on disk; nothing is fetched.
    os.environ.setdefault("HF_HUB_OFFLINE", "1")
    os.environ.setdefault("TRANSFORMERS_OFFLINE", "1")

    import torch
    from transformers import AutoModel

    torch.set_num_threads(max(1, threads))
    model = AutoModel.from_pretrained(model_dir, trust_remote_code=True, base_model_path=base_dir,
                                      local_files_only=True).eval()

    class Runaway(RuntimeError):
        pass

    def progress(info: dict) -> None:
        if info.get("stage") == "decoding" and info.get("tokens", 0) > cap:
            raise Runaway

    try:
        model.transcribe(wav, output_dir=out, dtype="fp32", progress=progress)
    except Runaway:
        print(f"sheetsage: more than {cap} tokens; stopped", file=sys.stderr)
        return RUNAWAY
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
