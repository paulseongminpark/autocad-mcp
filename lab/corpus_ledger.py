#!/usr/bin/env python
from __future__ import annotations

import argparse
import json
from collections import Counter
from pathlib import Path
from typing import Any


def _read_text_best_effort(path: Path) -> str:
    for enc in ("utf-8", "cp949"):
        try:
            return path.read_text(encoding=enc)
        except UnicodeDecodeError:
            continue
    return path.read_text(encoding="utf-8", errors="replace")


def _read_json_payload(path: Path) -> dict[str, Any] | None:
    text = _read_text_best_effort(path)
    i = text.find("{")
    if i < 0:
        return None
    return json.loads(text[i:])


def _op_result(env: dict[str, Any], file_dir: Path, op_dirname: str,
               operation_id: str) -> dict[str, Any] | None:
    for op in env.get("ops_run") or []:
        if op.get("operation") != operation_id:
            continue
        ref = op.get("result_ref")
        if not ref:
            break
        ref_path = Path(ref)
        if not ref_path.exists():
            break
        try:
            doc = json.loads(ref_path.read_text(encoding="utf-8-sig"))
        except Exception:
            break
        result = doc.get("result")
        if isinstance(result, dict):
            return result
        break

    stdout_path = file_dir / op_dirname / "stdout.txt"
    if not stdout_path.exists():
        return None
    try:
        doc = _read_json_payload(stdout_path)
    except Exception:
        return None
    if not doc:
        return None
    execution = doc.get("execution", {}) or {}
    engine_output = execution.get("engine_output", {}) or {}
    result = engine_output.get("result", {}) or {}
    return result.get("result")


def build_ledger(run_dir: Path) -> list[dict[str, Any]]:
    run_dir = Path(run_dir)
    rows: list[dict[str, Any]] = []
    envelope_paths = sorted(run_dir.glob("0*/result_envelope.json"))
    for envelope_path in envelope_paths:
        env = json.loads(envelope_path.read_text(encoding="utf-8-sig"))
        file_dir = envelope_path.parent

        row: dict[str, Any] = {
            "source_path": env.get("source_path"),
            "ordinal": env.get("ordinal"),
            "status": env.get("status"),
            "error_class": env.get("error_class"),
            "reason": env.get("reason"),
            "source_sha256_match": env.get("source_sha256_match"),
            "worker_exit_code": env.get("worker_exit_code"),
        }

        summary = _op_result(env, file_dir, "op_00_inspect_database_summary",
                             "inspect.database.summary")
        if summary:
            row["entity_count"] = summary.get("modelspace_entities")
            for key in ("layers", "blocks", "layouts", "insunits"):
                row[key] = summary.get(key)

        entities = _op_result(env, file_dir, "op_02_inspect_entities",
                              "inspect.entities")
        if entities:
            row["entities_truncated"] = entities.get("truncated")
            row["matching_entities"] = entities.get("matching_entities")
            records = entities.get("entities") or []
            if entities.get("truncated") is False and records:
                row["by_entity_type"] = dict(Counter(r.get("dxf_name") for r in records))
                row["by_layer"] = dict(Counter(r.get("layer") for r in records))

        ops_run = env.get("ops_run") or []
        row["op_elapsed_sec"] = {o.get("operation"): o.get("elapsed_sec") for o in ops_run}
        row["op_status"] = {o.get("operation"): o.get("status") for o in ops_run}

        rows.append(row)

    return rows


def _summary(rows: list[dict[str, Any]], out_path: Path) -> dict[str, Any]:
    n_ok = sum(1 for r in rows if r.get("status") == "ok")
    n_sha = sum(1 for r in rows if r.get("source_sha256_match"))
    n_trunc = sum(1 for r in rows if r.get("entities_truncated"))
    total_entities = sum(int(r.get("entity_count") or 0) for r in rows)
    op_bad = [
        (r.get("ordinal"), op, status)
        for r in rows
        for op, status in (r.get("op_status") or {}).items()
        if status != "ok"
    ]
    return {
        "rows": len(rows),
        "ok": n_ok,
        "sha_match": n_sha,
        "entities_total": total_entities,
        "truncated_lists": n_trunc,
        "non_ok_ops": op_bad[:20],
        "non_ok_op_count": len(op_bad),
        "out": str(out_path),
    }


def _write_jsonl(rows: list[dict[str, Any]], out_path: Path) -> None:
    with open(out_path, "w", encoding="utf-8") as fh:
        for row in rows:
            fh.write(json.dumps(row, ensure_ascii=False) + "\n")


def _build_arg_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Build a corpus_query-compatible JSONL ledger from a corpus-batch run directory"
    )
    parser.add_argument("--run-dir", required=True, help="corpus-batch run directory")
    parser.add_argument(
        "--out",
        default=None,
        help="output JSONL path (default: <run-dir>/ledger.jsonl)",
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    parser = _build_arg_parser()
    args = parser.parse_args(argv)

    run_dir = Path(args.run_dir)
    out_path = Path(args.out) if args.out else run_dir / "ledger.jsonl"

    rows = build_ledger(run_dir)
    _write_jsonl(rows, out_path)

    print(json.dumps(_summary(rows, out_path), ensure_ascii=False, indent=1))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
