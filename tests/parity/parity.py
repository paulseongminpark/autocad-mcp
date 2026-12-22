import argparse, contextlib, glob, hashlib, json, msvcrt, os, random, re, subprocess, sys, threading, time
from concurrent.futures import ThreadPoolExecutor

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
LAB = os.environ.get("PARITY_LAB", r"D:\00_scratch\20261222_autocad-mcp-redesign")
OUT = os.path.join(LAB, "out", "parity")
HOME = os.path.join(OUT, "of", os.path.basename(REPO))
ACAD = r"C:\Program Files\Autodesk\AutoCAD 2027\accoreconsole.exe"
DUMP = os.path.join(LAB, "measure", "parity", "Dump", "bin", "Parity.Dump.dll")
SIDE = os.path.join(LAB, "measure", "parity", "Dump", "bin-side", "Parity.Dump.dll")
CPP = os.path.join(LAB, "wt", "prebuilt", "2027")
CPP_OF = {"membership": os.path.join(LAB, "work", "host", "membership", "lab", "wt", "prebuilt", "2027")}
CS = os.path.join(REPO, "src", "AutocadMcp.Engine", "bin", "AutocadMcp.Engine.dll")
DWG = {"enriched": "enriched_seed_20260716.dwg", "blank": "blank_seed.dwg", "native": "native_sample.dwg", "array": "assoc_array_seed.dwg"}
INTERNAL = re.compile(r"(live|inspect)\.selection\.monitor\.|\.deep_native\.|^e2\.")
RENAME = [("ARIADNE", "AUTOCAD_MCP"), ("Ariadne", "AutocadMcp"), ("ariadne", "autocad_mcp")]
SEATS = 14
LOT = 60
CRASH = re.compile(r"Access Violation|치명적 오류|FATAL ERROR")
fwd = lambda p: p.replace("\\", "/")


def cases(names, ops):
    found = []
    for path in sorted(glob.glob(os.path.join(HERE, "cases", "*.json"))):
        family = os.path.splitext(os.path.basename(path))[0]
        if names and family not in names:
            continue
        for i, c in enumerate(json.load(open(path, encoding="utf-8"))):
            steps = c.get("steps") or [{"op": c["op"], "args": c.get("args", {})}]
            if c.get("host", "console") != "console": continue
            if ops and not any(re.fullmatch(o, s["op"]) for o in ops for s in steps):
                continue
            label = f"{steps[-1]['op']}.{c.get('name', i)}"
            found.append({"id": f"{family}.{label}", "dwg": c.get("dwg", "enriched"), "cpp": CPP_OF.get(family, CPP), "steps": steps, "differs": c.get("differs", [])})
    assert len({c["id"] for c in found}) == len(found), "case names must be unique"
    return found


def read(path):
    if not os.path.exists(path) or not os.path.getsize(path):
        return None
    text = open(path, encoding="utf-8", errors="replace").read()
    try:
        return json.loads(text)
    except ValueError as e:
        return {"unparseable": str(e), "near": text[max(0, getattr(e, "pos", 0) - 80):getattr(e, "pos", 0) + 80]}


def job(case, folder, i, step):
    path = os.path.join(folder, f"{i}.job.json")
    text = json.dumps({"operation": step["op"], "args": step.get("args", {})}, ensure_ascii=False)
    open(path, "w", encoding="utf-8").write(text.replace("$FIXTURES", fwd(os.path.join(REPO, "tests", "fixtures"))).replace("$OUT", fwd(folder)))
    return fwd(path)


def cpp_command(case):
    return "ARIADNE_NATIVE_JOB_MAILBOX" if any(INTERNAL.search(step["op"]) for step in case["steps"]) else "ARIADNE_NATIVE_JOB"


def script(engine, case, folder):
    lines = ['(setvar "REPORTERROR" 0)', '(setvar "FILEDIA" 0)', '(setvar "CMDECHO" 0)', f'(command "_.NETLOAD" "{fwd(DUMP)}")']
    prefix, command = ("ARIADNE_CAD", cpp_command(case)) if engine == "cpp" else ("AUTOCAD_MCP", "AUTOCAD_MCP_JOB")
    if engine == "cpp":
        lines += [f'(arxload "{fwd(case["cpp"])}/Ariadne.AcadNativeDbx.dbx")', f'(arxload "{fwd(case["cpp"])}/Ariadne.AcadNative.crx")']
    else:
        lines += [f'(command "_.NETLOAD" "{fwd(CS)}")']
    lines.append("PARITY_WATCH")
    for i, step in enumerate(case["steps"]):
        result = fwd(os.path.join(folder, f"{i}.result.json"))
        lines += [f'(setq {prefix}_JOB_IN "{job(case, folder, i, step)}")', f'(setq {prefix}_JOB_OUT "{result}")', f'(setq {prefix}_JOB_HOST_MODE "coreconsole")', command]
    return "\n".join(lines + ["PARITY_DUMP", "QUIT", "Y", ""])


