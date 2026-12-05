"""准备网站用的静态资源：解包图标、生成各尺寸 PNG、压缩截图。"""
import os
import shutil
from PIL import Image

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SITE = os.path.join(WS, "site", "assets")
os.makedirs(SITE, exist_ok=True)

# 1) 应用图标：从 1024 生成 512 / 256 / 64 / favicon 32
src = Image.open(os.path.join(WS, "src", "YunoPDF", "Assets", "AppIcon.png")).convert("RGBA")
for size in (512, 256, 64):
    im = src.resize((size, size), Image.LANCZOS)
    im.save(os.path.join(SITE, f"app-{size}.png"), optimize=True)
src.resize((32, 32), Image.LANCZOS).save(os.path.join(SITE, "favicon.png"), optimize=True)

# 2) PDF 文件图标（给"文件关联"那张卡片用）
pdf = Image.open(os.path.join(WS, "src", "YunoPDF", "Assets", "PdfDocumentIcon.png")).convert("RGBA")
pdf.resize((256, 256), Image.LANCZOS).save(os.path.join(SITE, "pdf-icon-256.png"), optimize=True)

# 3) 截图：等比缩到最大边 1400px（保留清晰度，压体积）
SHOTS = [
    ("03-main-ink.png", "shot-ink.png"),
    ("02-main-document.png", "shot-document.png"),
    ("02b-dock-left.png", "shot-dock-left.png"),
    ("01-main-empty.png", "shot-empty.png"),
    ("04-brush-pen.png", "shot-brush-pen.png"),
    ("04b-eraser.png", "shot-eraser.png"),
    ("05-brush-highlighter.png", "shot-brush-highlighter.png"),
    ("06-page-jump.png", "shot-page-jump.png"),
    ("08-more.png", "shot-more.png"),
    ("09-language.png", "shot-language.png"),
    ("10-performance.png", "shot-performance.png"),
    ("07-about.png", "shot-about.png"),
    ("gui-scrolled.png", "shot-scrolled.png"),
]
for src_name, dst_name in SHOTS:
    p = os.path.join(WS, "shots", src_name)
    if not os.path.exists(p):
        print("MISS", p)
        continue
    im = Image.open(p).convert("RGB")
    w, h = im.size
    scale = min(1.0, 1400 / max(w, h))
    if scale < 1.0:
        im = im.resize((int(w * scale), int(h * scale)), Image.LANCZOS)
    im.save(os.path.join(SITE, dst_name), optimize=True)
    print(dst_name, im.size, round(os.path.getsize(os.path.join(SITE, dst_name)) / 1024, 1), "KB")
