#!/usr/bin/env python
"""Ask the installed AutoCAD console whether it solves geometric constraints without a window."""
from __future__ import annotations

import argparse
import glob
import json
import os
import shutil
import subprocess
import sys
import tempfile
from datetime import datetime, timezone
from pathlib import Path

from places import LAB, ROOT

ROUTER_HOME = ROOT
DEFAULT_FIXTURE = ROUTER_HOME / "tests" / "fixtures" / "native_sample.dwg"

LINE_P1 = (0.0, 0.0, 0.0)
LINE_P2 = (10.0, 0.02, 0.0)
GEOMETRY_TOL = 1e-6

ENV_OUT = "AUTOCAD_MCP_DCM_PROBE_OUT"
LISP_DEFUN = "AUTOCAD_MCP_DCM_PROBE"
OWN_SETTINGS = "autocad-mcp-lab"


def _detect_accoreconsole_candidates() -> list[str]:
    cands: list[str] = []
    env = os.environ.get("AUTOCAD_MCP_AUTOCAD")
    if env:
        cands.append(os.path.join(env, "accoreconsole.exe"))
    seen = set()
    for base in (os.environ.get("ProgramW6432"), os.environ.get("ProgramFiles"), r"C:\Program Files"):
        if not base:
            continue
        adsk = os.path.join(base, "Autodesk")
        for d in sorted(glob.glob(os.path.join(adsk, "AutoCAD 20*")), reverse=True):
            exe = os.path.join(d, "accoreconsole.exe")
            if exe not in seen:
                seen.add(exe)
                cands.append(exe)
    cands += ["accoreconsole.exe", "accoreconsole"]
    return cands


def find_accoreconsole(candidates: list[str] | None = None) -> str | None:
    for c in (candidates if candidates is not None else _detect_accoreconsole_candidates()):
        if os.path.isabs(c):
            if os.path.exists(c):
                return c
        else:
            found = shutil.which(c)
            if found:
                return found
    return None


def _build_lisp_text() -> str:
    x1, y1, z1 = LINE_P1
    x2, y2, z2 = LINE_P2
    lines = [
        f"(defun c:{LISP_DEFUN} (/ out f p1 p2 ln ed ss bx1 by1 bx2 by2 ax1 ay1 ax2 ay2)",
        f'  (setq out (getenv "{ENV_OUT}"))',
        '  (if (or (null out) (= out "")) (setq out "dcm_probe_result.txt"))',
        f"  (setq p1 (list {x1} {y1} {z1}))",
        f"  (setq p2 (list {x2} {y2} {z2}))",
        '  (command "_.LINE" p1 p2 "")',
        "  (setq ln (entlast))",
        "  (setq ed (entget ln))",
        "  (setq bx1 (car (cdr (assoc 10 ed))))",
        "  (setq by1 (cadr (cdr (assoc 10 ed))))",
        "  (setq bx2 (car (cdr (assoc 11 ed))))",
        "  (setq by2 (cadr (cdr (assoc 11 ed))))",
        "  (setq ss (ssadd))",
        "  (setq ss (ssadd ln ss))",
        '  (command "_.AUTOCONSTRAIN" ss "")',
        "  (command)",
        "  (setq ed (entget ln))",
        "  (setq ax1 (car (cdr (assoc 10 ed))))",
        "  (setq ay1 (cadr (cdr (assoc 10 ed))))",
        "  (setq ax2 (car (cdr (assoc 11 ed))))",
        "  (setq ay2 (cadr (cdr (assoc 11 ed))))",
        '  (setq f (open out "w"))',
        '  (write-line (strcat "before_x1=" (rtos bx1 2 8)) f)',
        '  (write-line (strcat "before_y1=" (rtos by1 2 8)) f)',
        '  (write-line (strcat "before_x2=" (rtos bx2 2 8)) f)',
        '  (write-line (strcat "before_y2=" (rtos by2 2 8)) f)',
        '  (write-line (strcat "after_x1=" (rtos ax1 2 8)) f)',
        '  (write-line (strcat "after_y1=" (rtos ay1 2 8)) f)',
        '  (write-line (strcat "after_x2=" (rtos ax2 2 8)) f)',
        '  (write-line (strcat "after_y2=" (rtos ay2 2 8)) f)',
        "  (close f)",
        f'  (princ "\\n{LISP_DEFUN}_DONE\\n")',
        "  (princ)",
        ")",
        "(princ)",
    ]
    return "\n".join(lines) + "\n"


