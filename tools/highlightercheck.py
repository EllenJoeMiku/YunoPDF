"""验证荧光笔（半透明 Multiply）没有被文字遮罩整笔裁空。

回归缺陷：DrawLayer 用 TextMask 做 ClipPath，若 mask 与笔画完全不相交，
整笔会被裁成空白 —— 用户看到"荧光笔有时候写不出来"。
本脚本沿探针中心线采样，确认每一处都有黄色墨迹。

用法：python tools/highlightercheck.py shots/gui-real.png
"""
import sys
from PIL import Image

HL = [(460, 100), (560, 160), (460, 220)]
ZOOM = 1.25
PAN = (268.1, -12.0)
TOP_MARGIN = 12.0
VIEW_TOP = 44.0
SCALING = 1.5


def page_to_px(x, y):
    sx = x * ZOOM + PAN[0]
    sy = TOP_MARGIN + y * ZOOM + PAN[1]
    return sx * SCALING, (VIEW_TOP + sy) * SCALING


def main(path):
    im = Image.open(path).convert("RGB")
    w, h = im.size
    pix = im.load()

    # 0xFFFFD54F 以 0.42 透明度 Multiply 叠在白纸上 → 偏黄绿，R≈G>>B
    yellow = set()
    for y in range(h):
        for x in range(w):
            r, g, b = pix[x, y]
            if r > 150 and g > 150 and b < 215 and abs(r - g) < 60 and r - b > 35:
                yellow.add((x, y))

    xs = [p[0] for p in yellow]
    ys = [p[1] for p in yellow]
    print(f"黄色像素数 = {len(yellow)}")
    if yellow:
        print(f"包围盒     = x[{min(xs)}..{max(xs)}] y[{min(ys)}..{max(ys)}]")

    center = []
    for i in range(len(HL) - 1):
        (x0, y0), (x1, y1) = HL[i], HL[i + 1]
        for t in range(0, 101):
            k = t / 100.0
            center.append(page_to_px(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k))

    # 荧光笔宽 18pt → 半宽 18*1.25*1.5/2 ≈ 17px，用 8px 容差避免边缘抗锯齿误判
    rad = 8
    missed = 0
    for cx, cy in center:
        hit = False
        for dy in range(-rad, rad + 1, 2):
            for dx in range(-rad, rad + 1, 2):
                if (int(cx) + dx, int(cy) + dy) in yellow:
                    hit = True
                    break
            if hit:
                break
        if not hit:
            missed += 1

    print(f"中心线采样点 = {len(center)}")
    print(f"未命中点     = {missed}")
    print(f"命中率       = {(len(center) - missed) / len(center) * 100:.2f}%")
    ok = len(yellow) > 2000 and missed <= len(center) * 0.05
    print("结论         = " + ("荧光笔正常渲染 ✓" if ok else "荧光笔仍被裁空 ✗"))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "shots/gui-real.png"))
