#!/usr/bin/env python
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import autocad_mcp_exe as exe


def main(argv=None):
    done = exe.run((sys.argv[1:] if argv is None else argv) or [""])
    sys.stderr.buffer.write(done.stderr)
    try:
        answer = json.loads(done.stdout)
    except ValueError:
        answer = None
    if isinstance(answer, dict) and exe.fill(answer):
        sys.stdout.buffer.write((json.dumps(answer, ensure_ascii=False, indent=2) + "\n").encode("utf-8"))
    else:
        sys.stdout.buffer.write(done.stdout)
    return done.returncode


if __name__ == "__main__":
    raise SystemExit(main())
