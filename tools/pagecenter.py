"""测量截图里纸张（近白色区域）的左右边界，判断页面是否水平居中。

判据：纸张纸面是纯白/近白（护眼背景是浅灰 EF F1 F4），
所以按"每列是否出现足够多的近白像素"来定位纸张左右边缘。
"""
import sys
from PIL import Image

def scan(path, row_from=0.06, row_to=0.92, white=238, min_ratio=0.05):
    im = Image.open(path).convert("RGB")
    w, h = im.size
    px = im.load()
    y0, y1 = int(h * row_from), int(h * row_to)

    # 取中间一段行做纵向采样，避开标题栏与工具条
    step = max(1, (y1 - y0) // 240)

    left, right = None, None
    colhits = []
    for x in range(w):
        hits = 0
        for y in range(y0, y1, step):
            r, g, b = px[x, y]
            if r >= white and g >= white and b >= white:
                hits += 1
        colhits.append(hits)

    total = len(range(y0, y1, step))
    thr = max(2, int(total * min_ratio))

    for x in range(w):
        if colhits[x] >= thr:
            left = x
            break
    for x in range(w - 1, -1, -1):
        if colhits[x] >= thr:
            right = x
            break

    print(f"== {path}  {w}x{h}")
    if left is None:
        print("   未找到纸面")
        return
    lm = left
    rm = w - 1 - right
    pw = right - left + 1
    print(f"   纸张范围 x=[{left}..{right}] 宽={pw}")
    print(f"   左边距={lm}  右边距={rm}  差值={lm - rm} (正=偏右)")
    print(f"   居中时左边距应为 {(w - pw) / 2:.1f}")
    print(f"   中心偏移 = {((left + right) / 2) - (w - 1) / 2:+.1f} px (正=偏右)")

if __name__ == "__main__":
    for p in sys.argv[1:]:
        scan(p)