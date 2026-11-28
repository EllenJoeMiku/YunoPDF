from PIL import Image

im = Image.open("shots/gui-real.png").convert("RGB")
p = im.load()
w, h = im.size


def is_red(px):
    r, g, b = px
    return r > 120 and r - g > 45 and r - b > 45


# 只看中部那团（排除标题栏图标与底栏）
pts = [(x, y) for y in range(150, 900) for x in range(w) if is_red(p[x, y])]
print("red px in main area:", len(pts))

# 主成分方向
n = len(pts)
mx = sum(q[0] for q in pts) / n
my = sum(q[1] for q in pts) / n
sxx = sum((q[0] - mx) ** 2 for q in pts) / n
syy = sum((q[1] - my) ** 2 for q in pts) / n
sxy = sum((q[0] - mx) * (q[1] - my) for q in pts) / n

tr = sxx + syy
det = sxx * syy - sxy * sxy
l1 = tr / 2 + (tr * tr / 4 - det) ** 0.5
# 主轴（对应 l1）
if abs(sxy) > 1e-9:
    vx, vy = l1 - syy, sxy
else:
    vx, vy = 1.0, 0.0
ln = (vx * vx + vy * vy) ** 0.5
vx, vy = vx / ln, vy / ln
print(f"centroid = ({mx:.2f}, {my:.2f})   axis = ({vx:.4f}, {vy:.4f})  slope={vy/vx if vx else 0:.4f}")

proj = [(q[0] - mx) * vx + (q[1] - my) * vy for q in pts]
tmin, tmax = min(proj), max(proj)
# 端点（取投影末尾 0.5% 的均值）
lo = sorted(proj)[: max(1, n // 200)]
hi = sorted(proj)[-max(1, n // 200):]
def end_of(sel, which):
    sx = sum(q[0] for q, t in zip(pts, proj) if t in sel)
    sy = sum(q[1] for q, t in zip(pts, proj) if t in sel)
    return sx / len(sel), sy / len(sel)


a = end_of([t for t in proj if t <= sorted(proj)[max(0, n // 400)]], "lo")
b = end_of([t for t in proj if t >= sorted(proj)[-max(1, n // 400)]], "hi")
print(f"端点A(px) = ({a[0]:.1f}, {a[1]:.1f})   端点B(px) = ({b[0]:.1f}, {b[1]:.1f})")

# 像素 → 页面 pt（与 DocumentSession 的换算互逆）
ZOOM = 1.25
PANX, PANY = 268.1, -12.0
SCALING = 1.5
TOPMARGIN = 12.0


def px_to_page(x, y):
    dx = x / SCALING
    dy = y / SCALING
    return ((dx - PANX) / ZOOM, (dy - PANY - TOPMARGIN) / ZOOM)


pa = px_to_page(*a)
pb = px_to_page(*b)
print(f"端点A(page pt) = ({pa[0]:.1f}, {pa[1]:.1f})   端点B = ({pb[0]:.1f}, {pb[1]:.1f})")
print("期望        = (100.0, 120.0) -> (400.0, 240.0)")
print(f"偏差A = ({pa[0]-100:+.1f}, {pa[1]-120:+.1f})   偏差B = ({pb[0]-400:+.1f}, {pb[1]-240:+.1f})")
