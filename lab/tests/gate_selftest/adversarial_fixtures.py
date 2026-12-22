#!/usr/bin/env python3
from __future__ import annotations

import sys


import cad_op_gate

IR_SCHEMA_ID = cad_op_gate.IR_SCHEMA_ID


def _entity(handle, dxf_name="LINE", layer="0", geometry=None, extra=None):
    e = {"handle": handle, "dxf_name": dxf_name, "layer": layer,
        "geometry": geometry if geometry is not None else {"kind": "line", "start": [0.0, 0.0, 0.0],
                                                            "end": [10.0, 0.0, 0.0]}}
    if extra:
        e.update(extra)
    return e


def _ir(*entities):
    return {"schema": IR_SCHEMA_ID, "entities": [dict(e) for e in entities]}


def case_a_field_absent():
    pre = _ir(_entity("A1", layer="WALLS"))
    post = _ir(_entity("A1", layer="WALLS"))
    return cad_op_gate.check_mutation_pair(pre, post, "A1", "xdata")


def case_b_bucket_collapse():
    degenerate_geom = {"kind": "circle", "center": [0.0, 0.0, 0.0], "radius": 0.0}
    entities = [
        _entity("B1", dxf_name="CIRCLE", layer="0", geometry=degenerate_geom),
        _entity("B2", dxf_name="CIRCLE", layer="0", geometry=degenerate_geom),
    ]
    return cad_op_gate.check_fingerprint_discriminability(entities)


def case_c_key_injected():
    pre = _ir(_entity("C1", layer="0"))
    post_entity = _entity("C1", layer="0")
    post_entity["xdata"] = [{"app": "INJECTED", "value": "not a real replace"}]
    post = _ir(post_entity)
    return cad_op_gate.check_mutation_pair(pre, post, "C1", "layer")


def case_d_coarse_quantized_invisible():
    coarse_geom = {"kind": "line", "start": [0.0, 0.0, 0.0], "end": [10.0, 0.0, 0.0]}
    pre = _ir(_entity("D1", geometry=coarse_geom))
    post = _ir(_entity("D1", geometry=dict(coarse_geom)))
    return cad_op_gate.check_mutation_pair(pre, post, "D1", "geometry.end")


def case_e_wrong_entity_modified():
    pre = _ir(
        _entity("E1", layer="0"),
        _entity("E2", layer="WALLS", geometry={"kind": "line", "start": [0.0, 0.0, 0.0], "end": [5.0, 0.0, 0.0]}),
    )
    post = _ir(
        _entity("E1", layer="0"),
        _entity("E2", layer="MOVED",
               geometry={"kind": "line", "start": [0.0, 0.0, 0.0], "end": [5.0, 0.0, 0.0]}),
    )
    return cad_op_gate.check_mutation_pair(pre, post, "E1", "layer")


CASES = (
    ("field_absent", case_a_field_absent, cad_op_gate.EXIT_HOLLOW, cad_op_gate.STATUS_HOLLOW),
    ("bucket_collapse", case_b_bucket_collapse, cad_op_gate.EXIT_HOLLOW, cad_op_gate.STATUS_HOLLOW),
    ("key_injected", case_c_key_injected, cad_op_gate.EXIT_HOLLOW, cad_op_gate.STATUS_HOLLOW),
    ("coarse_quantized_invisible", case_d_coarse_quantized_invisible,
     cad_op_gate.EXIT_HOLLOW, cad_op_gate.STATUS_HOLLOW),
    ("wrong_entity_modified", case_e_wrong_entity_modified,
     cad_op_gate.EXIT_IRRECONSTRUCTIBLE, cad_op_gate.STATUS_IRRECONSTRUCTIBLE),
)


def run_all():
    return {name: runner() for name, runner, _exit, _status in CASES}


def _selftest() -> int:
    print("== F3-self: 5 hand-built adversarial gate fixtures ==")
    all_ok = True
    for name, runner, expected_exit, expected_status in CASES:
        result = runner()
        ok = (result.get("exit_code") == expected_exit and result.get("status") == expected_status)
        all_ok = all_ok and ok
        print("%-28s: status=%-16s exit=%s (expect %s/%d) %s"
             % (name, result.get("status"), result.get("exit_code"),
                expected_status, expected_exit, "OK" if ok else "MISMATCH"))
    print("RESULT                      : %s" % ("PASS" if all_ok else "FAIL"))
    return 0 if all_ok else 1


if __name__ == "__main__":
    sys.exit(_selftest())
