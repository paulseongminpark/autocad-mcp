#!/usr/bin/env python
from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
from contextlib import contextmanager
from pathlib import Path
from typing import Dict, Iterable, Iterator, List, Mapping, Optional, Sequence

SCHEMA = "autocad_mcp.cados.merge_gate.v1"


class MergeConflictError(Exception):
    pass


def normalize_path(path) -> str:
    return os.path.normcase(str(Path(path).resolve()))


def find_overlaps(claims: Mapping[str, Sequence[str]]) -> Dict[str, List[str]]:
    owners_by_path: Dict[str, List[str]] = {}
    for owner, paths in claims.items():
        for raw in paths:
            norm = normalize_path(raw)
            owners_by_path.setdefault(norm, []).append(owner)
    return {
        path: sorted(set(owners))
        for path, owners in owners_by_path.items()
        if len(set(owners)) > 1
    }


def check_disjoint(claims: Mapping[str, Sequence[str]]) -> dict:
    overlaps = find_overlaps(claims)
    if overlaps:
        return {
            "schema": SCHEMA,
            "status": "rejected",
            "reason": "overlapping_fileset",
            "overlaps": overlaps,
        }
    return {
        "schema": SCHEMA,
        "status": "ok",
        "reason": None,
        "serialized_order": sorted(claims.keys()),
    }


def git_changed_paths(worktree, base_ref: str = "HEAD") -> List[str]:
    worktree_path = Path(worktree)
    diffed = subprocess.run(
        ["git", "-C", str(worktree_path), "diff", "--name-only", base_ref],
        capture_output=True, text=True, check=True,
    ).stdout.splitlines()
    untracked = subprocess.run(
        ["git", "-C", str(worktree_path), "ls-files", "--others", "--exclude-standard"],
        capture_output=True, text=True, check=True,
    ).stdout.splitlines()
    rels = [line for line in (diffed + untracked) if line.strip()]
    return [normalize_path(worktree_path / rel) for rel in rels]


class MergeGate:
    def __init__(self, state_dir) -> None:
        self.state_dir = Path(state_dir)
        self.state_dir.mkdir(parents=True, exist_ok=True)

    def _lock_file(self, norm_path: str) -> Path:
        digest = hashlib.sha256(norm_path.encode("utf-8")).hexdigest()
        return self.state_dir / f"{digest}.lock"

    def _lock_owner(self, lock_file: Path) -> Optional[str]:
        try:
            payload = json.loads(lock_file.read_text(encoding="utf-8"))
            return payload.get("owner")
        except (OSError, ValueError):
            return None

    def claim(self, owner: str, paths: Iterable[str]) -> dict:
        claimed: List[str] = []
        try:
            for raw in paths:
                norm = normalize_path(raw)
                lock_file = self._lock_file(norm)
                try:
                    fd = os.open(str(lock_file), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                except FileExistsError:
                    holder = self._lock_owner(lock_file) or "unknown"
                    if holder == owner:
                        continue
                    raise MergeConflictError(
                        f"'{raw}' already claimed by '{holder}'") from None
                else:
                    with os.fdopen(fd, "w", encoding="utf-8") as fh:
                        json.dump({"owner": owner, "path": norm}, fh)
                    claimed.append(norm)
        except MergeConflictError as exc:
            for norm in claimed:
                self._lock_file(norm).unlink(missing_ok=True)
            return {
                "schema": SCHEMA, "action": "claim", "status": "rejected",
                "owner": owner, "reason": str(exc),
            }
        return {
            "schema": SCHEMA, "action": "claim", "status": "ok",
            "owner": owner, "claimed": claimed,
        }

    def release(self, owner: str, paths: Iterable[str]) -> dict:
        released: List[str] = []
        skipped: List[str] = []
        for raw in paths:
            norm = normalize_path(raw)
            lock_file = self._lock_file(norm)
            holder = self._lock_owner(lock_file)
            if holder != owner:
                skipped.append(norm)
                continue
            lock_file.unlink(missing_ok=True)
            released.append(norm)
        return {
            "schema": SCHEMA, "action": "release", "status": "ok",
            "owner": owner, "released": released, "skipped": skipped,
        }

    @contextmanager
    def claim_scope(self, owner: str, paths: Sequence[str]) -> Iterator[dict]:
        result = self.claim(owner, paths)
        if result["status"] != "ok":
            raise MergeConflictError(result["reason"])
        try:
            yield result
        finally:
            self.release(owner, paths)


def _read_json(path) -> dict:
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def _claims_from_manifest(manifest: dict, from_git: bool) -> Dict[str, List[str]]:
    if not from_git:
        return {owner: list(paths) for owner, paths in manifest.items()}
    resolved: Dict[str, List[str]] = {}
    for owner, spec in manifest.items():
        resolved[owner] = git_changed_paths(spec["worktree"], spec.get("base_ref", "HEAD"))
    return resolved


def main(argv: Optional[List[str]] = None) -> int:
    ap = argparse.ArgumentParser(
        prog="merge_gate.py",
        description="CADOS fleet single-writer merge gate: reject overlapping "
                    "filesets before a serialized merge.")
    sub = ap.add_subparsers(dest="command", required=True)

    check_p = sub.add_parser("check", help="pure disjointness check (no side effects)")
    check_p.add_argument("--manifest", required=True,
                         help='JSON {owner: [abs paths]}, or (with --from-git) '
                              '{owner: {"worktree": ..., "base_ref": ...}}')
    check_p.add_argument("--from-git", action="store_true",
                         help="resolve each owner's fileset via git diff/ls-files in its worktree")

    claim_p = sub.add_parser("claim", help="durable, TOCTOU-safe claim of one owner's fileset")
    claim_p.add_argument("--manifest", required=True, help='JSON {owner: [abs paths]}')
    claim_p.add_argument("--owner", required=True)
    claim_p.add_argument("--state-dir", required=True)

    release_p = sub.add_parser("release", help="release one owner's previously claimed fileset")
    release_p.add_argument("--manifest", required=True, help='JSON {owner: [abs paths]}')
    release_p.add_argument("--owner", required=True)
    release_p.add_argument("--state-dir", required=True)

    args = ap.parse_args(argv)

    if args.command == "check":
        manifest = _read_json(args.manifest)
        claims = _claims_from_manifest(manifest, from_git=args.from_git)
        result = check_disjoint(claims)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0 if result["status"] == "ok" else 1

    manifest = _read_json(args.manifest)
    claims = _claims_from_manifest(manifest, from_git=False)
    if args.owner not in claims:
        print(json.dumps({
            "schema": SCHEMA, "status": "error",
            "reason": f"owner '{args.owner}' not present in manifest",
        }, ensure_ascii=False, indent=2))
        return 1

    gate = MergeGate(args.state_dir)
    if args.command == "claim":
        result = gate.claim(args.owner, claims[args.owner])
    else:
        result = gate.release(args.owner, claims[args.owner])
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if result["status"] == "ok" else 1


if __name__ == "__main__":
    sys.exit(main())
