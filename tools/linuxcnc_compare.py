#!/usr/bin/env python3
"""The moves of CutSight against those of LinuxCNC's own interpreter: a check from outside for its control.

    tools/linuxcnc_compare.py --rs274 path/to/linuxcnc/bin/rs274 program.ngc [...]

rs274 is LinuxCNC's interpreter without a machine. Build it in a clone of github.com/LinuxCNC/linuxcnc, outside this
repository: `cd src && ./autogen.sh && ./configure --with-realtime=uspace --disable-gui && make ../bin/rs274`.
Its programs and their results are under its own license and stay out of this repository.

Compared are the ends of all moves of the tool centre, centres, directions and turns of arcs, and feeds. With
--control haas or fanuc CutSight reads the program as that control: for codes that mean the same there, also with a rotary table on
A, whose moves are compared as the machine makes them. tools/linuxcnc_random.py makes programs for all of this. Known to be
different and left out: the height before the first Z, the way up that CutSight draws at a tool change, and moves of no length.
The exit code is 1 when a program differs.
"""
import argparse
import json
import math
import os
import re
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
PLANE = {"XY": (0, 1, 2), "YZ": (1, 2, 0), "XZ": (2, 0, 1), "ZX": (2, 0, 1)}  # first and second axis, and the one across

# Its page on G-codes gives 0.254 mm for the pecks, that on the INI file 1 mm: CutSight has the first.
# It takes the number in the units of the program.
SETTINGS = "[RS274NGC]\nG73_PECK_CLEARANCE = {0}\nG83_PECK_CLEARANCE = {0}\n"


def linuxcnc(rs274, program):
    """[(motion, end, centre in the plane, turns begun, feed)] in mm, and the errors."""
    env = dict(os.environ, LD_LIBRARY_PATH=str(Path(rs274).resolve().parent.parent / "lib"))
    with tempfile.NamedTemporaryFile("w", suffix=".ini") as ini:
        ini.write(SETTINGS.format(0.01 if re.search(r"^[^(;]*G\s*20(?![\d.])", program.read_text(errors="replace"), re.I | re.M) else 0.254))
        ini.flush()
        table = program.with_name("test.tbl")
        tools = ["-t", table.name] if table.exists() else []
        run = subprocess.run([Path(rs274).resolve(), *tools, "-i", ini.name, "-g", program.name],
                             cwd=program.parent, env=env, capture_output=True, text=True, errors="replace", timeout=60)
    unit, plane, feed, perminute = 1.0, "XY", 0.0, True
    g5x, g92, turn, first = [0.0] * 3, [0.0] * 3, 0.0, None
    moves = []

    def place(p):
        """Program units and coordinates to those of G54, mm, and the angle of A."""
        x, y, z = (p[i] * unit + g92[i] for i in range(3))
        c, s = math.cos(math.radians(turn)), math.sin(math.radians(turn))
        return (x * c - y * s + g5x[0], x * s + y * c + g5x[1], z + g5x[2], p[3] if len(p) > 3 else 0.0)

    for line in run.stdout.splitlines():
        m = re.match(r"\s*\d+\s+N[\d.]*\s*(\w+)\((.*)\)\s*$", line)
        if not m:
            continue
        name, text = m.groups()
        v = [float(n) for n in re.findall(r"-?\d+\.?\d*", text)] if "CANON" not in text and name not in ("COMMENT", "MESSAGE") else []
        if name == "USE_LENGTH_UNITS":
            unit = 25.4 if "INCHES" in text else 1.0
        elif name == "SELECT_PLANE":
            plane = text.rsplit("_", 1)[1]
        elif name == "SET_G5X_OFFSET":
            g5x = [n * unit for n in v[1:4]]
            if first is None or int(v[0]) == 1:
                first = list(g5x)
        elif name == "SET_G92_OFFSET":
            g92 = [n * unit for n in v[:3]]
        elif name == "SET_XY_ROTATION":
            turn = v[0]
        elif name == "SET_FEED_MODE":
            perminute = v[1] == 0
        elif name == "SET_FEED_RATE":
            feed = v[0] * unit
        elif name in ("STRAIGHT_TRAVERSE", "STRAIGHT_FEED", "STRAIGHT_PROBE", "RIGID_TAP"):
            rapid = name == "STRAIGHT_TRAVERSE"
            moves.append(("G0" if rapid else "G1", place(v), None, 0, None if rapid or not perminute else feed))
            if name == "RIGID_TAP":  # in, and back out
                back = moves[-2][1] if len(moves) > 1 else place(v)
                moves.append(("G1", back, None, 0, None))
        elif name == "ARC_FEED":
            a, b, across = PLANE[plane]
            end, centre = [0.0] * 4, [0.0] * 3
            end[a], end[b], end[across], end[3] = v[0], v[1], v[5], v[6] if len(v) > 6 else 0.0
            centre[a], centre[b] = v[2], v[3]
            c = place(centre)
            moves.append(("G3" if v[4] > 0 else "G2", place(end), (c[a], c[b]), abs(int(v[4])), feed if perminute else None))
    return moves, run.stderr.replace("executing\n", "").strip()


