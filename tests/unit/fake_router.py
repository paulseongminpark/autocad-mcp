from __future__ import annotations

import hashlib
import json
import shutil
import subprocess
import types
from pathlib import Path


class NativeError(Exception):
    def __init__(self, code: str, message: str):
        super().__init__(message)
        self.code = code


def drawing(entities=(), *, layers=("0",), **symbol_tables) -> dict:
    tables = {"layers": [{"name": n, "handle": "L%d" % i} for i, n in enumerate(layers)]}
    for key, names in symbol_tables.items():
        tables[key] = [{"name": n} for n in names]
    return {
        "modelspace_entities": len(entities),
        "database": {"header_vars": {}},
        "symbol_tables": tables,
        "block_definitions": [],
        "entities": list(entities),
        "coverage": {"sections_present": ["entities", "symbol_tables"]},
    }


def line(handle: str, *, layer: str = "0", **extra) -> dict:
    return dict({"handle": handle, "dxf_name": "AcDbLine", "owner_handle": "1F",
                 "space": "model", "layer": layer,
                 "start": [0, 0, 0], "end": [100, 0, 0]}, **extra)


def save(path: Path, graph: dict) -> Path:
    path.write_text(json.dumps(graph), encoding="utf-8")
    return path


def load(path) -> dict:
    return json.loads(Path(path).read_text(encoding="utf-8"))


def _sha256(path) -> str:
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()


def _find(graph: dict, handle: str) -> dict:
    for entity in graph["entities"]:
        if entity["handle"] == handle:
            return entity
    raise NativeError("ENTITY_NOT_FOUND", "no writable entity for handle %s" % handle)


def _write_line(graph: dict, args: dict) -> dict:
    handle = "N%d" % len(graph["entities"])
    graph["entities"].append(line(handle, layer=args.get("layer") or "0",
                                  start=args["start"], end=args["end"]))
    graph["modelspace_entities"] = len(graph["entities"])
    return {"created": True, "new_handle": handle}


def _set_layer(graph: dict, args: dict) -> dict:
    _find(graph, args["handle"])["layer"] = args["set_layer"]
    return {"modified": True}


def _set_xdata(graph: dict, args: dict) -> dict:
    entity = _find(graph, args["handle"])
    blocks = [b for b in entity.get("xdata", []) if b["app"] != args["app_name"]]
    rows = [v if isinstance(v, dict) else {"code": 1000, "value": v}
            for v in args["values"]]
    entity["xdata"] = blocks + [{"app": args["app_name"], "rows": rows}]
    return {"set": True, "item_count": len(rows)}


def _create_layer(graph: dict, args: dict) -> dict:
    graph["symbol_tables"]["layers"].append({"name": args["name"], "handle": "LN"})
    return {"created": True}


_HANDLERS = {
    "write.entity.line": _write_line,
    "modify.entity.common": _set_layer,
    "modify.entity.xdata": _set_xdata,
    "write.layer.create": _create_layer,
}


class FakeRouter:
    def __init__(self, home: Path):
        self.home = home
        self.operations: list[str] = []

    def install(self, monkeypatch, run_job) -> "FakeRouter":
        monkeypatch.setattr(run_job, "ROUTER_HOME", self.home)
        monkeypatch.setattr(run_job, "subprocess", types.SimpleNamespace(
            run=self._run, DEVNULL=subprocess.DEVNULL,
            TimeoutExpired=subprocess.TimeoutExpired))
        return self

    def _run(self, cmd, **_kwargs):
        named = {cmd[i][1:]: cmd[i + 1] for i in range(len(cmd) - 1)
                 if str(cmd[i]).startswith("-")}
        if named["Action"] == "run-native-write-batch":
            answer, code = self._write_batch(named), 0
        else:
            answer, code = self._cad_job(named)
        return types.SimpleNamespace(stdout=json.dumps(answer), stderr="", returncode=code)

    def _native(self, operation: str, graph: dict, args: dict) -> dict:
        self.operations.append(operation)
        doc = {"schema": "ariadne.autocad_native_job_result.v1",
               "engine": "native_objectarx", "operation": operation, "status": "ok"}
        try:
            doc["result"] = (graph if operation == "inspect.database.graph"
                             else _HANDLERS[operation](graph, args))
        except NativeError as exc:
            doc.update(status="error", error_code=exc.code, error=str(exc))
        return doc

    def _cad_job(self, named: dict):
        operation, source = named["Operation"], Path(named["InputPath"])
        run = self.home / "runs" / ("%03d" % len(self.operations))
        run.mkdir(parents=True)
        writes = named.get("WriteMode") == "write_copy"
        working = source
        if writes:
            working = run / "input.dwg"
            shutil.copyfile(source, working)
        before = _sha256(working)
        graph = load(working)
        args = load(named["JobPath"])["args"] if "JobPath" in named else {}
        doc = self._native(operation, graph, args)
        ok = doc["status"] == "ok"
        if writes and ok:
            save(working, graph)
        result_json = run / "native_cad_job_result.json"
        result_json.write_text(json.dumps(doc), encoding="utf-8")
        engine_exit_code = 0 if ok else -3
        return {
            "schema": "ariadne.autocad_router_run.v2",
            "status": "PASS" if ok else "ROUTE_NONZERO",
            "executed_route": "dwg_truth_autocad",
            "execution": {"engine_exit_code": engine_exit_code, "engine_output": {
                "engine_exit_code": engine_exit_code, "executed": True,
                "mode": "native_cad_job", "operation": operation,
                "status": "ok" if ok else "native_cad_job_failed",
                "input": str(working), "original_input": str(source),
                "request_input": str(source),
                "input_kind": "staged_copy" if writes else "original_readonly",
                "write_mode": named.get("WriteMode"),
                "working_sha256_before": before, "working_sha256_after": _sha256(working),
                "save_command_issued": writes and ok,
                "result_json": str(result_json),
            }},
        }, 0

    def _write_batch(self, named: dict) -> dict:
        staged, run = Path(named["InputPath"]), Path(named["Out"])
        graph = load(staged)
        results = []
        for job in load(named["JobListPath"]):
            doc = self._native(job["operation"], graph, load(job["job_file"])["args"])
            Path(job["result_file"]).write_text(json.dumps(doc), encoding="utf-8")
            results.append({"index": job["index"], "operation": job["operation"],
                            "status": doc["status"], "error_code": "",
                            "result_file": job["result_file"]})
        ok = all(r["status"] == "ok" for r in results)
        if ok:
            save(staged, graph)
        envelope = {"status": "PASS" if ok else "PARTIAL", "qsave_done": ok,
                    "engine_exit_code": 0, "results": results}
        (run / "write_batch_result.json").write_text(json.dumps(envelope), encoding="utf-8")
        return envelope


def patch_doc(operations, *, preconditions=None, postconditions=None) -> dict:
    doc = {
        "schema": "ariadne.cad_patch.v1",
        "patch_id": "case",
        "target_dwg": {"original_path": "input.dwg", "staged_path": "staged_input.dwg"},
        "operations": [dict({"step_id": "s%d" % i}, **op) for i, op in enumerate(operations)],
        "postconditions": (postconditions if postconditions is not None
                           else [{"subject": "entity_count", "op": "delta_ge", "value": 0}]),
        "policy": {"staged_copy": True, "write_mode": "write_copy"},
    }
    if preconditions is not None:
        doc["preconditions"] = preconditions
    return doc
