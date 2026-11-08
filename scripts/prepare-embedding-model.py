"""Prepare the DO-03 snapshot using the existing resumable downloader and embedding checks."""

import runpy
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PREPARATION = runpy.run_path(str(ROOT / "scripts/prepare-model.py"))
VERIFY = runpy.run_path(str(ROOT / "scripts/verify-embedding-model.py"))["verify"]
# Each runpy load has its own checker dictionary; the DO-02 entry point is unchanged.
PREPARATION["prepare"].__globals__["CHECKS"]["verify"] = VERIFY
prepare = PREPARATION["prepare"]


def main():
    if "--lock" not in sys.argv:
        sys.argv.extend(["--lock", str(ROOT / "deploy/embedding-model.lock.json")])
    return PREPARATION["main"]()


if __name__ == "__main__":
    sys.exit(main())
