from PIL import Image

im = Image.open("shots/03-main-ink.png").convert("RGB")
p = im.load()
w, h = im.size
print("size", im.size)

blue = [(x, y) for y in range(h) for x in range(w)
        if p[x, y][2] > 120 and p[x, y][2] - p[x, y][0] > 45 and p[x, y][2] - p[x, y][1] > 30]
print("blue px", len(blue))
if blue:
    xs = [q[0] for q in blue]
    ys = [q[1] for q in blue]
    print("bbox", min(xs), max(xs), min(ys), max(ys))

# 逐 10 列统计蓝色像素的 y 范围，看是否连续
for x0 in range(min(xs) if blue else 0, (max(xs) if blue else 0) + 10, 20):
    col = [y for (x, y) in blue if x0 <= x < x0 + 20]
    if col:
        print(f"x {x0:4d}-{x0+20:4d}: y {min(col):3d}..{max(col):3d} n={len(col)}")
