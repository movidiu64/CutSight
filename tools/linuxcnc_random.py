#!/usr/bin/env python3
"""Programs made at random, for tools/linuxcnc_compare.py: codes that LinuxCNC, Fanuc and Haas read the same way.

    tools/linuxcnc_random.py FOLDER [--count 200] [--first 0] [--control linuxcnc|haas|fanuc] [--table]

Lines and arcs in the three planes, by centre and by radius, helices and whole turns, G90 / G91, inches and millimetres, work
offsets with G10 L2, G52 / G92, drilling cycles with G98 / G99 and repeats, variables and expressions, and with --table a
rotary table on A. What only LinuxCNC has (G5.x, polar @ ^, G10 L20, O words) comes with --control linuxcnc.
"""
import argparse
import math
import random
from pathlib import Path


class Program:
    def __init__(self, seed, control, table):
        self.r = random.Random(seed)
        self.control, self.table = control, table
        self.inch = self.r.random() < 0.3
        self.absolute = True
        self.plane = 17
        self.at = [0.0, 0.0, 0.0]  # in the coordinates of the program
        self.angle = 0.0
        self.motion = None
        self.variables = {}
        self.offsets = {54: [0.0] * 3}
        self.work = 54
        self.shift = [0.0] * 3
        self.lines = [self.word("G", 20 if self.inch else 21), "G90 G17 G94 G80 G40", "T1 M6", "S2000 M3", "G43 H1",
                      "G10 L2 P1 X0. Y0. Z0."]  # where it was before is not known, so that a later G54 would be compared with nothing
        x, y, z = self.number(-50, 50), self.number(-50, 50), self.number(20, 60)
        self.lines.append(f"G0 X{self.n(x)} Y{self.n(y)} Z{self.n(z)}" + (" A0." if table else ""))
        self.at = [x, y, z]
        self.motion = 0
        for _ in range(self.r.randint(15, 40)):
            self.step()
        self.lines += ["G80", "G90", "M30" if control != "linuxcnc" else "M2"]

    @staticmethod
    def word(letter, value):
        return f"{letter}{value}"

    def number(self, low, high):
        scale = 25.4 if self.inch else 1
        return round(self.r.uniform(low, high) / scale, 3 if self.inch else 2)

    def n(self, value):
        """A number as somebody could write it: plain, with a sign, from a variable or worked out."""
        value = round(value, 5)
        text = f"{value:.5f}".rstrip("0")
        plain = text if not text.endswith(".") or self.r.random() < 0.8 else text + "0"
        kind = self.r.random()
        if kind < 0.85:
            return plain
        if kind < 0.93:
            number = self.r.randint(100, 120)
            self.lines.append(f"#{number}={plain}")
            return f"#{number}"
        part = round(self.r.uniform(-5, 5), 3)
        return f"[{part}{'+' if value - part >= 0 else '-'}{abs(value - part):.5f}]"

    def to(self, axes, target):
        """Words for some axes; the place is kept to what the program has written."""
        words = []
        for i in axes:
            letter = "XYZ"[i]
            value = round(target[i] if self.absolute else target[i] - self.at[i], 5)
            words.append((letter, value))
            self.at[i] = value if self.absolute else self.at[i] + value
        self.r.shuffle(words)
        return " ".join(f"{letter}{self.n(value)}" for letter, value in words)

    def go(self, code):
        if self.motion == code and self.r.random() < 0.6:
            return ""
        self.motion = code
        return f"G{code:02d} " if self.r.random() < 0.5 else f"G{code} "

    def step(self):
        choice = self.r.random()
        if choice < 0.35:
            self.line()
        elif choice < 0.62:
            self.arc()
        elif choice < 0.70:
            self.absolute = not self.absolute
            self.lines.append("G90" if self.absolute else "G91")
        elif choice < 0.76:
            self.plane = self.r.choice([17, 18, 19])
            self.lines.append(f"G{self.plane}")
        elif choice < 0.82:
            self.offset()
        elif choice < 0.92:
            self.cycle()
        elif self.control == "linuxcnc":
            self.only_linuxcnc()
        elif self.table:
            self.turn()

    def feed(self):
        return f" F{self.number(100, 900):.1f}" if self.r.random() < 0.4 or not any("F" in l for l in self.lines) else ""

    def line(self):
        axes = self.r.sample(range(3), self.r.randint(1, 3))
        target = [self.number(-60, 60), self.number(-60, 60), self.number(-20, 60)]
        code = self.r.choice([0, 1, 1])
        turn = ""
        if self.table and self.r.random() < 0.4:
            turn = " " + self.turned()
        feed = self.feed() if code == 1 else ""
        words = self.to(axes, target)
        self.lines.append(self.go(code) + words + turn + feed)

    def turned(self):
        angle = self.r.choice([0, 90, 180, 270, 360, -90, 45, round(self.r.uniform(-400, 400), 2)])
        word = angle if self.absolute else round(angle - self.angle, 3)
        self.angle = angle if self.absolute else self.angle + word
        return f"A{word:.3f}"

    def turn(self):
        code = self.r.choice([0, 1])
        feed = self.feed() if code == 1 else ""
        self.lines.append(self.go(code) + self.turned() + feed)

    def arc(self):
        a, b, c = {17: (0, 1, 2), 18: (2, 0, 1), 19: (1, 2, 0)}[self.plane]
        code = self.r.choice([2, 3])
        radius, start = self.number(3, 40), self.r.uniform(0, math.tau)
        # The start is where the tool is, so that the centre is rounded, and the end after it.
        i, j = round(-radius * math.cos(start), 3), round(-radius * math.sin(start), 3)
        radius = math.hypot(i, j)
        if radius < (0.05 if self.inch else 1):
            return
        ca, cb = self.at[a] + i, self.at[b] + j
        whole = self.r.random() < 0.15
        sweep = math.tau if whole else self.r.uniform(0.2, 6.0)
        begin = math.atan2(-j, -i)
        end = begin + (sweep if code == 3 else -sweep)
        target = list(self.at)
        if not whole:
            target[a], target[b] = ca + radius * math.cos(end), cb + radius * math.sin(end)
        letters = "IJK"
        axes = [] if whole else [a, b]
        if self.r.random() < 0.3:
            axes.append(c)
            target[c] = self.at[c] + self.number(-15, 15)
        feed = self.feed()
        by_radius = not whole and (sweep < 2.6 or 3.7 < sweep < 5.5) and self.r.random() < 0.4
        if by_radius:
            how = f" R{self.n(round(radius if sweep < math.pi else -radius, 5))}"
        else:
            how = f" {letters[a]}{self.n(i)} {letters[b]}{self.n(j)}"
            if whole and self.control == "linuxcnc" and self.r.random() < 0.3:
                how += f" P{self.r.randint(1, 3)}"
        head = self.go(code)
        words = self.to(axes, target)
        self.lines.append(f"{head}{words}{how}{feed}")

    def offset(self):
        kind = self.r.random()
        if not self.absolute:
            self.lines.append("G90")
            self.absolute = True
        if kind < 0.5:
            # A work offset of its own, then the tool goes somewhere in it with all axes.
            number = self.r.randint(1, 6)
            self.lines.append(f"G10 L2 P{number} X{self.n(self.number(-30, 30))} Y{self.n(self.number(-30, 30))} Z{self.n(self.number(-10, 10))}")
            self.lines.append(f"G{53 + number}")
        elif kind < 0.75:
            self.lines.append(f"G52 X{self.n(self.number(-20, 20))} Y{self.n(self.number(-20, 20))}" if self.r.random() < 0.7 else "G52 X0. Y0. Z0.")
        elif self.control == "linuxcnc":
            self.lines.append(f"G92 X{self.n(self.number(-20, 20))} Y{self.n(self.number(-20, 20))}" if self.r.random() < 0.6 else "G92.1")
        else:
            return
        self.at = [self.number(-60, 60), self.number(-60, 60), self.number(20, 60)]
        self.motion = 0
        self.lines.append(f"G0 X{self.n(self.at[0])} Y{self.n(self.at[1])} Z{self.n(self.at[2])}")

    def cycle(self):
        if self.plane != 17:
            self.plane = 17
            self.lines.append("G17")
        if not self.absolute:
            self.lines.append("G90")
            self.absolute = True
        high = self.number(25, 60)
        self.lines.append(f"G0 Z{self.n(high)}")
        self.at[2] = high
        code = self.r.choice([81, 81, 82, 85, 89] + ([73, 83, 86] if self.control == "linuxcnc" else []))
        plane, depth = self.number(1, 12), self.number(-25, -1)
        extra = {82: " P0.5", 86: " P0.5", 89: " P0.5"}.get(code, "") if self.control == "linuxcnc" else {82: " P500", 89: " P500"}.get(code, "")
        if code in (73, 83):
            extra = f" Q{self.n(self.number(2, 8))}"
        x, y = self.number(-50, 50), self.number(-50, 50)
        # Its manual has the way up from R at rapid after G85 / G89, its interpreter feeds all the way: only G99 there.
        back = 99 if code in (85, 89) else self.r.choice([98, 99])
        self.lines.append(f"G{back} G{code} X{self.n(x)} Y{self.n(y)} Z{self.n(depth)} R{self.n(plane)}{extra} F{self.number(100, 400):.1f}")
        for _ in range(self.r.randint(0, 4)):
            what = self.r.random()
            if what < 0.4:
                x, y = self.number(-50, 50), self.number(-50, 50)
                self.lines.append(f"X{self.n(x)} Y{self.n(y)}")
            elif what < 0.6:
                x = self.number(-50, 50)
                self.lines.append(f"X{self.n(x)}")
            elif what < 0.75:
                y = self.number(-50, 50)
                self.lines.append(f"Y{self.n(y)}" + (f" Z{self.n(self.number(-25, -1))}" if self.r.random() < 0.4 else ""))
            elif self.table and what < 0.85:
                self.lines.append("G80")
                self.lines.append(f"G0 Z{self.n(high)}")
                self.lines.append("G0 " + self.turned())
                break
            elif self.control == "linuxcnc" or back == 98:  # after G99, LinuxCNC goes up before the way to a G98 hole, the others do not
                back = 99 if code in (85, 89) else self.r.choice([98, 99])
                self.lines.append(f"G{back}")
        self.lines.append("G80")
        self.at = [x, y, high]
        self.lines.append(f"G0 X{self.n(x)} Y{self.n(y)} Z{self.n(high)}")
        self.motion = 0

    def only_linuxcnc(self):
        kind = self.r.random()
        if kind < 0.35:
            # A loop of small steps.
            number = len(self.lines) + 100
            dx, dy, times = self.number(-5, 5), self.number(-5, 5), self.r.randint(2, 5)
            if self.absolute:
                self.lines.append("G91")
            self.lines += [f"o{number} repeat [{times}]", f"G1 X{dx} Y{dy}" + self.feed(), f"o{number} endrepeat"]
            if self.absolute:
                self.lines.append("G90")
            self.at[0] += dx * times
            self.at[1] += dy * times
            self.motion = 1
        elif kind < 0.6 and self.plane == 17 and self.absolute:
            radius, angle = self.number(5, 50), round(self.r.uniform(-180, 180), 2)
            feed = self.feed()
            self.lines.append(f"G1 @{radius} ^{angle}{feed}")
            self.at[0], self.at[1] = radius * math.cos(math.radians(angle)), radius * math.sin(math.radians(angle))
            self.motion = 1
        elif kind < 0.8:
            self.lines.append(f"o{len(self.lines) + 100} if [{self.r.randint(0, 3)} GT {self.r.randint(0, 3)}]")
            number = len(self.lines) + 99
            self.lines += ["(nothing moves here)", f"o{number} endif"]
        else:
            self.lines.append(self.r.choice(["G61", "G64 P0.01", "M8", "M9", "G4 P0.1", "S1500", "(a comment)", "/ G4 P0.1"]))


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("folder", type=Path)
    parser.add_argument("--count", type=int, default=200)
    parser.add_argument("--first", type=int, default=0)
    parser.add_argument("--control", default="linuxcnc", choices=["linuxcnc", "haas", "fanuc"])
    parser.add_argument("--table", action="store_true", help="with a rotary table on A (Haas, Fanuc)")
    args = parser.parse_args()
    args.folder.mkdir(parents=True, exist_ok=True)
    for seed in range(args.first, args.first + args.count):
        program = Program(seed, args.control, args.table)
        (args.folder / f"random-{seed:05d}.ngc").write_text("\n".join(program.lines) + "\n")


if __name__ == "__main__":
    main()
