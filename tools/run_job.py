import hashlib
import json
import os
import sys


def _unique(pairs):
    document = dict(pairs)
    if len(document) != len(pairs):
        raise ValueError("duplicate JSON object key")
    return document


def _refuse(constant):
    raise ValueError(f"non-finite JSON number: {constant}")


def _capture_native_result_document(reported_path):
    if not isinstance(reported_path, str) or not os.path.isabs(reported_path):
        return None
    path = os.path.abspath(reported_path)
    try:
        with open(path, "rb") as file:
            content = file.read()
        document = json.loads(content.decode("utf-8-sig"), object_pairs_hook=_unique, parse_constant=_refuse)
    except (OSError, ValueError):
        return None
    if not isinstance(document, dict):
        return None
    return document, path, hashlib.sha256(content).hexdigest()


if __name__ == "__main__":
    sys.exit("run_job.py is only a library; use: autocad-mcp router -Action run -Intent dwg -InputPath <copy.dwg>")
