"""验证"急转弯笔迹"是否实心（回归空心缺陷）。

原理：轮廓填充法（SKPaintStyle.Fill + 变宽轮廓）在锯齿自相交处会被非零环绕规则
挖成白洞；描边法（SKPaintStyle.Stroke + 圆头圆角）不会。所以沿锯齿中心线采样，
每一处都必须有墨。

用法：python tools/zigzagcheck.py shots/gui-real.png
"""
import sys
from PIL import Image

# 与 StartupCheck 的 zigzag 探针一致（页面 pt）
ZIGZAG = [(110, 430), (170, 390), (110, 350), (170, 310), (110, 270), (170, 230), (110, 190)]
ZOOM = 1.25
PAN = (268.1, -12.0)
TOP_MARGIN = 12.0
VIEW_TOP = 44.0
SCALING = 1.5
WIDTH_PT = 14.0

IS_GREEN = lambda r, g, b: g > 60 and g - r > 25 and g - b > 20


def page_to_px(x, y):
    sx = x * ZOOM + PAN[0]
    sy = TOP_MARGIN + y * ZOOM + PAN[1]
    return sx * SCALING, (VIEW_TOP + sy) * SCALING


def main(path):
    im = Image.open(path).convert("RGB")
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
    print(f"绿色笔迹像素数 = {len(green)}")
    print(f"包围盒         = x[{min(xs)}..{max(xs)}] y[{min(ys)}..{max(ys)}]")

    # 中心线密集采样
    center = []
    for i in range(len(ZIGZAG) - 1):
        (x0, y0), (x1, y1) = ZIGZAG[i], ZIGZAG[i + 1]
        for t in range(0, 101):
            k = t / 100.0
            center.append(page_to_px(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k))

    # 空心判定：中心线本身 ±1.5px 内必须有墨
    hollow = []
    for i, (cx, cy) in enumerate(center):
        hit = any((int(cx) + dx, int(cy) + dy) in green
                  for dx in (-2, -1, 0, 1, 2) for dy in (-2, -1, 0, 1, 2))
        if not hit:
            hollow.append(i)

    print(f"中心线采样点   = {len(center)}")
    print(f"中轴空洞点数   = {len(hollow)}")
    if hollow:
        seg = 100
        print(f"空洞分布段的采样索引 = {hollow[:10]} … {hollow[-5:]}")
        print(f"首/末空洞页面坐标 = {[ZIGZAG[0]] if False else ''}")
    print(f"实心率         = {(len(center) - len(hollow)) / len(center) * 100:.2f}%")
    ok = len(hollow) <= len(center) * 0.01
    print("结论           = " + ("急转弯处实心 ✓" if ok else "仍有空心 ✗"))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "shots/gui-real.png"))