def _build_scr_text(lisp_path_fwd: str) -> str:
    return "\n".join([
        '(setvar "REPORTERROR" 0)',
        "FILEDIA", "0",
        "CMDECHO", "1",
        f'(setvar "TRUSTEDPATHS" "{lisp_path_fwd.rpartition("/")[0]}")',
        f'(load "{lisp_path_fwd}")',
        LISP_DEFUN,
        "QUIT",
        "",
    ]) + "\n"


def _parse_result_kv(text: str) -> dict[str, float]:
    out: dict[str, float] = {}
    for line in text.splitlines():
        line = line.strip()
        if not line or "=" not in line:
            continue
        key, _, val = line.partition("=")
        try:
            out[key.strip()] = float(val.strip())
        except ValueError:
            continue
    return out


def classify(values: dict[str, float]) -> dict:
    required = ("before_y1", "before_y2", "after_y1", "after_y2")
    missing = [k for k in required if k not in values]
    if missing:
        return {
            "available": None,
            "reason": "result_incomplete",
            "detail": f"missing keys: {sorted(missing)}",
        }
    before_dy = values["before_y2"] - values["before_y1"]
    after_dy = values["after_y2"] - values["after_y1"]
    if abs(before_dy) < GEOMETRY_TOL:
        return {
            "available": None,
            "reason": "test_precondition_failed",
            "detail": (f"drawn line was already horizontal (before_dy={before_dy!r}); "
                       "the probe's own test geometry is invalid, not evidence either way"),
            "before_dy": before_dy,
            "after_dy": after_dy,
        }
    if abs(after_dy) < GEOMETRY_TOL:
        return {
            "available": True,
            "reason": "autoconstrain_solved_geometry",
            "detail": ("AUTOCONSTRAIN snapped the deliberately-non-horizontal LINE to "
                       "exactly horizontal -- AcDbAssocManager::evaluateTopLevelNetwork "
                       "ran and mutated geometry"),
            "before_dy": before_dy,
            "after_dy": after_dy,
        }
    return {
        "available": False,
        "reason": "geometry_unchanged_after_autoconstrain",
        "detail": ("AUTOCONSTRAIN ran but the line's endpoints did not converge; "
                   "the DCM solver did not visibly fire"),
        "before_dy": before_dy,
        "after_dy": after_dy,
    }


