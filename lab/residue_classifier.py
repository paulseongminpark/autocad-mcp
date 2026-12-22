#!/usr/bin/env python3
from __future__ import annotations

import argparse
import json
import os
import sys

SCHEMA = "autocad_mcp.residue_classifier.v1"


def read_json(path):
    with open(path, encoding="utf-8-sig") as fh:
        return json.load(fh)


def write_json(path, obj):
    parent = os.path.dirname(path)
    if parent:
        os.makedirs(parent, exist_ok=True)
    with open(path, "w", encoding="utf-8") as fh:
        json.dump(obj, fh, ensure_ascii=False, indent=2)


def kind_gaps(interior_diff):
    out = {}
    by_kind = (interior_diff or {}).get("by_kind_gap") or {}
    if not isinstance(by_kind, dict):
        return out
    for kind, counts in by_kind.items():
        if not isinstance(counts, dict):
            continue
        a = int(counts.get("a_count") or 0)
        b = int(counts.get("b_count") or 0)
        out[str(kind)] = {"a": a, "b": b, "gap": b - a}
    return out


def residue_kinds(interior_diff, *, min_abs_gap=1):
    return {
        kind for kind, g in kind_gaps(interior_diff).items()
        if abs(g["gap"]) >= min_abs_gap
    }


def _deferred_kinds(deferred):
    kinds = set()
    if isinstance(deferred, list):
        for rec in deferred:
            if isinstance(rec, dict) and rec.get("kind"):
                kinds.add(str(rec["kind"]))
    return kinds


def classify(target_diff, baseline_diff, *, target_deferred=None, min_abs_gap=1):
    base_kinds = residue_kinds(baseline_diff, min_abs_gap=min_abs_gap)
    tgt = kind_gaps(target_diff)
    deferred_kinds = _deferred_kinds(target_deferred)

    target_residue = []
    novel = []
    for kind in sorted(tgt):
        g = tgt[kind]
        if abs(g["gap"]) < min_abs_gap:
            continue
        klass = "known" if kind in base_kinds else "novel"
        row = {"kind": kind, "a_count": g["a"], "b_count": g["b"],
               "gap": g["gap"], "klass": klass}
        target_residue.append(row)
        if klass == "novel":
            novel.append(kind)

    dropped_kinds = [k for k, g in sorted(tgt.items())
                     if g["a"] > 0 and g["b"] == 0]
    undeferred_drops = [k for k in dropped_kinds if k not in deferred_kinds]
    deferred_ok = not undeferred_drops

    novel_found = bool(novel)
    if not deferred_ok:
        verdict = "SILENT_DROP"
    elif novel_found:
        verdict = "NOVEL_CLASS"
    else:
        verdict = "GENERALIZES"

    return {
        "schema": SCHEMA,
        "verdict": verdict,
        "novel_class_found": novel_found,
        "target_interior_diff0_fraction":
            ((target_diff or {}).get("totals") or {}).get("interior_diff0_fraction"),
        "baseline_interior_diff0_fraction":
            ((baseline_diff or {}).get("totals") or {}).get("interior_diff0_fraction"),
        "baseline_residue_kinds": sorted(base_kinds),
        "target_residue_kinds": target_residue,
        "novel_residue_kinds": sorted(novel),
        "deferred_integrity": {
            "dropped_kinds": dropped_kinds,
            "deferred_kinds": sorted(deferred_kinds),
            "undeferred_drops": sorted(undeferred_drops),
            "ok": deferred_ok,
        },
        "min_abs_gap": min_abs_gap,
    }


def _print_summary(report):
    print("residue_classifier verdict: %s (novel_class_found=%s)"
          % (report["verdict"], report["novel_class_found"]))
    print("  target diff0_fraction  : %s" % report["target_interior_diff0_fraction"])
    print("  baseline residue kinds : %s" % ", ".join(report["baseline_residue_kinds"]))
    for row in report["target_residue_kinds"]:
        flag = "  <<< NOVEL" if row["klass"] == "novel" else ""
        print("  %-16s a=%-6d b=%-6d gap=%+d  [%s]%s"
              % (row["kind"], row["a_count"], row["b_count"], row["gap"],
                 row["klass"], flag))
    di = report["deferred_integrity"]
    if not di["ok"]:
        print("  SILENT DROP (undeferred): %s" % ", ".join(di["undeferred_drops"]))


def main(argv=None):
    ap = argparse.ArgumentParser(description="Classify a roundtrip's residue-kind "
                                 "signature against a baseline drawing.")
    ap.add_argument("--target", required=True, help="target interior_diff.json")
    ap.add_argument("--baseline", required=True, help="baseline (1.dwg) interior_diff.json")
    ap.add_argument("--deferred", default=None, help="target deferred.json (out-of-class)")
    ap.add_argument("--out", default=None, help="output report JSON path")
    ap.add_argument("--min-abs-gap", type=int, default=1)
    args = ap.parse_args(argv)

    target_diff = read_json(args.target)
    baseline_diff = read_json(args.baseline)
    target_deferred = read_json(args.deferred) if args.deferred and os.path.exists(args.deferred) else None

    report = classify(target_diff, baseline_diff,
                      target_deferred=target_deferred, min_abs_gap=args.min_abs_gap)
    if args.out:
        write_json(args.out, report)
    _print_summary(report)
    return 0 if report["verdict"] == "GENERALIZES" else 2


if __name__ == "__main__":
    sys.exit(main())