def on_machine(m, end):
    """A place on the part, which stands still in CutSight, as the machine has it with the table turned; and the angle."""
    x, y, z = m[end]
    angle = m.get("startA" if end == "start" else "endA", 0)
    c, s = math.cos(math.radians(angle)), math.sin(math.radians(angle))
    return (x, y * c + z * s, z * c - y * s, angle)


def cutsight(program, inspect, control):
    # A tool table of LinuxCNC next to the program, or the tool that rs274 has without one; diameters are in inches.
    table = program.with_name("test.tbl")
    text = table.read_text() if table.exists() else "T1 D0.125"
    radii = [word for tool, diameter in re.findall(r"^T(\d+).*?\bD([-\d.]+)", text, re.M)
             for word in ("--radius", f"{tool}={float(diameter) * 25.4 / 2}")]
    run = subprocess.run([*inspect, str(program), *radii, "--control", control, "--json", "-"], capture_output=True, text=True, timeout=120)
    start = run.stdout.find("{")
    if start < 0:
        sys.exit(f"{program}: {run.stdout}{run.stderr}")
    data = json.loads(run.stdout[start:])
    source = program.read_text(errors="replace").splitlines()
    moves = []
    table = any("endA" in m for m in data["programmed"])
    path = data["programmed"] if table else data.get("centre", data["programmed"])
    # Until the program gives a Z, CutSight has the tool up at home, LinuxCNC at 0.
    home = path[0]["start"][2] if path else 0
    for m in path:
        for end in ("start", "end"):
            if home is not None and m[end][2] == home:
                m[end][2] = 0
            else:
                home = None
        text = re.sub(r"\(.*?\)|;.*", "", source[m["line"] - 1]) if m["line"] <= len(source) else ""
        if m["motion"] == "G0" and re.search(r"M\s*0*6(?!\d)", text, re.I) and not re.search(r"[XYZ]", text, re.I):
            continue
        if table:  # an arc on a turned part lies in no plane of the machine: only its end is compared
            moves.append(("G1" if m["motion"] != "G0" else "G0", on_machine(m, "end"), None, 0, None, m["line"]))
            continue
        arc = "centre" in m
        a, b, across = PLANE[m["plane"]] if arc else (0, 1, 2)
        centre = (m["centre"][a], m["centre"][b]) if arc else None
        before = moves[-1] if moves else None
        same = (arc and before and before[0] == m["motion"] and before[5] == m["line"] and before[2]
                and math.dist(before[2], centre) < 1e-3 and m["start"][a] == m["end"][a] and m["start"][b] == m["end"][b])
        if same:  # one more turn of the same arc
            moves[-1] = (m["motion"], tuple(m["end"]), centre, before[3] + 1, before[4], m["line"])
        else:
            moves.append((m["motion"], tuple(m["end"]), centre, 1 if arc else 0, m["feed"] if m["motion"] != "G0" else None, m["line"]))
    return moves, [f"line {d['line']}: {d['text']}" for d in data["messages"] if d["severity"] == "Error"]


