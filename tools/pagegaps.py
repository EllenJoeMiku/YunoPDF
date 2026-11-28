"""检查渲染截图里是否真的出现了"上下连续的多页 + 页面间隙"。"""
import sys
import numpy as np
from PIL import Image

path = sys.argv[1] if len(sys.argv) > 1 else "shots/gui-real.png"
top = int(sys.argv[2]) if len(sys.argv) > 2 else 44
bottom = int(sys.argv[3]) if len(sys.argv) > 3 else 768

a = np.asarray(Image.open(path).convert("RGB")).astype(int)[top:bottom]
paper = (a[:, :, 0] > 248) & (a[:, :, 1] > 248) & (a[:, :, 2] > 248)
frac = paper.mean(axis=1)

low = frac < 0.05
runs = []
start = None
for y in range(len(low)):
    if low[y] and start is None:
        start = y
    elif not low[y] and start is not None:
        runs.append((start, y - start))
        start = None
if start is not None:
    runs.append((start, len(low) - start))

gaps = [r for r in runs if r[1] >= 3]
print(f"{path} 阅读区行数={len(low)} 纸白覆盖率 min={frac.min():.2f} max={frac.max():.2f} 均值={frac.mean():.2f}")
print(f"页面间隙（相对阅读区顶部的 y, 高度）= {gaps[:12]}")
print(f"间隙数量={len(gaps)}  （>=2 说明一屏内确实看到多页分界）")
