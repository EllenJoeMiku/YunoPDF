"""把长截图切成段落，输出每段的像素统计（判断是否空白/渲染异常）。"""
import os
import sys
from PIL import Image

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
src = sys.argv[1] if len(sys.argv) > 1 else os.path.join(WS, "shots", "site-full.png")
outdir = os.path.join(WS, "shots", "site-parts")
os.makedirs(outdir, exist_ok=True)

im = Image.open(src).convert("RGB")
W, H = im.size
print("整图", W, "x", H)

step = 950
idx = 0
for y in range(0, H, step):
    box = (0, y, W, min(y + step, H))
    part = im.crop(box)
    if part.height < 40:
        continue
    idx += 1
    path = os.path.join(outdir, f"part{idx:02d}.png")
    part.save(path)
    px = list(part.getdata())
    # 统计：唯一颜色数（粗略判断是否有内容）、深色像素比例
    sample = px[::37]
    uniq = len(set(sample))
    dark_sample = px[::53]
    dark = sum(1 for p in dark_sample if sum(p) < 200)
    print(f"{path}  y={y}..{y+part.height}  唯一色~{uniq}  深色比例={dark/len(dark_sample):.3f}")
print("段落数", idx)
