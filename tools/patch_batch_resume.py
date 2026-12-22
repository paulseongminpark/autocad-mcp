from __future__ import annotations

import glob
import hashlib
import json
import os
from typing import Any, Dict, List, Optional, Tuple

SCHEMA = "ariadne.cad_patch.resume_state.v1"
STATE_FILE = "resume_state.json"
_START_OVER = "use a new out_dir, or pass resume=false to start over from the original"


def sha256_file(path: Optional[str]) -> Optional[str]:
    if not path:
        return None
    try:
        digest = hashlib.sha256()
        with open(path, "rb") as fh:
            for chunk in iter(lambda: fh.read(1 << 20), b""):
                digest.update(chunk)
        return digest.hexdigest()
    except OSError:
        return None


def fingerprint(records: List[Dict[str, Any]]) -> str:
    body = json.dumps([[r["index"], r["native_op"], r.get("args")] for r in records],
                      sort_keys=True, ensure_ascii=False, default=str)
    return hashlib.sha256(body.encode("utf-8")).hexdigest()


def planned_batches(plan: Dict[str, Any],
                    records: List[Dict[str, Any]]) -> List[Tuple[str, str]]:
    return [(b["batch_id"], fingerprint([records[i] for i in b["op_indices"]]))
            for b in plan["batches"]]


def state_path(batches_dir: str) -> str:
    return os.path.join(batches_dir, STATE_FILE)


def _save(batches_dir: str, state: Dict[str, Any]) -> Dict[str, Any]:
    path = state_path(batches_dir)
    pending = path + ".tmp"
    with open(pending, "w", encoding="utf-8") as fh:
        json.dump(state, fh, ensure_ascii=False, indent=2)
    os.replace(pending, path)
    return state


def load(batches_dir: str) -> Dict[str, Any]:
    with open(state_path(batches_dir), "r", encoding="utf-8") as fh:
        state = json.load(fh)
    if (not isinstance(state, dict) or state.get("schema") != SCHEMA
            or not isinstance(state.get("completed"), list)
            or not all(isinstance(b, dict) for b in state["completed"])):
        raise ValueError("not a %s document" % SCHEMA)
    return state


def start(batches_dir: str, staged_dwg: str) -> Dict[str, Any]:
    return _save(batches_dir, {"schema": SCHEMA, "base_sha256": sha256_file(staged_dwg),
                               "completed": []})


def record(batches_dir: str, state: Dict[str, Any], batch_id: str,
           ops_sha256: str, staged_dwg: str) -> Dict[str, Any]:
    state["completed"].append({"batch_id": batch_id, "ops_sha256": ops_sha256,
                               "staged_sha256": sha256_file(staged_dwg)})
    return _save(batches_dir, state)


def _has_finished_batch(batches_dir: str) -> bool:
    for path in glob.glob(os.path.join(glob.escape(batches_dir), "*", "run",
                                       "write_batch_result.json")):
        try:
            with open(path, "r", encoding="utf-8-sig") as fh:
                envelope = json.load(fh)
        except (OSError, ValueError):
            continue
        if (isinstance(envelope, dict) and envelope.get("status") == "PASS"
                and envelope.get("qsave_done")):
            return True
    return False


def resume_point(batches_dir: str, planned: List[Tuple[str, str]], staged_dwg: str,
                 original_dwg: Optional[str] = None) -> Tuple[int, Optional[str]]:
    path = state_path(batches_dir)
    if not os.path.isfile(path):
        if _has_finished_batch(batches_dir):
            return 0, ("finished batches found but %s is missing, so the working copy "
                       "cannot be trusted; %s" % (path, _START_OVER))
        return 0, None
    try:
        state = load(batches_dir)
    except (OSError, ValueError) as exc:
        return 0, "%s cannot be read (%s); %s" % (path, exc, _START_OVER)
    completed = state["completed"]
    if not completed:
        return 0, None
    if original_dwg is not None:
        original_sha = sha256_file(original_dwg)
        if original_sha != state.get("base_sha256"):
            return 0, ("source drawing changed since the finished batches ran "
                       "(expected sha256 %s, found %s); %s"
                       % (state.get("base_sha256"), original_sha, _START_OVER))
    for position, done in enumerate(completed):
        current = planned[position] if position < len(planned) else None
        if current != (done.get("batch_id"), done.get("ops_sha256")):
            return 0, ("finished batch %s does not hold the same operations as this "
                       "patch; %s" % (done.get("batch_id"), _START_OVER))
    expected = completed[-1].get("staged_sha256")
    found = sha256_file(staged_dwg)
    if expected is None or found != expected:
        return 0, ("working copy %s is not what batch %s left behind "
                   "(expected sha256 %s, found %s); %s"
                   % (staged_dwg, completed[-1].get("batch_id"), expected, found,
                      _START_OVER))
    return len(completed), None