def moving(moves, turns=True):
    """Without moves of no length; whole turns of an arc stay when their centres are compared."""
    at, result = None, []
    for m in moves:
        if m[2] is not None and turns or at is None or math.dist(at, tuple(m[1]) + (0,) * (len(at) - len(m[1]))) > 2e-3:
            result.append(m)
        at = m[1]
    return result


def differs(theirs, ours, tolerance):
    if theirs[0] != ours[0] and not (ours[4] is None and theirs[0] != "G0" and ours[0] != "G0"):
        return "motion"
    if math.dist(theirs[1][:3], ours[1][:3]) > tolerance:
        return "end"
    if len(ours[1]) > 3:
        return "angle" if abs(theirs[1][3] - ours[1][3]) > 0.002 else None
    if theirs[2] and math.dist(theirs[2], ours[2]) > tolerance:
        return "centre"
    if theirs[3] != ours[3]:
        return "turns"
    if theirs[4] is not None and abs(theirs[4] - ours[4]) > 0.01 * max(1, 0.01 * theirs[4]):
        return "feed"
    return None


def show(m):
    centre = f" centre ({m[2][0]:.4f}, {m[2][1]:.4f})" if m[2] else ""
    return f"{m[0]} ({m[1][0]:.4f}, {m[1][1]:.4f}, {m[1][2]:.4f}){centre}{f' x{m[3]}' if m[3] > 1 else ''}" + (f" F{m[4]:g}" if m[4] is not None else "")


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--rs274", required=True)
    parser.add_argument("--inspect", help="inspect, already built (default: dotnet run tools/inspect.cs)")
    parser.add_argument("--control", default="linuxcnc", help="how CutSight reads the programs")
    parser.add_argument("--quiet", action="store_true", help="only what differs")
    parser.add_argument("--tolerance", type=float, default=0.002, help="mm; LinuxCNC prints 4 digits, in inch too")
    parser.add_argument("programs", nargs="+", type=Path)
    args = parser.parse_args()
    inspect = [args.inspect] if args.inspect else ["dotnet", "run", str(ROOT / "tools/inspect.cs"), "--"]
    failed = 0
    for program in args.programs:
        program = program.resolve()
        theirs, stopped = linuxcnc(args.rs274, program)
        ours, errors = cutsight(program, inspect, args.control)
        table = any(len(o[1]) > 3 for o in ours)
        theirs, ours = moving(theirs, not table), moving(ours)
        wrong = next(((i, why) for i, (t, o) in enumerate(zip(theirs, ours)) if (why := differs(t, o, args.tolerance))), None)
        if wrong is None and len(theirs) != len(ours):
            wrong = (min(len(theirs), len(ours)), "number of moves")
        if wrong and stopped and wrong[0] == len(theirs) < len(ours):
            print(f"stops {program.name}: the same {len(theirs)} moves, where LinuxCNC stops: {' / '.join(stopped.splitlines())}")
            continue
        if (stopped or errors) and not args.quiet:
            print(f"      {program.name}: LinuxCNC: {' / '.join(stopped.splitlines()) or 'no error'}; CutSight: {errors[0] if errors else 'no error'}")
        if wrong is None:
            if not args.quiet:
                print(f"same  {program.name}: {len(theirs)} moves" if theirs else f"none  {program.name}: no moves in either")
            continue
        failed = 1
        i, why = wrong
        print(f"OTHER {program.name}: {why}, move {i + 1} (LinuxCNC has {len(theirs)}, CutSight {len(ours)})")
        for k in range(max(0, i - 1), i + 2):
            print(f"        LinuxCNC {show(theirs[k]) if k < len(theirs) else '-'}")
            print(f"        CutSight {show(ours[k]) + f'  line {ours[k][5]}' if k < len(ours) else '-'}")
    return failed


if __name__ == "__main__":
    sys.exit(main())
