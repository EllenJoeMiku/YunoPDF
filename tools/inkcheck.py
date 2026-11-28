"""检查渲染出的笔迹是否连续、是否空心。

坐标链条（与 StartupCheck 探针一致）：
    page pt --(Zoom, Pan, TopMargin)--> PdfPageView 内 DIP
             --(+44 标题栏 DIP : 窗口 DIP)--> 窗口 DIP
             --(×RenderScaling)--> 位图像素

用法：python tools/inkcheck.py shots/gui-real.png

注意：本脚本的坐标与颜色都是**固定探针**的（tools/StartupCheck 在第 0 页画的红色直线），
只对 StartupCheck 生成的 gui-real.png 有效。换成其它截图（比如 UiShot 的 03-main-ink.png）
会得到无意义的坐标结论。
"""
import sys
from PIL import Image

# 与 StartupCheck 探针 / 实测日志一致的参数
PAGE_PTS = [(100.0, 120.0), (200.0, 160.0), (300.0, 200.0), (400.0, 240.0)]
ZOOM = 1.25
PAN = (268.1, -12.0)     # DocumentSession.Pan
TOP_MARGIN = 12.0        # _pageTops[0]
VIEW_TOP = 44.0          # PdfPageView 在窗口内的 y（标题栏高度）
SCALING = 1.5
WIDTH_PT = 12.0


def page_to_px(x, y):
    """页面 pt → 窗口物理像素。"""
    sx = x * ZOOM + PAN[0]
    sy = TOP_MARGIN + y * ZOOM + PAN[1]
    return sx * SCALING, (VIEW_TOP + sy) * SCALING


def is_ink(px):
    r, g, b = px[0], px[1], px[2]
    return r > 120 and r - g > 45 and r - b > 45


def main(path):
    im = Image.open(path).convert("RGB")
    w, h = im.size
    pix = im.load()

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
    print(f"墨迹像素数    = {len(ink_set)}")
    print(f"墨迹包围盒    = x[{min(xs)}..{max(xs)}] y[{min(ys)}..{max(ys)}]")

    # 理论中心线：探针 4 点折线密集采样
    center = []
    for i in range(len(PAGE_PTS) - 1):
        (x0, y0), (x1, y1) = PAGE_PTS[i], PAGE_PTS[i + 1]
        for t in range(0, 101):
            k = t / 100.0
            center.append(page_to_px(x0 + (x1 - x0) * k, y0 + (y1 - y0) * k))

    radius = max(2, int(WIDTH_PT * ZOOM * SCALING / 2.0))  # 笔迹半宽（像素）

    # 缺口检测：中心线每点附近 radius 内必须有墨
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

    # 空心检测：中心线本身（±1.5px）必须有墨；空心笔迹中轴是白的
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
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "shots/gui-real.png"))
