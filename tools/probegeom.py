"""从 StartupCheck 日志里反解出页面坐标 → 位图像素的换算参数。

为什么不再写死常量：阅读区内边距会随"常驻进度条"等改动变化，
写死 PAN=(268.1,-12.0) 会让所有基于中心线采样的检查脚本整条偏移，
从而把"渲染完全正常"误报成"断续/空心"。这是测量脚本的锅，不是产品的锅。

日志里 StartupCheck 会打印：
    ink-expect page(100,120)->screen(374.1,150.0) page(400,240)->screen(749.1,300.0) zoom=1.250 pan=(249.1,-12.0)
    rendered shots\\gui-real.png 1920, 1290 @1.50x
"""
import re
from pathlib import Path

_EXPECT = re.compile(
    r"ink-expect page\(([-\d.]+),([-\d.]+)\)->screen\(([-\d.]+),([-\d.]+)\).*?"
    r"page\(([-\d.]+),([-\d.]+)\)->screen\(([-\d.]+),([-\d.]+)\).*?"
    r"zoom=([\d.]+)\s+pan=\(([-\d.]+),([-\d.]+)\)"
)
_RENDERED = re.compile(r"rendered .*@([\d.]+)x")

VIEW_TOP = 44.0  # PdfPageView 在窗口内的 y（标题栏高度）


class Geometry:
    def __init__(self, zoom, off_x, off_y, scaling):
        self.zoom = zoom
        self.off_x = off_x
        self.off_y = off_y
        self.scaling = scaling

    def page_to_px(self, x, y):
        """页面 pt → 窗口物理像素。"""
        sx = x * self.zoom + self.off_x
        sy = VIEW_TOP + y * self.zoom + self.off_y
        return sx * self.scaling, sy * self.scaling


def load(log_path):
    text = Path(log_path).read_text(encoding="utf-8", errors="ignore")
    m = _EXPECT.search(text)
    if not m:
        raise SystemExit(f"日志里没找到 ink-expect 行：{log_path}")
    p1 = (float(m.group(1)), float(m.group(2)))
    s1 = (float(m.group(3)), float(m.group(4)))
    p2 = (float(m.group(5)), float(m.group(6)))
    s2 = (float(m.group(7)), float(m.group(8)))
    zoom = (s2[0] - s1[0]) / (p2[0] - p1[0])
    off_x = s1[0] - p1[0] * zoom
    off_y = s1[1] - p1[1] * zoom
    mr = _RENDERED.search(text)
    scaling = float(mr.group(1)) if mr else 1.0
    return Geometry(zoom, off_x, off_y, scaling)
