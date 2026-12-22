from pathlib import Path

SOURCE = "a" * 64
RESULT = "b" * 64


def ran(operation, result, *, path=None, sha256=RESULT, write_mode="write_copy", status="ok",
        before=SOURCE, after=SOURCE):
    told = {
        "schema": "autocad_mcp.cadctl.run_operation.v1",
        "status": status,
        "operation": operation,
        "write_mode": write_mode,
        "registry_operation_status": "implemented",
        "executed": True,
        "reason": None,
        "original_sha256_before": before,
        "original_sha256_after": after,
        "original_unchanged": before == after,
        "result": result,
    }
    if path is not None:
        told.update(staged_result=str(path), staged_result_sha256=sha256)
    return told


def refused(operation, status, reason):
    return {
        "schema": "autocad_mcp.cadctl.run_operation.v1",
        "status": status,
        "operation": operation,
        "executed": False,
        "reason": reason,
    }


class FakeCad:
    def __init__(self, results, found=()):
        self.results = dict(results)
        self.found = list(found)
        self.calls = []

    def run_operation(self, op_id, args=None, write_mode=None, dwg_path=None, out_dir=None):
        self.calls.append({"operation": op_id, "args": args, "write_mode": write_mode, "dwg": dwg_path})
        result = self.results.get(op_id)
        if not isinstance(result, dict) or result.get("status") == "error":
            told = ran(op_id, result, status="error")
            told["reason"] = (result or {}).get("error")
            return told
        path = Path(out_dir) / "result.dwg"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(Path(dwg_path).read_bytes() + op_id.encode("ascii"))
        return ran(op_id, dict(result), path=path)

    def inspect(self, dwg_path, out_dir, mode="graph", include_rich=False):
        self.calls.append({"operation": "inspect", "dwg": dwg_path})
        path = Path(out_dir) / "dwg_graph_ir.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text("{}", encoding="utf-8")
        return {"status": "ok", "dwg_graph_ir": str(path)}

    def get_entity(self, ir_path, handle):
        rows = [{"handle": handle}] if handle in self.found else []
        return {"status": "ok", "row_count": len(rows), "rows": rows}
