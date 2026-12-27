# Usage: python tools/make_icons.py src/CutSight.NppBridge/res src/CutSight.Desktop/Assets preview.png  (needs Pillow)
"""Draws the CutSight icons: toolbar (light/dark themes) and the viewer app icon."""
import sys
from PIL import Image, ImageDraw

SS = 8  # supersampling

def toolbar(path_color, sight_color, size):
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    u = s / 32.0  # design on a 32-unit grid
    small = size < 24
    w = int((4.0 if small else 3.2) * u)
    # toolpath: up the left, across, down into the sight
    pts = [(5*u, 29*u), (5*u, 11*u), (8*u, 6*u), (16*u, 6*u), (19*u, 10*u), (19*u, 13*u)]
    d.line(pts, fill=path_color, width=w, joint="curve")
    for p in (pts[0], pts[-1]):
        d.ellipse([p[0]-w/2, p[1]-w/2, p[0]+w/2, p[1]+w/2], fill=path_color)
    # sight: ring (+ ticks when there is room) + centre dot
    cx, cy = 21*u, 21*u
    r = (8.5 if small else 7) * u
    d.ellipse([cx-r, cy-r, cx+r, cy+r], outline=sight_color, width=int((3.6 if small else 2.8)*u))
    if not small:
        t = int(2.6*u)
        for (x0, y0, x1, y1) in [(cx, cy-r-3.5*u, cx, cy-r+1.5*u), (cx, cy+r-1.5*u, cx, cy+r+3.5*u),
                                 (cx-r-3.5*u, cy, cx-r+1.5*u, cy), (cx+r-1.5*u, cy, cx+r+3.5*u, cy)]:
            d.line([(x0, y0), (x1, y1)], fill=sight_color, width=t)
    c = (2.4 if small else 2) * u
    d.ellipse([cx-c, cy-c, cx+c, cy+c], fill=sight_color)
    return img.resize((size, size), Image.LANCZOS)

def app(size):
    s = size * SS
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    u = s / 128.0
    d.rounded_rectangle([0, 0, s-1, s-1], radius=int(26*u), fill=(30, 34, 42, 255))
    w = int(7*u)
    pts = [(20*u, 96*u), (20*u, 60*u), (28*u, 46*u), (36*u, 44*u), (58*u, 44*u), (70*u, 50*u), (74*u, 60*u), (74*u, 70*u)]
    d.line(pts, fill=(90, 192, 255, 255), width=w, joint="curve")
    for i in range(3):  # dashed rapid
        x = 20*u + i*14*u
        d.line([(x, 96*u), (x+7*u, 96*u)], fill=(255, 140, 51, 255), width=int(5*u))
    cx, cy, r = 84*u, 80*u, 20*u
    y = (255, 235, 51, 255)
    d.ellipse([cx-r, cy-r, cx+r, cy+r], outline=y, width=int(6*u))
    for (x0, y0, x1, y1) in [(cx, 52*u, cx, 64*u), (cx, 96*u, cx, 108*u), (56*u, cy, 68*u, cy), (100*u, cy, 112*u, cy)]:
        d.line([(x0, y0), (x1, y1)], fill=y, width=int(6*u))
    d.ellipse([cx-5*u, cy-5*u, cx+5*u, cy+5*u], fill=y)
    return img.resize((size, size), Image.LANCZOS)

def save_ico(path, render, sizes):
    images = [render(sz) for sz in sizes]
    images[-1].save(path, format="ICO", sizes=[(sz, sz) for sz in sizes], append_images=images[:-1])

out_res, out_app, preview = sys.argv[1], sys.argv[2], sys.argv[3]
tb_sizes = [16, 20, 24, 32, 40, 48, 64]
save_ico(f"{out_res}/toolbar-light.ico", lambda sz: toolbar((28, 126, 214, 255), (232, 89, 12, 255), sz), tb_sizes)
save_ico(f"{out_res}/toolbar-dark.ico", lambda sz: toolbar((90, 192, 255, 255), (255, 212, 59, 255), sz), tb_sizes)
save_ico(f"{out_app}/CutSight.ico", app, [16, 20, 24, 32, 48, 64, 128, 256])

# Preview sheet: icons at 1x and 3x on light and dark backgrounds.
sheet = Image.new("RGBA", (520, 200), (255, 255, 255, 255))
d = ImageDraw.Draw(sheet)
d.rectangle([260, 0, 520, 200], fill=(32, 32, 32, 255))
lt = toolbar((28, 126, 214, 255), (232, 89, 12, 255), 16); dk = toolbar((90, 192, 255, 255), (255, 212, 59, 255), 16)
sheet.alpha_composite(lt, (20, 20)); sheet.alpha_composite(lt.resize((96, 96), Image.NEAREST), (60, 20))
sheet.alpha_composite(toolbar((28, 126, 214, 255), (232, 89, 12, 255), 32), (170, 20))
sheet.alpha_composite(dk, (280, 20)); sheet.alpha_composite(dk.resize((96, 96), Image.NEAREST), (320, 20))
sheet.alpha_composite(toolbar((90, 192, 255, 255), (255, 212, 59, 255), 32), (430, 20))
sheet.alpha_composite(app(64), (20, 125)); sheet.alpha_composite(app(32), (100, 140)); sheet.alpha_composite(app(64), (300, 125))
sheet.save(preview)