@contextlib.contextmanager
def seat():
    folder = os.path.join(OUT, "seats")
    os.makedirs(folder, exist_ok=True)
    while True:
        for i in random.sample(range(SEATS), SEATS):
            f = open(os.path.join(folder, str(i)), "a+b")
            try:
                f.seek(0)
                msvcrt.locking(f.fileno(), msvcrt.LK_NBLCK, 1)
            except OSError:
                f.close()
                continue
            try:
                yield
            finally:
                f.close()
            return
        time.sleep(0.05)


def fresh(engine, case):
    folder = os.path.join(HOME, engine, case["id"])
    os.makedirs(folder, exist_ok=True)
    for old in glob.glob(os.path.join(folder, "*.json")):
        os.remove(old)
    return folder


def console(dwg, folder, lines, **env):
    scr = os.path.join(folder, "run.scr")
    open(scr, "w", encoding="utf-16").write(lines)
    with seat():
        began = time.perf_counter()
        try:
            p = subprocess.run([ACAD, "/i", dwg, "/readonly", "/s", scr], cwd=folder, stdin=subprocess.DEVNULL, capture_output=True, timeout=150, env={**os.environ, **env})
            code, log = p.returncode & 0xFFFFFFFF, p.stdout
        except subprocess.TimeoutExpired as e:
            code, log = "timeout", e.stdout or b""
    return code, log.decode("utf-16-le", "replace") if log.count(b"\0") > len(log) // 4 else log.decode("utf-8", "replace"), round(time.perf_counter() - began, 2)


def drawing(name):
    return os.path.join(REPO, "tests", "fixtures", DWG.get(name, name))


def run(engine, case):
    folder = fresh(engine, case)
    code, log, seconds = console(drawing(case["dwg"]), folder, script(engine, case, folder), PARITY_OUT=os.path.join(folder, "dump.json"), PARITY_FILES=folder)
    results = [read(os.path.join(folder, f"{i}.result.json")) for i in range(len(case["steps"]))]
    answer = {"exit": code, "crash": bool(CRASH.search(log)), "seconds": seconds, "results": results, "dump": read(os.path.join(folder, "dump.json"))}
    if any(r is None for r in results) or answer["dump"] is None:
        answer["log"] = log[-2500:]
    return answer


seeding = threading.Lock()


def document_seed(name):
    with seeding: return seeded(name)


def seeded(name):
    known = os.path.join(OUT, "seeds", hashlib.sha256(open(drawing(name), "rb").read()).hexdigest()[:16] + ".txt")
    if not os.path.exists(known):
        path = os.path.join(HOME, "seeds", os.path.basename(name))
        os.makedirs(path, exist_ok=True)
        os.makedirs(os.path.dirname(known), exist_ok=True)
        console(drawing(name), path, "\n".join(['(setvar "FILEDIA" 0)', f'(command "_.NETLOAD" "{fwd(SIDE)}")', "PARITY_WATCH", "PARITY_DUMP", "QUIT", "Y", ""]), PARITY_OUT=os.path.join(path, "dump.json"))
        made = f"{known}.{os.getpid()}.tmp"
        open(made, "w").write(read(os.path.join(path, "dump.json"))["seed"])
        os.replace(made, known)
    return open(known).read()


def together(todo):
    folders = [fresh("side", c) for c in todo]
    for c, folder in zip(todo, folders):
        for i, step in enumerate(c["steps"]): job(c, folder, i, step)
    listed = os.path.join(HOME, "many", hashlib.sha256("".join(folders).encode()).hexdigest()[:12])
    os.makedirs(listed, exist_ok=True)
    open(os.path.join(listed, "list.txt"), "w", encoding="utf-8").write("\n".join(f"{folder}|{drawing(c['dwg'])}|{document_seed(c['dwg'])}" for c, folder in zip(todo, folders)))
    lines = ['(setvar "REPORTERROR" 0)', '(setvar "FILEDIA" 0)', '(setvar "CMDECHO" 0)', f'(command "_.NETLOAD" "{fwd(SIDE)}")', f'(command "_.NETLOAD" "{fwd(CS)}")', "PARITY_MANY", "QUIT", "Y", ""]
    code, log, seconds = console(drawing("blank"), listed, "\n".join(lines), PARITY_LIST=os.path.join(listed, "list.txt"))
    out = []
    for c, folder in zip(todo, folders):
        dump, results = read(os.path.join(folder, "dump.json")), [read(os.path.join(folder, f"{i}.result.json")) for i in range(len(c["steps"]))]
        out.append({"exit": code, "crash": bool(CRASH.search(log)), "seconds": seconds, "results": results, "dump": dump, "side": True})
    return out


