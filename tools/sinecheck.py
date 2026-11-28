"""验证 UiShot 那条正弦水性笔曲线是否连续、是否实心（回归断续/空心）。

不需要知道 Zoom/Pan：直接按"列覆盖"判断连续性 ——
一笔横跨 x=334..894 的曲线，若中间出现整列为空，就是断线。

用法：python tools/sinecheck.py shots/03-main-ink.png
"""
import sys
from PIL import Image


def is_blue(px):
    r, g, b = px
    return b > 120 and b - r > 45 and b - g > 30


def main(path):
    im = Image.open(path).convert("RGB")
    w, h = im.size
    pix = im.load()

    # 只看画布中部（避开标题栏图标、底栏按钮）
    pts = [(x, y) for y in range(60, 700) for x in range(200, 1100) if is_blue(pix[x, y])]
    if not pts:
        print("未找到蓝色笔迹")
        return 1

    xs = [p[0] for p in pts]
    ys = [p[1] for p in pts]
    x0, x1 = min(xs), max(xs)
    print(f"蓝色笔迹像素数 = {len(pts)}")
    print(f"包围盒         = x[{x0}..{x1}] y[{min(ys)}..{max(ys)}]")

    # 逐列统计：整列为空 = 断线
    per_col = {}
    for x, y in pts:
        per_col.setdefault(x, []).append(y)
    empty = [x for x in range(x0, x1 + 1) if x not in per_col]
    print(f"列跨度         = {x1 - x0 + 1}")
    print(f"空列数         = {len(empty)}")
    if empty:
        print(f"空列位置示例   = {empty[:12]}")

    # 空心判定：每列里 y 的分布应连续（相邻 y 之间不应出现 >3px 的空洞）
    holes = 0
    cols_checked = 0
    for x, col in per_col.items():
        ys_col = sorted(set(col))
        if len(ys_col) < 2:
            continue
        cols_checked += 1
        for a, b in zip(ys_col, ys_col[1:]):
            if b - a > 3:
                holes += 1
                break
    print(f"检查列数       = {cols_checked}")
    print(f"纵向断裂列数   = {holes}")

    ok = len(empty) <= 2 and holes <= cols_checked * 0.02
    print("结论           = " + ("连续且实心 ✓" if ok else "仍断续/空心 ✗"))
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "shots/03-main-ink.png"))
