from __future__ import annotations

import hashlib
import re
from collections.abc import Mapping
from dataclasses import dataclass
from pathlib import Path

ENVELOPE_SCHEMA = "autocad_mcp.cadctl.run_operation.v1"
ENGINE_UNAVAILABLE = frozenset({"AUTOCAD_NOT_FOUND", "NO_ENGINE_FOR_AUTOCAD", "CONSOLE_DID_NOT_START", "ENGINE_DID_NOT_DESCRIBE"})
_SHA256 = re.compile(r"[0-9a-f]{64}\Z")


class ExecutionReceiptError(ValueError):
    def __init__(self, code: str, message: str) -> None:
        super().__init__(f"{code}: {message}")
        self.code = code


@dataclass(frozen=True, slots=True)
class ArtifactView:
    path: str
    sha256: str


@dataclass(frozen=True, slots=True)
class ExecutionReceipt:
    executed: bool
    status: str
    result: ArtifactView | None
    failure_codes: tuple[str, ...]

    @property
    def provenance_verified(self) -> bool:
        return not self.failure_codes

    @property
    def outcome_successful(self) -> bool:
        return self.executed and self.status == "ok" and self.provenance_verified

    def require_successful_result(self) -> ArtifactView | None:
        if not self.provenance_verified:
            raise ExecutionReceiptError("RESULT_NOT_BOUND", ", ".join(self.failure_codes))
        if not self.outcome_successful:
            raise ExecutionReceiptError(
                "OUTCOME_NOT_SUCCESSFUL", f"status {self.status}, executed {self.executed}")
        return self.result


def parse_execution_receipt(envelope: Mapping[str, object]) -> ExecutionReceipt:
    if not isinstance(envelope, Mapping) or envelope.get("schema") != ENVELOPE_SCHEMA:
        raise ExecutionReceiptError("INVALID_ENVELOPE", f"expected an envelope of {ENVELOPE_SCHEMA}")
    executed, status = envelope.get("executed"), envelope.get("status")
    if type(executed) is not bool or type(status) is not str:
        raise ExecutionReceiptError("INVALID_ENVELOPE", "executed must be a boolean and status a string")
    if status == "ok" and not executed:
        raise ExecutionReceiptError("INVALID_ENVELOPE", "status ok without an execution")
    result = _result(envelope)
    failures = _original_failures(envelope) if executed or "original_sha256_before" in envelope else []
    if executed and status == "ok" and envelope.get("write_mode") != "read" and result is None:
        failures.append("RESULT_MISSING")
    return ExecutionReceipt(executed, status, result, tuple(failures))


def _result(envelope: Mapping[str, object]) -> ArtifactView | None:
    exported = envelope.get("authorized_native_output_path")
    if isinstance(exported, str):
        file = Path(exported)
        return ArtifactView(exported, hashlib.sha256(file.read_bytes()).hexdigest()) if file.is_file() else None
    path, sha256 = envelope.get("staged_result"), envelope.get("staged_result_sha256")
    return ArtifactView(path, sha256) if isinstance(path, str) and _is_sha256(sha256) else None


def _original_failures(envelope: Mapping[str, object]) -> list[str]:
    before, after = envelope.get("original_sha256_before"), envelope.get("original_sha256_after")
    if not (_is_sha256(before) and _is_sha256(after)):
        return ["ORIGINAL_NOT_OBSERVED"]
    return [] if before == after else ["ORIGINAL_CHANGED"]


def _is_sha256(value: object) -> bool:
    return isinstance(value, str) and _SHA256.match(value) is not None