def content(name):
    return "" if name in DWG else hashlib.sha256(open(drawing(name), "rb").read()).hexdigest()


def stamp(case):
    crx = os.path.join(case["cpp"], "Ariadne.AcadNative.crx")
    return hashlib.sha256((json.dumps({"dwg": case["dwg"], "steps": case["steps"]}, sort_keys=True, ensure_ascii=False) + content(case["dwg"]) + str(os.path.getsize(crx)) + case["cpp"].removeprefix(CPP) + DUMP + cpp_command(case).removeprefix("ARIADNE_NATIVE_JOB")).encode()).hexdigest()[:16]


def sound(answer):
    return answer["exit"] == 0 and not answer["crash"] and answer["dump"] is not None and None not in answer["results"]


def recorded(case, name, again=False):
    path = os.path.join(OUT, name, case["id"] + ".answer.json")
    if not again and os.path.exists(path):
        old = json.load(open(path, encoding="utf-8"))
        if old["stamp"] == stamp(case) and (sound(old) or old.get("twice")):
            return old
    answer = run("cpp", case)
    if not sound(answer):
        answer = {**run("cpp", case), "twice": True}
    answer["stamp"] = stamp(case)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    made = f"{path}.{os.getpid()}.tmp"
    with open(made, "w", encoding="utf-8") as f: json.dump(answer, f, ensure_ascii=False)
    os.replace(made, path)
    return answer


def baseline(case, again=False):
    return recorded(case, "cpp", again)


RANDOM = re.compile(r"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}|\d{4}-\d\d-\d\d[T ]\d\d:\d\d")


def noise(case, old, found):
    if not any(isinstance(v, str) and RANDOM.search(v) for _, p, q in found for v in (p, q)): return set()
    return {at for at, _, _ in differences(old, recorded(case, "cpp2"))}


CHECKOUT = re.compile(r"[A-Za-z]:[\\/][^\"|]*?[\\/](?=tests[\\/]fixtures[\\/])")


def rename(value):
    if isinstance(value, str):
        for old, new in RENAME:
            value = value.replace(old, new)
        return CHECKOUT.sub("<checkout>/", value)
    if isinstance(value, list):
        return [rename(v) for v in value]
    if isinstance(value, dict):
        return {rename(k): rename(v) for k, v in value.items()}
    return value


SAME_CODE = {"INVALID_ARGUMENT", "MISSING_ARG"}


def compare(a, b, at=""):
    if isinstance(a, dict) and isinstance(b, dict):
        out = []
        for k in list(a) + [k for k in b if k not in a]:
            if k not in b: out.append((f"{at}.{k}", a[k], "<none>"))
            elif k not in a: out.append((f"{at}.{k}", "<none>", b[k]))
            else: out += compare(a[k], b[k], f"{at}.{k}")
        return out
    if isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b): return [(at + ".length", len(a), len(b))] + [d for i, (x, y) in enumerate(zip(a, b)) for d in compare(x, y, f"{at}[{i}]")][:3]
        return [d for i, (x, y) in enumerate(zip(a, b)) for d in compare(x, y, f"{at}[{i}]")]
    if at.endswith(".error_code") and {a, b} <= SAME_CODE: return []
    if isinstance(a, bool) or isinstance(b, bool) or not (isinstance(a, (int, float)) and isinstance(b, (int, float))):
        return [] if a == b else [(at, a, b)]
    return [] if a == b or abs(a - b) <= 1e-11 * max(abs(a), abs(b)) else [(at, a, b)]


def state(dump):
    objects = {h: {k: v for k, v in o.items() if k != "how"} if isinstance(o, dict) else o for h, o in (dump or {}).get("objects", {}).items() if not (isinstance(o, dict) and o["class"] == "AcDbFontTableRecord")}
    return rename({"header": (dump or {}).get("header", {}), "objects": objects})


