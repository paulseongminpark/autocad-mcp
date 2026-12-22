import argparse, json, math, os, re, shutil, subprocess, sys, time, uuid
from concurrent.futures import ThreadPoolExecutor

import parity

HOME = os.path.join(parity.HOME, "followers")
SETTINGS = ['(setvar "REPORTERROR" 0)', '(setvar "FILEDIA" 0)', '(setvar "CMDECHO" 0)']
TRANSFORM = "modify.entity.transform"
move = lambda handle, x, y: [(TRANSFORM, {"handle": handle, "translate": [x, y, 0]})]
turn = lambda handle, angle, x, y: [(TRANSFORM, {"handle": handle, "rotate": angle, "pivot": [x, y, 0]})]
grow = lambda handle, scale, x, y: [(TRANSFORM, {"handle": handle, "scale": scale, "pivot": [x, y, 0]})]
CASES = {
    "associations_seed.dwg": {
        "constrained_move": move("279", 0, 5), "constrained_turn": turn("27A", .5, 10, 0), "dimension_move": move("27B", 3, 4),
        "dimension_scale": grow("27B", 2, 30, 0), "radius_scale": grow("27C", 2, 50, 0), "hatch_polyline": move("27D", 0, 20),
        "hatch_circle": grow("27E", 1.5, 80, 4), "path_turn": turn("280", .5, 30, 30), "path_scale": grow("280", 2, 30, 30),
        "center_mark_move": move("282", 5, 5), "center_mark_scale": grow("282", 2, 80, 30), "array_move": move("2DC", 1, 2)},
    "followers_seed.dwg": {
        "hatch_opened": move("279", 0, -2), "hatch_slid": move("279", 3, 0), "island_inner": move("286", 2, 1), "island_outer": grow("285", 1.2, 30, 7),
        "island_across": move("286", 12, 0), "island_away": move("286", 40, 0), "solid_turn": turn("28E", .4, 55, 4), "ellipse_turn": turn("290", .5, 80, 5),
        "angular": turn("292", .3, 0, 30), "intersection": turn("2B0", .2, 20, 30), "intersection_gone": move("2B0", 0, 40), "arc_length": grow("2CD", 1.5, 50, 35),
        "ordinate": move("2EC", 1, 2), "insert": move("305", 1, 2), "mleader": move("306", 1, 2), "leader_text": move("328", 1, 2), "leader_line": move("326", 1, 2),
        "shared_line": move("32B", 2, 3), "dimension_and_hatch": turn("364", .3, 25, 64), "island_text": move("380", 2, 1), "text_outer": grow("381", 1.1, 50, 65),
        "viewport_clip": move("3C1", -1, .5), "two_steps": move("364", 5, 0) + turn("364", .3, 30, 64)}}

LOOK = """(defun near (v) (if (listp v) (mapcar 'near v) (if (= (type v) 'REAL) (rtos v 2 4) v)))
(defun tell (e pad / d)
 (setq d (entget e))
 (princ (strcat "\\nSEEN " pad (vl-prin1-to-string (mapcar '(lambda (p) (cons (car p) (near (cdr p)))) (vl-remove-if-not '(lambda (p) (member (car p) '(0 1 8 10 11 12 13 14 15 16 40 41 42 50 51 52 53 70 71 91 97))) d)))))
 (if (and (member (cdr (assoc 0 d)) '("INSERT" "DIMENSION")) (assoc 2 d)) (walk (cdr (assoc -2 (tblsearch "BLOCK" (cdr (assoc 2 d))))) (strcat pad " "))))
(defun walk (e pad) (while e (tell e pad) (setq e (entnext e))))
(setq e (entnext))
(while e (tell e (cdr (assoc 5 (entget e)))) (setq e (entnext e)))
"""


def folder(*names):
    path = os.path.join(HOME, *names)
    shutil.rmtree(path, ignore_errors=True)
    os.makedirs(path)
    return path


def in_document(seed, name, steps):
    here = folder("document", name)
    case = {"id": name, "cpp": parity.CPP, "steps": [{"op": op, "args": args} for op, args in steps]}
    saved = os.path.join(here, "saved.dwg")
    lines = [line for line in parity.script("cpp", case, here).split("\n") if line != "PARITY_WATCH"]
    lines[lines.index("PARITY_DUMP")] = f'(command "_.SAVEAS" "2018" "{parity.fwd(saved)}")'
    parity.console(parity.drawing(seed), here, "\n".join(lines))
    return saved


