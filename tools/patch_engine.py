import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import autocad_mcp_exe as exe


def dry_run_plan(patch):
    return exe.call("patch dry-run", {"patch": patch})


def apply_staged(patch, dwg_path, out_dir, *, batch_options=None):
    given = {"patch": patch, "dwg_path": os.fspath(dwg_path), "out_dir": os.fspath(out_dir)}
    if batch_options is not None:
        given["batch"] = batch_options
    return exe.call("patch apply-staged", given)


if __name__ == "__main__":
    sys.exit("patch_engine.py is only a library; use: autocad-mcp patch dry-run or autocad-mcp patch apply-staged")