def differences(old, new):
    out = []
    if new["exit"] != 0 or new["crash"]: out.append(("process", (old["exit"], old["crash"]), (new["exit"], new["crash"])))
    for i, (a, b) in enumerate(zip(old["results"], new["results"])):
        strip = lambda r: {k: v for k, v in rename(r).items() if k not in ("schema", "engine", "error")} if isinstance(r, dict) else r
        out += [d for d in compare(strip(a), strip(b), f"step{i}") if d[1] != "<none>"]
    failed = all(isinstance(r, dict) and r.get("status") == "error" for r in old["results"])
    a, b = state(old["dump"]), state(new["dump"])
    if failed and (new.get("side") or not b["objects"] and not b["header"]): return out
    return out + [d for d in compare(a, b, "drawing") if not (new.get("side") and re.match(r"drawing\.header\.Ext(min|max)$", d[0]))]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("action", choices=["cpp", "check", "steady", "list"])
    ap.add_argument("--family", action="append", default=[])
    ap.add_argument("--op", action="append", default=[], help="regular expression of an operation id")
    ap.add_argument("--jobs", type=int, default=6)
    ap.add_argument("--show", type=int, default=6)
    ap.add_argument("--again", action="store_true")
    ap.add_argument("--document", action="store_true", help="open every drawing as a document, one console per case")
    a = ap.parse_args()
    todo = cases(a.family, a.op)
    if a.action == "check": subprocess.run(["dotnet", "build", os.path.join(REPO, "src", "AutocadMcp.Engine.Ui"), "-c", "Release", "-v", "q", "-nologo"], check=True)
    began = time.perf_counter()
    pool = ThreadPoolExecutor(a.jobs)
    if a.action == "list":
        for c in todo: print(c["id"], json.dumps(c["steps"], ensure_ascii=False)[:200])
        return 0
    old = list(pool.map(lambda c: baseline(c, a.again), todo))
    if a.action == "cpp":
        for c, r in zip(todo, old):
            s = r["results"][-1] or {}
            print(f"{c['id']}\t{r['exit']}\t{'CRASH' if r['crash'] else ''}\t{s.get('status')}\t{s.get('error_code', '')}\t{len((r['dump'] or {}).get('objects', {}))}\t{r['seconds']}")
        print(f"{len(todo)} cases {time.perf_counter() - began:.0f} s", file=sys.stderr)
        return 0
    alone = todo
    done = {}
    if a.action == "check" and not a.document:
        count = max(min(a.jobs, len(todo)), -(-len(todo) // LOT))
        lots = [todo[i::count] for i in range(count)]
        done = {c["id"]: r for lot, rs in zip(lots, pool.map(together, lots)) for c, r in zip(lot, rs)}
        lost = [c for c in todo if done[c["id"]]["crash"] or None in done[c["id"]]["results"]]
        done.update(zip([c["id"] for c in lost], pool.map(lambda c: together([c])[0], lost)))
        alone = [c for c in todo if any((r or {}).get("error_code") == "DOCUMENT_REQUIRED" for r in done[c["id"]]["results"])]
    done.update(zip([c["id"] for c in alone], pool.map(lambda c: recorded(c, "cpp2", a.again) if a.action == "steady" else run("cs", c), alone)))
    new = [done[c["id"]] for c in todo]
    os.makedirs(os.path.join(HOME, a.action), exist_ok=True)
    bad, explained = 0, 0
    for c, x, y in zip(todo, old, new):
        found = differences(x, y)
        varies = noise(c, x, found)
        found = [f for f in found if f[0] not in varies]
        d = [f for f in found if not any(re.fullmatch(k["at"], f[0]) for k in c["differs"])]
        explained += len(found) > 0 and not d
        json.dump({"answer": y, "differences": d}, open(os.path.join(HOME, a.action, c["id"] + ".answer.json"), "w", encoding="utf-8"), ensure_ascii=False)
        bad += bool(d)
        if d:
            print(f"DIFF {c['id']} ({len(d)})")
            for at, p, q in d[:a.show]: print(f"   {at}\n     cpp {json.dumps(p, ensure_ascii=False)[:260]}\n     cs  {json.dumps(q, ensure_ascii=False)[:260]}")
    print(f"same {len(todo) - bad - explained}  explained {explained}  different {bad}  of {len(todo)}  {time.perf_counter() - began:.0f} s")
    needs = sorted({c["steps"][-1]["op"] for c in alone})
    if a.action == "check" and not a.document and needs: print(f"needs the drawing open as a document: {', '.join(needs)}")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
