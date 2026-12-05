"""验证"急转弯笔迹"是否实心（回归空心缺陷）。

原理：轮廓填充法（SKPaintStyle.Fill + 变宽轮廓）在锯齿自相交处会被非零环绕规则
挖成白洞；描边法（SKPaintStyle.Stroke + 圆头圆角）不会。所以沿锯齿中心线采样，
每一处都必须有墨。

坐标不再写死：从 StartupCheck 日志反解 zoom / 偏移，见 tools/probegeom.py。

用法：python tools/zigzagcheck.py [shot.png] [startup.log]
"""
import sys
from pathlib import Path

from PIL import Image

import probegeom

WS = Path(__file__).resolve().parent.parent

# 与 StartupCheck 的 zigzag 探针一致（页面 pt）
ZIGZAG = [(110, 430), (170, 390), (110, 350), (170, 310), (110, 270), (170, 230), (110, 190)]

IS_GREEN = lambda r, g, b: g > 60 and g - r > 25 and g - b > 20


def main(shot, log):
    geo = probegeom.load(log)
    im = Image.open(shot).convert("RGB")
    w, h = im.size
    pix = im.load()

    green = set()
    for y in range(h):
        for x in range(w):
            if IS_GREEN(*pix[x, y]):
                green.add((x, y))

    if not green:
        print("未找到绿色笔迹（0x137A3F）")
        return 1

    xs = [p[0] for p in green]
    ys = [p[1] for p in green]
    print(f"解析参数       = zoom={geo.zoom:.3f} off=({geo.off_x:.1f},{geo.off_y:.1f}) scaling={geo.scaling:.2f}")
    print(f"绿色笔迹像素数 = {len(green)}")
    print(f"包围盒         = x[{min(xs)}..{max(xs)}] y[{min(ys)}..{max(ys)}]")

    center = []
    for i in range(len(ZIGZAG) - 1):
        (x0, y0), (x1, y1) = ZIGZAG[i], ZIGZAG[i + 1]
        for t in range(0, 101):
            k = t / 100.0
            center.append(geo.page_to_px(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k))

    # 空心判定：中心线本身 ±2px 内必须有墨
    hollow = []
    for i, (cx, cy) in enumerate(center):
        hit = any((int(cx) + dx, int(cy) + dy) in green
                  for dx in (-2, -1, 0, 1, 2) for dy in (-2, -1, 0, 1, 2))
        if not hit:
            hollow.append(i)

    print(f"中心线采样点   = {len(center)}")
    print(f"中轴空洞点数   = {len(hollow)}")
    print(f"实心率         = {(len(center) - len(hollow)) / len(center) * 100:.2f}%")
    ok = len(hollow) <= len(center) * 0.01
    print("结论           = " + ("急转弯处实心 ✓" if ok else "仍有空心 ✗"))
    return 0 if ok else 1


if __name__ == "__main__":
    shot = sys.argv[1] if len(sys.argv) > 1 else str(WS / "shots" / "gui-real.png")
    log = sys.argv[2] if len(sys.argv) > 2 else str(WS / "shots" / "startup.log")
    sys.exit(main(shot, log))
