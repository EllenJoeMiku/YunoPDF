"""检查渲染出的笔迹是否连续、是否空心。

坐标链条（与 StartupCheck 探针一致）：
    page pt --(Zoom, Pan, TopMargin)--> PdfPageView 内 DIP
             --(+44 标题栏 DIP : 窗口 DIP)--> 窗口 DIP
             --(×RenderScaling)--> 位图像素

关键：**缩放与平移不再写死**，而是从 `shots/startup.log` 里
`ink-expect page(...)->screen(...) ... zoom=... pan=(...)` 一行反解出来
（见 tools/probegeom.py）。早期把 PAN 写死成 (268.1, -12.0)，一旦阅读区
内边距调整（例如给常驻进度条让出 38 DIP）整条中心线就会偏移，脚本误报
"断续/空心"。这是测量脚本的锅，不是渲染的锅——已列入 README 教训。

本脚本的坐标与颜色都是**固定探针**的（tools/StartupCheck 在第 0 页画的红色直线），
只对 StartupCheck 生成的 gui-real.png 有效。

用法：python tools/inkcheck.py [shot.png] [startup.log]
"""
import sys
from pathlib import Path

from PIL import Image

import probegeom

WS = Path(__file__).resolve().parent.parent

PAGE_PTS = [(100.0, 120.0), (200.0, 160.0), (300.0, 200.0), (400.0, 240.0)]
WIDTH_PT = 12.0


def main(shot, log):
    geo = probegeom.load(log)

    im = Image.open(shot).convert("RGB")
    w, h = im.size
    pix = im.load()

    def is_ink(px):
        r, g, b = px[0], px[1], px[2]
        return r > 120 and r - g > 45 and r - b > 45

    ink_set = set()
    for y in range(h):
        for x in range(w):
            if is_ink(pix[x, y]):
                ink_set.add((x, y))

    if not ink_set:
        print("未找到墨迹像素")
        return 1

    xs = [p[0] for p in ink_set]
    ys = [p[1] for p in ink_set]
    print(f"图像          = {w}x{h}")
    print(f"解析参数      = zoom={geo.zoom:.3f} off=({geo.off_x:.1f},{geo.off_y:.1f}) scaling={geo.scaling:.2f}")
    print(f"墨迹像素数    = {len(ink_set)}")
    print(f"墨迹包围盒    = x[{min(xs)}..{max(xs)}] y[{min(ys)}..{max(ys)}]")

    center = []
    for i in range(len(PAGE_PTS) - 1):
        (x0, y0), (x1, y1) = PAGE_PTS[i], PAGE_PTS[i + 1]
        for t in range(0, 101):
            k = t / 100.0
            center.append(geo.page_to_px(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k))

    radius = max(2, int(WIDTH_PT * geo.zoom * geo.scaling / 2.0))

    gaps = []
    run = 0
    for i, (cx, cy) in enumerate(center):
        found = False
        for dy in range(-radius, radius + 1):
            for dx in range(-radius, radius + 1):
                if (int(cx) + dx, int(cy) + dy) in ink_set:
                    found = True
                    break
            if found:
                break
        if found:
            run = 0
        else:
            run += 1
            gaps.append((i, run))
    longest = max((g[1] for g in gaps), default=0)
    n_gap = sum(1 for g in gaps if g[1] == 1)
    print(f"中心线采样点  = {len(center)}（笔迹半宽 {radius}px）")
    print(f"缺口采样点数  = {n_gap}（最长连续缺口 {longest} 点）")
    print(f"连续率        = {(len(center) - n_gap) / len(center) * 100:.2f}%")

    hollow = 0
    checked = 0
    for i in range(0, len(center) - 1, 2):
        cx, cy = center[i]
        checked += 1
        hit = any((int(cx) + dx, int(cy) + dy) in ink_set
                  for dx in (-1, 0, 1) for dy in (-1, 0, 1))
        if not hit:
            hollow += 1
    print(f"中轴检查点    = {checked}")
    print(f"中轴空洞点数  = {hollow}")
    print(f"中轴实心率    = {(checked - hollow) / checked * 100:.2f}%")

    ok = n_gap <= len(center) * 0.02 and hollow <= checked * 0.02
    print("结论          = " + ("连续且实心 ✓" if ok else "仍断续/空心 ✗"))
    return 0 if ok else 1


if __name__ == "__main__":
    shot = sys.argv[1] if len(sys.argv) > 1 else str(WS / "shots" / "gui-real.png")
    log = sys.argv[2] if len(sys.argv) > 2 else str(WS / "shots" / "startup.log")
    sys.exit(main(shot, log))
