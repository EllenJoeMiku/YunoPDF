"""对截图片段做 ASCII 预览，用于在无法直接看图时判断排版。"""
import os
import sys
from PIL import Image

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
path = sys.argv[1]
cols = int(sys.argv[2]) if len(sys.argv) > 2 else 100
rows = int(sys.argv[3]) if len(sys.argv) > 3 else 46

im = Image.open(path).convert("L")
W, H = im.size
# 用“比背景更暗”的程度映射字符，文字与卡片边框会变亮
im = im.resize((cols, rows), Image.BOX)
chars = " .:-=+*#%@"
print(f"{os.path.basename(path)}  {W}x{H} -> {cols}x{rows}")
line = "   +" + "-" * cols + "+"
print(line)
for y in range(rows):
    s = ""
    for x in range(cols):
        v = im.getpixel((x, y))
        idx = int((255 - v) / 255 * (len(chars) - 1) * 3)
        s += chars[min(idx, len(chars) - 1)]
    print(f"{y*H//rows:4d}|{s}|")
print(line)