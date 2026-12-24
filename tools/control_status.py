"""Counts the status marks in docs/controls/*.md and prints the table for the README.

Confirmed: of the rows CutSight simulates (✅, ⚠️, 🔸, ❔), the share confirmed by a source: ✅ whole,
⚠️ (simulated in part) and 🔸 (known only from how programs are written) half.
Simulated: of all the rows with a status, the share CutSight simulates (❌ rows are left out with a message).
Run from the repository root: python tools/control_status.py
"""
import pathlib
import re

MARKS = {"✅": "ok", "⚠": "part", "🔸": "format", "❔": "unsure", "❌": "no"}
NAMES = {
    "haas-mill": "Haas mills (NGC)",
    "heidenhain-iso": "HEIDENHAIN TNC 640, ISO and Klartext",
    "philips-432": "MAHO / Philips 432",
    "linuxcnc": "LinuxCNC",
    "fanuc-mill": "Fanuc 0i-F / 31i-B milling",
    "fanuc-lathe": "Fanuc lathes (0i-F)",
    "haas-lathe": "Haas lathes (NGC)",
    "sodick-wire": "Sodick wire EDM, LN2W",
    "charmilles-wire": "Charmilles Robofil wire EDM, ISO",
    "fanuc-wire": "Fanuc wire EDM (ROBOCUT)",
}


def count(path: pathlib.Path) -> dict:
    counts = dict.fromkeys(MARKS.values(), 0)
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line.startswith("|") or re.fullmatch(r"[|\-: ]+", line):
            continue
        status = [c for c in line.strip().strip("|").split("|")][-1]
        for mark, key in MARKS.items():
            if mark in status:
                counts[key] += 1
                break
    return counts


def main() -> None:
    root = pathlib.Path(__file__).resolve().parent.parent / "docs" / "controls"
    print("| Control | Confirmed | Simulated | ✅ | ⚠️ | 🔸 | ❔ | ❌ |")
    print("|---|---|---|---|---|---|---|---|")
    rows = []
    for stem, name in NAMES.items():
        c = count(root / f"{stem}.md")
        simulated = c["ok"] + c["part"] + c["format"] + c["unsure"]
        total = simulated + c["no"]
        sure = round(100 * (c["ok"] + (c["part"] + c["format"]) / 2) / simulated) if simulated else 0
        covered = round(100 * simulated / total) if total else 0
        rows.append((sure, covered, name, stem, c))
    for sure, covered, name, stem, c in sorted(rows, key=lambda r: -r[0]):
        print(f"| [{name}](docs/controls/{stem}.md) | **{sure} %** | {covered} % "
              f"| {c['ok']} | {c['part']} | {c['format']} | {c['unsure']} | {c['no']} |")


if __name__ == "__main__":
    main()