def connect(pipe, seconds=60):
    until = time.time() + seconds
    while True:
        try: return open(rf"\\.\pipe\{pipe}", "r+b", buffering=0)
        except OSError:
            if time.time() > until: raise
            time.sleep(.1)


def ask(line, order):
    line.write((json.dumps(order) + "\n").encode())
    answer = b""
    while not answer.endswith(b"\n"): answer += line.read(1 << 20)
    return json.loads(answer)


def beside_document(cases):
    here = folder("beside")
    pipe = "followers_" + uuid.uuid4().hex
    orders = [{"drawing": parity.drawing(seed), "steps": [{"operation": op, "args": args} for op, args in steps], "save_as": os.path.join(here, name + ".dwg")} for seed, name, steps in cases]
    script = os.path.join(here, "run.scr")
    open(script, "w", encoding="utf-16").write("\n".join(SETTINGS + [f'(command "_.NETLOAD" "{parity.fwd(parity.CS)}")', "AUTOCAD_MCP_SERVE", "QUIT", "Y", ""]))
    with parity.seat(), open(os.path.join(here, "console.txt"), "wb") as log:
        console = subprocess.Popen([parity.ACAD, "/s", script], cwd=here, stdin=subprocess.DEVNULL, stdout=log, stderr=log, env={**os.environ, "AUTOCAD_MCP_PIPE": pipe, "AUTOCAD_MCP_IDLE": "60"})
        try:
            with connect(pipe) as line: answers = [ask(line, order) for order in orders + [{"stop": True}]]
            console.wait(60)
        finally: console.kill()
    return [(order["save_as"], answer) for order, answer in zip(orders, answers)]


def seen(path, *names):
    here = folder(*names)
    script = os.path.join(here, "look.lsp")
    open(script, "w").write(LOOK)
    _, log = parity.console(path, here, "\n".join(SETTINGS + [f'(load "{parity.fwd(script)}")', "QUIT", "Y", ""]))[:2]
    return [line[5:] for line in log.replace("\r", "").split("\n") if line.startswith("SEEN ")]


def shape(line):
    if '"HATCH"' not in line: return line
    corners = {tuple(map(float, p)) for p in re.findall(r'\(10 "([-\d.]+)" "([-\d.]+)"', line)}
    for x, y, r, start, end in re.findall(r'\(10 "([-\d.]+)" "([-\d.]+)"[^()]*\) \(40 \. "([\d.]+)"\) \(50 \. "([\d.]+)"\) \(51 \. "([\d.]+)"\)', line):
        if abs(float(end) - float(start) - 2 * math.pi) > .001: continue
        corners = corners - {(float(x), float(y))} | {(float(x) - float(r), float(y)), (float(x) + float(r), float(y))}
    return " ".join([line[:line.index("(")], *re.findall(r'\((?:71|91|97) \. \d+\)', line), *re.findall(r'\(11 [^()]*\) \(40 [^()]*\)', line), str(sorted(corners))])


def main():
    only = argparse.ArgumentParser()
    only.add_argument("--only", default="")
    wanted = only.parse_args().only
    cases = [(seed, name, steps) for seed, named in CASES.items() for name, steps in named.items() if re.search(wanted, name)]
    beside = beside_document(cases)
    with ThreadPoolExecutor(6) as pool:
        document = list(pool.map(lambda c: in_document(*c), cases))
        expected = list(pool.map(lambda c: seen(c[1], "look", "document", c[0][1]), zip(cases, document)))
        found = list(pool.map(lambda c: seen(c[1][0], "look", "beside", c[0][1]) if c[1][1]["status"] == "ok" else [json.dumps(c[1][1])], zip(cases, beside)))
    failed = 0
    for (_, name, _), a, b in zip(cases, expected, found):
        apart = [(x, y) for x, y in zip(a, b) if x != y and shape(x) != shape(y)]
        if a and len(a) == len(b) and not apart: continue
        failed += 1
        print("DIFF", name, len(a), len(b))
        for x, y in apart[:3]: print("  document", x[:300]); print("  beside  ", y[:300])
    print(f"same {len(cases) - failed}  different {failed}  of {len(cases)}")
    return failed > 0


if __name__ == "__main__":
    sys.exit(main())
