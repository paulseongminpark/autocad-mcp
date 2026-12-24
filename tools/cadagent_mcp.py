#!/usr/bin/env python3
import json
import os
import subprocess
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

import autocad_mcp_exe as exe

TOOL_COUNT = 20


def serve():
    def with_streams(command):
        return subprocess.run([*command, "serve"], stdin=sys.stdin, stdout=sys.stdout, stderr=sys.stderr, env=exe.environment()).returncode

    try:
        return with_streams(exe.lasting_command())
    except OSError:
        return with_streams(exe.command())


def send(server, message):
    server.stdin.write(json.dumps({"jsonrpc": "2.0", **message}) + "\n")
    server.stdin.flush()


def ask(server, number, method, params):
    send(server, {"id": number, "method": method, "params": params})
    while line := server.stdout.readline():
        message = json.loads(line)
        if message.get("id") == number:
            return message["result"]
    raise RuntimeError(f"the server closed before answering {method}")


def selftest():
    with subprocess.Popen([*exe.command(), "serve"], stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                          encoding="utf-8", env=exe.environment()) as server:
        hello = ask(server, 1, "initialize", {"protocolVersion": "2025-06-18", "capabilities": {},
                                              "clientInfo": {"name": "selftest", "version": "1"}})
        send(server, {"method": "notifications/initialized"})
        tools = ask(server, 2, "tools/list", {})["tools"]
        checks = {name: ask(server, number, "tools/call", {"name": name, "arguments": {}})
                  for number, name in enumerate(("cad.status", "cad.registry_status"), 3)}
        server.stdin.close()
    manifest = {"server": hello["serverInfo"]["name"], "version": hello["serverInfo"]["version"],
                "transport": "mcp-sdk", "protocol": hello["protocolVersion"], "tools": tools}
    words = {name: "err" if answer.get("isError") else answer["structuredContent"]["result"]["status"]
             for name, answer in checks.items()}
    good = len(tools) == TOOL_COUNT and "err" not in words.values()
    report = (json.dumps(manifest, ensure_ascii=False, indent=2) + "\n"
              + f"{'SELFTEST_OK' if good else 'SELFTEST_FAIL'} | tools={len(tools)} transport=mcp-sdk\n"
              + f"  per_tool: {json.dumps(words)}\n")
    sys.stdout.buffer.write(report.encode("utf-8"))
    return 0 if good else 1


if __name__ == "__main__":
    raise SystemExit(serve() if "--serve" in sys.argv[1:] else selftest())
