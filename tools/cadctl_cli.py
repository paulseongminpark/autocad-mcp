#!/usr/bin/env python
import json
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import autocad_mcp_exe as exe
import cadctl


def option(argv, *names):
    for index, word in enumerate(argv):
        for name in names:
            if word == name and index + 1 < len(argv):
                return argv[index + 1]
            if word.startswith(name + "="):
                return word[len(name) + 1:]
    return None


def text_of(answer):
    return (json.dumps(answer, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def code_of(answer):
    return 1 if str(answer.get("status", "")).lower() == "error" else 0


def emit(answer):
    sys.stdout.buffer.write(text_of(answer))
    return code_of(answer)


def forward(argv):
    done = exe.run(argv)
    sys.stderr.buffer.write(done.stderr)
    try:
        answer = json.loads(done.stdout)
    except ValueError:
        answer = None
    if not isinstance(answer, dict):
        sys.stdout.buffer.write(done.stdout)
        return done.returncode
    sys.stdout.buffer.write(text_of(answer) if exe.fill(answer) else done.stdout)
    return done.returncode or code_of(answer)


def main(argv=None):
    argv = sys.argv[1:] if argv is None else list(argv)
    ir = option(argv, "--ir")
    if argv[:1] == ["validate"] and ir is not None and option(argv, "--run-dir") is None:
        return emit(cadctl.validate(ir))
    if argv[:1] == ["diff"] and not (option(argv, "--pre-ir", "--before") and option(argv, "--post-ir", "--after")):
        return emit({"schema": exe.SCHEMA + "cad_diff.v1", "status": "blocked",
                     "reason": "diff requires --before/--after or --pre-ir/--post-ir"})
    return forward(argv)


if __name__ == "__main__":
    raise SystemExit(main())
