import json
import os
import sys
import time

argv = sys.argv[1:]
given = sys.stdin.buffer.read().decode("utf-8")
with open(os.environ["FAKE_LOG"], "a", encoding="utf-8") as log:
    log.write(json.dumps({"argv": argv, "stdin": given, "home": os.environ.get("AUTOCAD_MCP_HOME")}) + "\n")
time.sleep(float(os.environ.get("FAKE_SLEEP", "0")))
sys.stderr.write(os.environ.get("FAKE_ERRORS", ""))
sys.stdout.buffer.write(os.environ["FAKE_REPLY"].encode("utf-8"))
raise SystemExit(int(os.environ.get("FAKE_EXIT", "0")))
