#!/usr/bin/env python3
"""Makes src/CutSight.Desktop/Assets/Icons.ttf: the icons of the new window, at the places that Segoe Fluent Icons has them, so that
the same characters work as in the WPF viewer. Segoe itself is on Windows only and may not be passed on.

  python3 tools/icons-font.py <folder with FluentSystemIcons-Regular.ttf and .json>

The two files come from https://github.com/microsoft/fluentui-system-icons (folder fonts, MIT license); it needs fonttools.
"""
import json
import sys
from pathlib import Path

from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.ttLib.scaleUpem import scale_upem

ICONS = {
    0xE70D: "chevron_down", 0xE70F: "edit", 0xE711: "dismiss", 0xE713: "settings", 0xE718: "pin", 0xE71A: "stop", 0xE72A: "arrow_right",
    0xE72B: "arrow_left", 0xE73E: "checkmark", 0xE74D: "delete", 0xE75C: "eraser", 0xE768: "play", 0xE769: "pause", 0xE76B: "chevron_left",
    0xE76C: "chevron_right", 0xE783: "error_circle", 0xE7B3: "eye", 0xE7BA: "warning", 0xE7F4: "desktop", 0xE81E: "layer", 0xE892: "previous",
    0xE893: "next", 0xE897: "question", 0xE8A7: "split_vertical", 0xE8C6: "cut", 0xE8C8: "copy", 0xE8E5: "folder_open",
    0xE8FD: "text_bullet_list_ltr", 0xE946: "info", 0xE9D5: "task_list_ltr", 0xEC4A: "top_speed", 0xED1A: "eye_off", 0xED5E: "ruler",
}

folder = Path(sys.argv[1])
places = json.loads((folder / "FluentSystemIcons-Regular.json").read_text())
font = TTFont(folder / "FluentSystemIcons-Regular.ttf")
source = {code: next(places[key] for size in (20, 16, 24) if (key := f"ic_fluent_{name}_{size}_regular") in places) for code, name in ICONS.items()}
glyphs = {code: font.getBestCmap()[place] for code, place in source.items()}

options = subset.Options(notdef_outline=True, glyph_names=False)
options.name_IDs = ["*"]
subsetter = subset.Subsetter(options)
subsetter.populate(unicodes=source.values())
subsetter.subset(font)
font["cmap"].tables = [table for table in font["cmap"].tables if table.format in (4, 12)]
for table in font["cmap"].tables:
    table.cmap = dict(glyphs)
# These icons have an empty edge around them, those of Segoe do not: larger around the middle, they get the same size.
LARGER = 1.17
scale_upem(font, 2000)
for glyph in map(font["glyf"].__getitem__, font.getGlyphOrder()):
    if glyph.numberOfContours > 0:
        glyph.coordinates.translate((-1000, -1000))
        glyph.coordinates.scale((LARGER, LARGER))
        glyph.coordinates.translate((1000, 1000))
        glyph.coordinates.toInt()
        glyph.recalcBounds(font["glyf"])
for name in font["name"].names:
    if name.nameID in (1, 4, 16):
        name.string = "CutSight Icons"
    elif name.nameID == 6:
        name.string = "CutSightIcons"
font.save(Path(__file__).parent.parent / "src/CutSight.Desktop/Assets/Icons.ttf")
print(len(glyphs), "icons")
