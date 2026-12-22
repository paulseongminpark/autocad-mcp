import os
import subprocess
import sys
from pathlib import Path

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import autocad_mcp_exe as exe
from cadctl_writes import Writes

ROUTER_HOME = Path(exe.HOME)
DISPLAY_MEMBERSHIP_STRICT_LAYER_ENTITIES_V1 = "strict_layer_entities_v1"


def _blocked(name, reason, **extra):
    return {"schema": exe.SCHEMA + name, "status": "blocked", "reason": reason, **extra}


class Cad(Writes):
    def __init__(self, router_home=None):
        self._given_home = router_home
        self.router_home = Path(router_home or ROUTER_HOME)

    def _call(self, tool, wait=None, /, **arguments):
        given = {name: os.fspath(value) if isinstance(value, os.PathLike) else value
                 for name, value in arguments.items() if value is not None}
        try:
            return exe.call(tool, given, self._given_home, wait)
        except subprocess.TimeoutExpired:
            return {"schema": exe.SCHEMA + "cadctl.error.v1", "status": "error", "reason": f"{tool} did not finish within {wait} s"}

    def status(self, *, schema_version=1, expected_revision=None, mcp_definitions=None, mcp_dispatch=None):
        if isinstance(schema_version, bool) or schema_version not in (1, 2):
            raise ValueError("schema_version must be exactly 1 or 2")
        if schema_version == 1 and expected_revision is not None:
            raise ValueError("expected_revision is valid only when schema_version is 2")
        return self._call("cad.status", schema_version=int(schema_version), expected_revision=expected_revision)

    def inspect(self, dwg_path, out_dir, mode="graph", include_rich=False):
        return self._call("cad.inspect_drawing", dwg=dwg_path, out=out_dir, mode=mode, include_rich=bool(include_rich))

    def query(self, ir_path, sql):
        return self._call("cad.query_entities", ir=ir_path, sql=sql)

    def get_entity(self, ir_path, handle):
        return self._call("cad.get_entity", ir=ir_path, handle=str(handle))

    def validate(self, ir_path):
        if not os.path.exists(ir_path):
            return _blocked("cadctl.validate.v1", f"IR file not found: {ir_path}")
        answer = self._call("cad.validate_ir", ir=ir_path, run_dir=os.path.dirname(os.path.abspath(ir_path)))
        if not str(answer.get("schema")).endswith("validation_report.v1"):
            return answer
        return {"schema": exe.SCHEMA + "cadctl.validate.v1", "status": "ok", "report": answer}

    def registry_list(self):
        return self._call("cad.registry_list")

    def registry_coverage(self):
        return self._call("cad.registry_status")

    def registry_explain(self, op_id):
        return self._call("cad.registry_explain", op_id=op_id)

    def diff_before_after(self, pre_ir_path, post_ir_path):
        if not (os.path.exists(pre_ir_path) and os.path.exists(post_ir_path)):
            return _blocked("cad_diff.v1", "pre_ir or post_ir file not found", pre_ir=str(pre_ir_path), post_ir=str(post_ir_path))
        return self._call("cad.diff_before_after", pre_ir=pre_ir_path, post_ir=post_ir_path)

    def visual_report(self, source_ref, kind="png", artifact_id=None, out_dir=None, route=None):
        return self._call("cad.visual_report", source_ref=source_ref, kind=kind, artifact_id=artifact_id,
                          out_dir=out_dir, route=route)

    def inspect_display_membership(self, dwg_path, target_layers, out_dir=None, *,
                                   geometry_scope=DISPLAY_MEMBERSHIP_STRICT_LAYER_ENTITIES_V1, timeout=240):
        return self._call("cad.inspect_display_membership", dwg=dwg_path, target_layers=target_layers,
                          out=out_dir, geometry_scope=geometry_scope, timeout=timeout)

    def live_status(self):
        return self._call("cad.live_status")


def _module_function(name):
    def function(*args, **kwargs):
        return getattr(Cad(), name)(*args, **kwargs)
    function.__name__ = function.__qualname__ = name
    return function


(status, inspect, query, get_entity, validate, registry_list, registry_coverage, registry_explain,
 run_operation, run_command_template, patch_dry_run, patch_apply_staged, diff_before_after,
 visual_report, inspect_display_membership, live_status) = map(_module_function, (
     "status", "inspect", "query", "get_entity", "validate", "registry_list", "registry_coverage", "registry_explain",
     "run_operation", "run_command_template", "patch_dry_run", "patch_apply_staged", "diff_before_after",
     "visual_report", "inspect_display_membership", "live_status"))