def run_probe(engine: str | None = None, fixture: str | Path | None = None,
             timeout: int = 120, keep_stage: bool = False,
             runner=subprocess.run) -> dict:
    fixture_path = Path(fixture) if fixture else DEFAULT_FIXTURE
    resolved_engine = engine or find_accoreconsole()
    deferred_command = f'"{sys.executable}" "{LAB / 'probe_dcm.py'}"'
    probed_at = datetime.now(timezone.utc).isoformat()

    if not resolved_engine or not os.path.exists(resolved_engine):
        return {
            "schema": "autocad_mcp.dcm_probe.v1",
            "probed_at": probed_at,
            "runtime_available": False,
            "available": None,
            "reason": "accoreconsole_not_found",
            "engine_path": resolved_engine,
            "deferred_command": deferred_command,
        }
    if not fixture_path.exists():
        return {
            "schema": "autocad_mcp.dcm_probe.v1",
            "probed_at": probed_at,
            "runtime_available": True,
            "available": None,
            "reason": "fixture_dwg_not_found",
            "engine_path": str(resolved_engine),
            "fixture": str(fixture_path),
            "deferred_command": deferred_command,
        }

    stage_dir = Path(tempfile.mkdtemp(prefix="cados_dcm_probe_"))
    staged_dwg = stage_dir / "staged.dwg"
    shutil.copyfile(fixture_path, staged_dwg)

    lisp_path = stage_dir / "dcm_probe.lsp"
    lisp_path.write_text(_build_lisp_text(), encoding="ascii")
    scr_path = stage_dir / "dcm_probe.scr"
    scr_path.write_text(_build_scr_text(str(lisp_path).replace("\\", "/")), encoding="ascii")
    result_path = stage_dir / "dcm_probe_result.txt"

    env = dict(os.environ)
    env[ENV_OUT] = str(result_path)
    cmd = [str(resolved_engine), "/isolate", OWN_SETTINGS, str(stage_dir / "user"), "/i", str(staged_dwg), "/s", str(scr_path)]

    stdout_text = stderr_text = ""
    exit_code = None
    timed_out = False
    run_error = None
    try:
        proc = runner(
            cmd, cwd=str(stage_dir), env=env, capture_output=True,
            text=True, encoding="utf-8", errors="replace", timeout=timeout,
        )
        stdout_text = proc.stdout or ""
        stderr_text = proc.stderr or ""
        exit_code = proc.returncode
    except subprocess.TimeoutExpired as exc:
        timed_out = True
        run_error = f"accoreconsole timed out after {timeout}s"
        stdout_text = exc.stdout if isinstance(exc.stdout, str) else ""
        stderr_text = exc.stderr if isinstance(exc.stderr, str) else ""
    except OSError as exc:
        run_error = f"failed to launch accoreconsole: {exc}"

    (stage_dir / "stdout.txt").write_text(stdout_text, encoding="utf-8")
    (stage_dir / "stderr.txt").write_text(stderr_text, encoding="utf-8")

    payload = {
        "schema": "autocad_mcp.dcm_probe.v1",
        "probed_at": probed_at,
        "runtime_available": True,
        "engine_path": str(resolved_engine),
        "fixture": str(fixture_path),
        "command": cmd,
        "exit_code": exit_code,
        "timed_out": timed_out,
        "run_error": run_error,
        "stdout_tail": "\n".join(stdout_text.splitlines()[-40:]),
    }

    if run_error is not None:
        payload["available"] = None
        payload["reason"] = "accoreconsole_launch_error"
    elif not result_path.exists():
        payload["available"] = None
        payload["reason"] = "result_file_missing"
    else:
        values = _parse_result_kv(result_path.read_text(encoding="utf-8", errors="replace"))
        payload["endpoints"] = values
        payload.update(classify(values))

    if keep_stage:
        payload["stage_dir"] = str(stage_dir)
    else:
        shutil.rmtree(stage_dir, ignore_errors=True)
    return payload


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--out", default=None, help="write probe JSON to this path")
    ap.add_argument("--engine", default=None, help="override accoreconsole.exe path")
    ap.add_argument("--fixture", default=None, help="override the staged input .dwg")
    ap.add_argument("--timeout", type=int, default=120)
    ap.add_argument("--keep-stage", action="store_true", help="keep the staging dir (debug)")
    args = ap.parse_args()

    payload = run_probe(engine=args.engine, fixture=args.fixture,
                        timeout=args.timeout, keep_stage=args.keep_stage)

    text = json.dumps(payload, indent=1)
    if args.out:
        with open(args.out, "w", encoding="utf-8") as fh:
            fh.write(text)
            fh.flush()
            os.fsync(fh.fileno())
    sys.stdout.write(text)
    sys.stdout.flush()
    return 0


if __name__ == "__main__":
    sys.exit(main())
