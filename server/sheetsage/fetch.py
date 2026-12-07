"""Fetch SheetSage2 and its encoder into the image at pinned revisions (Dockerfile, NF_SHEETSAGE=1).

Only what the model loads: its code, configuration and weights, with the licence beside them.  Every file but
the licences is then checked against ``files.sha256``, so the code this image runs (``trust_remote_code``) and
the weights are the ones that were measured, whatever the repositories hold later.
"""

from huggingface_hub import snapshot_download

MODELS = "/app/models"

snapshot_download("m-a-p/SheetSage2", revision="b83c3d79a6d98bcffaf8f9ed112c90aa887887bc",
                  local_dir=f"{MODELS}/sheetsage2",
                  allow_patterns=["*.py", "config.json", "processor_config.json", "model.safetensors", "LICENSE",
                                  "THIRD_PARTY_NOTICES.md"],
                  ignore_patterns=["benchmarks/*", "tests/*", "render_assets/*"])
# The encoder at the revision SheetSage2's own config.json names (base_model_revision).
snapshot_download("m-a-p/MERT-v2-FullSong", revision="d8ba1c745e733b3908ce6ad16ebeb17ac7600a42",
                  local_dir=f"{MODELS}/mert-v2-fullsong",
                  allow_patterns=["*.py", "config.json", "preprocessor_config.json", "weights_manifest.json",
                                  "model.safetensors", "LICENSE", "THIRD_PARTY_NOTICES.md"])
