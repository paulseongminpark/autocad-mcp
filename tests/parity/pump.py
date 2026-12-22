import json, os, re, struct, subprocess, sys, time

import parity as P

HANDLES = {"line": "27A", "arc": "27F", "circle": "27D", "blockref": "2EE", "text": "289", "other": "280", "layer": "10", "absent": "FFFFF"}
SCREEN = ["live.inspect_selection", "live.highlight_handles", "live.clear_highlight", "live.zoom_to_handles", "live.render_view"]
failures = []


def check(name, ok, seen=None):
    print("ok  " if ok else "FAIL", name, "" if ok else json.dumps(seen, ensure_ascii=False)[:400])
    if not ok: failures.append(name)


class Pump:
    def __init__(self, engine, seconds=20, after=()):
        self.engine, self.name = engine, f"parity_pump_{engine}_{os.getpid()}_{time.time_ns()}"
        self.folder = os.path.join(P.OUT, "pump", self.name)
        os.makedirs(self.folder)
        prefix = "AUTOCAD_MCP" if engine == "cpp" else "AUTOCAD_MCP"
        load = [f'(arxload "{P.fwd(P.CPP)}/AutocadMcp.AcadNativeDbx.dbx")', f'(arxload "{P.fwd(P.CPP)}/AutocadMcp.AcadNative.crx")'] if engine == "cpp" else [f'(command "_.NETLOAD" "{P.fwd(P.CS)}")']
        lines = ['(setvar "FILEDIA" 0)', *load, "CADAGENT_STATUS", "CADAGENT_PUMP", *after, "QUIT", "Y", ""]
        open(os.path.join(self.folder, "run.scr"), "w", encoding="utf-16").write("\n".join(lines))
        env = {**os.environ, f"{prefix}_PUMP_PIPE": rf"\\.\pipe\{self.name}", f"{prefix}_PUMP_TIMEOUT": str(seconds)}
        self.log = open(os.path.join(self.folder, "log.txt"), "w+b")
        self.process = subprocess.Popen([P.ACAD, "/i", P.drawing("every_kind.dwg"), "/readonly", "/s", os.path.join(self.folder, "run.scr")], cwd=self.folder, stdin=subprocess.DEVNULL, stdout=self.log, stderr=subprocess.STDOUT, env=env)

    def connect(self):
        for _ in range(600):
            try:
                self.pipe = open(rf"\\.\pipe\{self.name}", "r+b", buffering=0)
                return self
            except OSError:
                time.sleep(0.1)
        raise TimeoutError(self.end())

    def raw(self, data):
        self.pipe.write(data)
        return self.pipe

    def read(self, size):
        out = b""
        while len(out) < size and (chunk := self.pipe.read(size - len(out))): out += chunk
        return out

    def line(self):
        out = b""
        while not out.endswith(b"\n") and (chunk := self.pipe.read(65536)): out += chunk
        return json.loads(out) if out else None

    def ask(self, op, **args):
        if self.engine == "cpp":
            body = json.dumps({"op": op, **args}, ensure_ascii=False).encode()
            self.raw(struct.pack("<I", len(body)) + body)
            size = self.read(4)
            return json.loads(self.read(struct.unpack("<I", size)[0]))
        return self.order(steps=[{"operation": op, "args": args}])["steps"][0]

    def order(self, **order):
        self.raw(json.dumps(order, ensure_ascii=False).encode() + b"\n")
        return self.line()

    def end(self):
        if hasattr(self, "pipe"): self.pipe.close()
        try: code = self.process.wait(60)
        except subprocess.TimeoutExpired:
            self.process.kill()
            code = "timeout"
        self.log.seek(0)
        log = self.log.read()
        self.log.close()
        return code, log.decode("utf-16-le", "replace") if log.count(b"\0") > len(log) // 4 else log.decode("utf-8", "replace")


def same(name, old, new):
    old = P.rename({k: v for k, v in old.items() if k not in ("schema", "op", "status")})
    d = [x for x in P.compare(old, new.get("result") or {}) if x[1] != "<none>"]
    check(name, new["status"] == "ok" and not d, d or new)


