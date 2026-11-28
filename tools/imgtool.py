import sys, os
from PIL import Image

CHARS = "@#*+=-:. "

def crop_ascii(path, box=None, cols=78):
    im = Image.open(path).convert("L")
    if box:
        im = im.crop(box)
    W, H = im.size
    rows = max(1, int(cols * H / W * 0.5))
    small = im.resize((cols, rows), Image.BOX)
    out = []
    for y in range(rows):
        s = ""
        for x in range(cols):
            l = small.getpixel((x, y)) / 255.0
            s += CHARS[min(len(CHARS) - 1, int(l * len(CHARS)))]
        out.append(s)
    return out

def stats(path):
    im = Image.open(path).convert("RGB")
    W, H = im.size
    px = im.load()
    blue = yellow = white = 0
    for y in range(0, H, 2):
        for x in range(0, W, 2):
            r, g, b = px[x, y]
            if b > 150 and r < 130 and g < 175: blue += 1
            if r > 220 and g > 190 and b < 175: yellow += 1
            if r > 250 and g > 250 and b > 250: white += 1
    print(f"{os.path.basename(path)} {W}x{H}: blue={blue} yellow={yellow} white={white}")

args = sys.argv[1:]
if args[0] == "stats":
    for p in args[1:]:
        stats(p)
else:
    path = args[0]
    box = tuple(int(v) for v in args[1:5]) if len(args) >= 5 else None
    cols = int(args[5]) if len(args) >= 6 else 78
    for ln in crop_ascii(path, box, cols):
        print("|" + ln + "|")