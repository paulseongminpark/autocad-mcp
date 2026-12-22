#!/usr/bin/env python
"""mint_blank_seed.py -- mint fixtures/blank_seed.dwg ONCE [F4, WAVE-0].

Mints the CADOS blank-seed fixture from the Korean AutoCAD template
(``acad.dwt``, locale ``kor``) via the native ``transform.database.save_as``
op, then captures the
template's default symbol-table content (layers/linetypes/text-styles/
dim-styles/viewports/app-ids/block-table-records/block-definitions/layouts/
xrefs/dictionaries) via ``inspect.database.graph`` so a later diff stage (F5,
``lab/config/diff_scope.json`` ``full_database`` scope) can subtract these
template defaults from a real drawing's symbol tables instead of reporting
them as "added" content.

This script never parses a DWG itself: it asks the host (``autocad-mcp.exe
run``), which opens the template read-only and saves a new drawing. It never
overwrites an existing ``blank_seed.dwg`` unless ``--force`` is passed (the
fixture is meant to be minted ONCE and then committed frozen).

Exit codes:
  0  truthful outcome: DONE, DONE_NEEDS_RUNTIME, or ALREADY_MINTED.
     A missing CAD runtime/template is reported honestly, never faked.
  1  BLOCKED -- a genuine script-side failure.

Standard library only.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
from datetime import datetime, timezone
from pathlib import Path

from places import ROOT
ROUTER_HOME = ROOT
FIXTURES_DIR = ROUTER_HOME / "fixtures"
DEFAULT_OUTPUT = FIXTURES_DIR / "blank_seed.dwg"

import autocad_mcp_exe

MINT_OPERATION = "transform.database.save_as"
BASELINE_OPERATION = "inspect.database.graph"

# acad.dwt (kor locale) install layout: <profile-root>/Autodesk/AutoCAD <ver>/R<rel>/kor/Template/acad.dwt.
# Version-agnostic: glob every installed AutoCAD version/release under the current
# user's profile and pick the highest, so an AutoCAD upgrade needs no code edit.
_TEMPLATE_GLOB = "AutoCAD */R*/kor/Template/acad.dwt"
_TEMPLATE_ENV_VAR = "AUTOCAD_MCP_ACAD_KOR_TEMPLATE_PATH"


def _candidate_template_paths() -> list[Path]:
    home = Path.home()
    candidates: list[Path] = []
    for base in (home / "AppData" / "Local" / "Autodesk", home / "AppData" / "Roaming" / "Autodesk"):
        if not base.is_dir():
            continue
        candidates.extend(sorted(base.glob(_TEMPLATE_GLOB), reverse=True))
    return candidates


def find_template(explicit: str | None) -> Path | None:
    """Locate the Korean acad.dwt. Honest None if it cannot be found anywhere."""
    if explicit:
        p = Path(explicit)
        return p if p.is_file() else None
    env = os.environ.get(_TEMPLATE_ENV_VAR)
    if env:
        p = Path(env)
        if p.is_file():
            return p
    for cand in _candidate_template_paths():
        if cand.is_file():
            return cand
    return None


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with open(path, "rb") as fh:
        for chunk in iter(lambda: fh.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def _write_sha256_sidecar(dwg_path: Path) -> Path:
    digest = _sha256_file(dwg_path)
    sidecar = dwg_path.with_suffix(dwg_path.suffix + ".sha256")
    sidecar.write_text(f"{digest}  {dwg_path.name}\n", encoding="ascii")
    return sidecar


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _deferred_mint_command(template_hint: str, output: Path) -> str:
    return (
        '$env:PYTHONUTF8=1; python lab/mint_blank_seed.py '
        f'--template "{template_hint}" --output "{output}"'
    )


def _run_native_op(*, drawing: Path, operation: str, run_dir: Path,
                   write_mode: str, args: dict | None = None, timeout: int = 180) -> dict:
    try:
        return autocad_mcp_exe.call(
            "run",
            {"op_id": operation, "args": args or {}, "write_mode": write_mode,
             "dwg": str(drawing), "out": str(run_dir)},
            timeout=timeout)
    except (OSError, RuntimeError, subprocess.TimeoutExpired) as exc:
        return {"status": "error", "reason": f"{type(exc).__name__}: {exc}"}


def mint_blank_seed(*, template: str | None, output: Path, run_dir: Path,
                    baseline: Path | None = None, force: bool = False,
                    timeout: int = 180) -> dict:
    """Mint fixtures/blank_seed.dwg once; return a truthful structured result."""
    schema = "autocad_mcp.mint_blank_seed.v1"
    baseline_target = baseline if baseline is not None else output.parent / f"{output.stem}.symbol_table_baseline.json"

    if output.exists() and not force:
        return {
            "schema": schema,
            "status": "ALREADY_MINTED",
            "detail": f"{output} already exists; pass --force to re-mint (the fixture is meant to be frozen).",
            "dwg_path": str(output),
            "sha256": _sha256_file(output),
        }

    template_path = find_template(template)
    if template_path is None:
        hint = template or f"$env:{_TEMPLATE_ENV_VAR} or {_TEMPLATE_GLOB} under %LOCALAPPDATA%/%APPDATA%\\Autodesk"
        return {
            "schema": schema,
            "status": "DONE_NEEDS_RUNTIME",
            "detail": "Korean acad.dwt template not found on this machine.",
            "deferred_command": _deferred_mint_command(hint, output),
            "template_glob": _TEMPLATE_GLOB,
        }

    minted = (run_dir / "mint" / output.name).resolve()
    minted.parent.mkdir(parents=True, exist_ok=True)
    minted.unlink(missing_ok=True)
    mint_result = _run_native_op(
        drawing=template_path, operation=MINT_OPERATION, run_dir=minted.parent,
        write_mode="write_copy", args={"output_path": str(minted)}, timeout=timeout,
    )
    if mint_result.get("status") != "ok":
        return {
            "schema": schema,
            "status": "DONE_NEEDS_RUNTIME",
            "detail": "Live mint through the host did not complete.",
            "deferred_command": _deferred_mint_command(str(template_path), output),
            "error_code": mint_result.get("error_code"),
            "reason": mint_result.get("reason"),
        }

    if not minted.is_file():
        return {
            "schema": schema,
            "status": "BLOCKED",
            "detail": "The host reported ok but the new drawing does not exist on disk.",
            "expected_path": str(minted),
            "result": mint_result.get("result"),
        }
    output.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(minted, output)

    sha256_path = _write_sha256_sidecar(output)

    baseline_run_dir = run_dir / "baseline"
    baseline_result = _run_native_op(
        drawing=output,
        operation=BASELINE_OPERATION,
        run_dir=baseline_run_dir,
        write_mode="read",
        timeout=timeout,
    )
    baseline_ok = baseline_result.get("status") == "ok" and bool(baseline_result.get("result"))
    baseline_payload = baseline_result.get("result") if baseline_ok else None

    concern = None
    baseline_path = None
    if baseline_ok and baseline_payload is not None:
        modelspace_entities = baseline_payload.get("modelspace_entities")
        if modelspace_entities != 0:
            concern = f"blank_seed.dwg has {modelspace_entities} modelspace entities (expected 0)"
        try:
            source_dwg = str(output.relative_to(ROUTER_HOME)).replace("\\", "/")
        except ValueError:
            source_dwg = str(output)
        baseline_doc = {
            "schema": "autocad_mcp.blank_seed_symbol_table_baseline.v1",
            "generated_at": _now_iso(),
            "source_dwg": source_dwg,
            "source_dwg_sha256": _sha256_file(output),
            "minted_from_template": str(template_path),
            "captured_via_operation": BASELINE_OPERATION,
            "note": (
                "Default symbol-table/graph content of a fresh drawing minted from the "
                "kor acad.dwt template. F5 (lab/config/diff_scope.json, full_database scope) "
                "subtracts these {handle,name} records from a real drawing's symbol "
                "tables so template defaults are never reported as added content. "
                "modelspace_entities is expected to be 0."
            ),
            "baseline": baseline_payload,
        }
        baseline_target.parent.mkdir(parents=True, exist_ok=True)
        baseline_target.write_text(
            json.dumps(baseline_doc, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        baseline_path = baseline_target
    else:
        concern = "baseline capture (inspect.database.graph) failed after a successful mint"

    return {
        "schema": schema,
        "status": "DONE",
        "detail": "Minted fixtures/blank_seed.dwg from the kor acad.dwt template via transform.database.save_as.",
        "dwg_path": str(output),
        "sha256_path": str(sha256_path),
        "sha256": _sha256_file(output),
        "baseline_path": str(baseline_path) if baseline_path else None,
        "modelspace_entities": (baseline_payload or {}).get("modelspace_entities"),
        "concern": concern,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--template", help="explicit path to the Korean acad.dwt (else auto-discovered)")
    parser.add_argument("--output", default=str(DEFAULT_OUTPUT), help="output .dwg path (default: fixtures/blank_seed.dwg)")
    parser.add_argument("--baseline", default=None,
                        help="output baseline JSON path (default: <output-stem>.symbol_table_baseline.json next to --output)")
    parser.add_argument("--run-dir", default=None, help="folder for what the host wrote on the way")
    parser.add_argument("--force", action="store_true", help="re-mint even if the output already exists")
    parser.add_argument("--timeout", type=int, default=180, help="timeout of each host call in seconds")
    args = parser.parse_args(argv)

    output = Path(args.output)
    baseline = Path(args.baseline) if args.baseline else None
    run_dir = Path(args.run_dir) if args.run_dir else ROUTER_HOME / "runs" / "mint_blank_seed"

    try:
        result = mint_blank_seed(
            template=args.template, output=output, run_dir=run_dir,
            baseline=baseline, force=args.force, timeout=args.timeout,
        )
    except Exception as exc:  # genuine script-side failure
        result = {
            "schema": "autocad_mcp.mint_blank_seed.v1",
            "status": "BLOCKED",
            "detail": f"{type(exc).__name__}: {exc}",
        }

    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result.get("status") in {"DONE", "DONE_NEEDS_RUNTIME", "ALREADY_MINTED"} else 1


if __name__ == "__main__":
    raise SystemExit(main())