def answers():
    cpp, cs = Pump("cpp"), Pump("cs")
    cpp.connect(), cs.connect()
    both = lambda op, **args: (cpp.ask(op, **args), cs.ask(op, **args))
    same("echo", *both("live.echo", message="평면도 \"1\""))
    same("status", *both("live.status"))
    same("list_documents", *both("live.list_documents"))
    same("active_document", *both("live.active_document"))
    for kind in ("line", "arc", "circle", "blockref", "text", "other"): same(f"inspect {kind}", *both("live.inspect_entity", handle=HANDLES[kind]))
    for kind in ("layer", "absent"):
        old, new = both("live.inspect_entity", handle=HANDLES[kind])
        check(f"inspect {kind}: not found", (old["status"], new["error_code"]) == ("not_found", "ENTITY_NOT_FOUND"), (old, new))
    old, new = both("live.inspect_entity")
    check("inspect without a handle", (old["reason"], new["error_code"]) == ("missing handle", "MISSING_ARG"), (old, new))
    for op in SCREEN:
        old, new = cpp.ask(op, handles=["27A"]), cs.ask(op, **({"handles": ["27A"]} if "handle" in op or "highlight" in op else {}))
        check(f"{op}: needs a screen", (old["status"], new["error_code"]) == ("attended_only", "HOST_UNAVAILABLE"), (old, new))
    old, new = both("live.unknown")
    check("unknown operation", (old["status"], new["error_code"]) == ("not_implemented", "OPERATION_NOT_IMPLEMENTED"), (old, new))
    old = cpp.ask("live.stop")
    new = cs.order(stop=True)
    check("stop", old["status"] == new["status"] == "ok", (old, new))
    for engine, pump in (("cpp", cpp), ("cs", cs)):
        code, log = pump.end()
        check(f"{engine} leaves cleanly", code == 0 and not P.CRASH.search(log) and "CADAGENT_PUMP: stopped" in log, (code, log[-600:]))
    status = json.loads(re.search(r"CADAGENT_STATUS: (\{.*\})", log)[1])
    check("cs prints its status", (status["pipe_name"], status["timeout_ms"], status["serving"], status["host_mode"]) == (rf"\\.\pipe\{cs.name}", 20000, False, "coreconsole"), status)


def refusals():
    pump = Pump("cs").connect()
    before = pump.ask("live.status")
    refused = lambda a: a["status"] == "error" and (a.get("error_code") or a["steps"][0]["error_code"]) == "READ_ONLY_PUMP"
    a = pump.order(steps=[{"operation": "write.entity.line", "args": {"start": [0, 0, 0], "end": [1, 1, 0]}}])
    check("refuses an operation that writes", refused(a), a)
    for name, order in (("drawing", {"drawing": "C:/x.dwg"}), ("save_as", {"save_as": "C:/x.dwg"}), ("answer", {"steps": [{"operation": "live.status", "answer": "C:/x.json"}]})):
        a = pump.order(**{"steps": [{"operation": "live.status"}], **order})
        check(f"refuses {name}", refused(a), a)
    a = pump.order(steps=[{"operation": "live.status"}])
    check("nothing was written", a["steps"][0]["result"] == before["result"], a)
    pump.raw(b"not json\n")
    a = pump.line()
    check("answers a broken request", a["status"] == "error" and a["error_code"] == "JsonException", a)
    pump.raw(b'{"steps":[{"operation":"live.echo","args":{"message":"1"}}]}\n{"steps":[{"operation":"live.echo","args":{"message":"2"}}]}\n')
    seen = pump.line()["steps"][0]["result"]["echo"]
    seen += pump.line()["steps"][0]["result"]["echo"]
    check("answers two requests sent at once", seen == "12", seen)
    a = pump.ask("inspect.entity.grips", handle="27B")
    check("answers any reading operation", a["status"] == "ok" and a["result"]["grip_count"] == 3, a)
    code, log = pump.end()
    check("ends when the client leaves", code == 0 and "CADAGENT_PUMP: stopped" in log, (code, log[-600:]))


def limits():
    big = {"cpp": struct.pack("<I", 2 << 20), "cs": b"x" * (2 << 20)}
    for engine in big:
        idle, silent, long = Pump(engine, 3), Pump(engine, 3), Pump(engine)
        silent.connect(), long.connect()
        silent.process.wait(60)
        try: long.raw(big[engine])
        except OSError: pass
        try: left = long.pipe.read(1)
        except OSError: left = b""
        check(f"{engine} hangs up on a request over 1 MiB", left == b"", repr(left))
        for name, pump in (("nobody connects", idle), ("the client is silent", silent), ("the request is too long", long)):
            code, log = pump.end()
            check(f"{engine} ends when {name}", code == 0 and not P.CRASH.search(log), (code, log[-600:]))


if __name__ == "__main__":
    for part in (answers, refusals, limits): part()
    print(f"{len(failures)} failed")
    sys.exit(bool(failures))
