#!/usr/bin/env python3
"""Prints the licences of all that is built into the converter: SolidCraft, solidcore and the Rust crates they use.

    python3 licences.py TARGET TOOLS > cutsight-step-licences.txt

TARGET is the one of Rust, for Windows or Linux. TOOLS is the folder of the tools it is built with, llvm-mingw or zig: their
runtime is linked in too. The text goes into the packages beside the converter. build.sh calls this. Needs cargo, and
solidcraft/ from fetch.sh.
"""
import glob
import json
import os
import subprocess
import sys

here = os.path.dirname(os.path.abspath(__file__))
target, tools = sys.argv[1:]
windows = "windows" in target
meta = json.loads(subprocess.run(["cargo", "metadata", "--format-version", "1", "--locked", "--filter-platform", target],
                                 cwd=here, check=True, stdout=subprocess.PIPE).stdout)
nodes = {n["id"]: n for n in meta["resolve"]["nodes"]}
used, open_ = set(), [meta["resolve"]["root"]]
while open_:  # what is linked in, not what only builds or tests
    crate = open_.pop()
    if crate not in used:
        used.add(crate)
        open_ += [d["pkg"] for d in nodes[crate]["deps"] if any(k["kind"] is None for k in d["dep_kinds"])]
crates = sorted((p for p in meta["packages"] if p["id"] in used), key=lambda p: (p["name"], p["version"]))
solidcraft = os.path.join(here, "solidcraft")


def read(path):
    with open(path, encoding="utf-8") as file:
        return file.read().strip()


print("cutsight-step" + (".exe" if windows else "") + """ reads STEP files for CutSight. It is part of CutSight (GNU GPL v3.0, see LICENSE) and starts as a
program of its own. The reading and the geometry are the work of others, used unchanged:

- solidcore, the 3D kernel of SolidCraft: Apache License 2.0
- the crates of SolidCraft that open it to other programs: MIT License or Apache License 2.0
  Source of both: https://github.com/tangency-labs/solidcraft, at commit
  """ + next(line for line in read(os.path.join(here, "fetch.sh")).splitlines() if line.startswith("commit=")).removeprefix("commit=").split()[0] + """
- the Rust crates listed below, from https://crates.io, and the standard library of Rust (MIT License or
  Apache License 2.0, https://github.com/rust-lang/rust)
""" + ("""- the runtime of mingw-w64 (https://www.mingw-w64.org) and of LLVM (Apache License 2.0 with LLVM exceptions,
  https://llvm.org), from https://github.com/mstorsjo/llvm-mingw
""" if windows else """- the runtime of LLVM (Apache License 2.0 with LLVM exceptions, https://llvm.org), from Zig (MIT License, https://ziglang.org)
""") + """
SolidCraft, solidcore and the authors of the crates do not make or endorse CutSight.
""")
own = [("solidcore: NOTICE", "solidcore/NOTICE"), ("solidcore: LICENSE", "solidcore/LICENSE"),
       ("SolidCraft: NOTICE", "NOTICE"), ("SolidCraft: LICENSE-MIT", "LICENSE-MIT"), ("SolidCraft: LICENSE-APACHE", "LICENSE-APACHE")]
texts = {}
for title, path in own:
    texts.setdefault(read(os.path.join(solidcraft, path)), []).append(title)
runtime = [("mingw-w64: runtime", "x86_64-w64-mingw32/share/mingw32/COPYING.MinGW-w64-runtime.txt"), ("LLVM: LICENSE", "LICENSE.TXT")] if windows else [
    ("Zig: LICENSE", "lib/python*/site-packages/ziglang/LICENSE"), ("LLVM: LICENSE", "lib/python*/site-packages/ziglang/lib/libunwind/LICENSE.TXT")]
for title, path in runtime:
    texts[read(glob.glob(os.path.join(tools, path))[0])] = [title]
missing = []
print("Crates\n------")
for p in crates:
    if p["name"] == "cutsight-step":
        continue
    folder = os.path.dirname(p["manifest_path"])
    print(f"{p['name']} {p['version']}: {p['license']}" + (f", {p['repository']}" if p.get("repository") else ""))
    if folder.startswith(solidcraft + os.sep):
        continue  # its texts are the ones above
    files = [f for f in sorted(os.listdir(folder)) if f.upper().startswith(("LICEN", "NOTICE", "COPYING", "UNLICENSE")) and os.path.isfile(os.path.join(folder, f))]
    if not files:
        missing.append(p["name"])
    for file in files:
        texts.setdefault(read(os.path.join(folder, file)), []).append(f"{p['name']} {p['version']}: {file}")
for text, titles in texts.items():
    print("\n" + "=" * 100 + "\n" + "\n".join(titles) + "\n" + "-" * 100 + "\n" + text)
if missing:
    print("no licence text in: " + ", ".join(missing), file=sys.stderr)
