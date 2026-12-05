"""静态校验站点：标签配平、CSS 括号配平、类名交叉引用、可访问性要点。"""
import os
import re
from html.parser import HTMLParser

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SITE = os.path.join(WS, "site")

html_src = open(os.path.join(SITE, "index.html"), encoding="utf-8").read()
css_src = open(os.path.join(SITE, "styles.css"), encoding="utf-8").read()
js_src = open(os.path.join(SITE, "app.js"), encoding="utf-8").read()

VOID = {"area", "base", "br", "col", "embed", "hr", "img", "input",
        "link", "meta", "param", "source", "track", "wbr"}


class Checker(HTMLParser):
    def __init__(self):
        super().__init__(convert_charrefs=True)
        self.stack = []
        self.errors = []
        self.classes = set()
        self.ids = set()
        self.imgs_no_alt = []
        self.labels = {}

    def handle_starttag(self, tag, attrs):
        d = dict(attrs)
        if "class" in d:
            for c in d["class"].split():
                self.classes.add(c)
        if "id" in d:
            if d["id"] in self.ids:
                self.errors.append(f"重复 id: {d['id']}")
            self.ids.add(d["id"])
        if tag == "img" and "alt" not in d:
            self.imgs_no_alt.append(d.get("src", "?"))
        if tag in VOID:
            return
        self.stack.append((tag, self.getpos()))

    def handle_endtag(self, tag):
        if tag in VOID:
            return
        if not self.stack:
            self.errors.append(f"多余的 </{tag}> at {self.getpos()}")
            return
        top, pos = self.stack.pop()
        if top != tag:
            self.errors.append(f"标签不匹配: <{top}> (line {pos[0]}) 被 </{tag}> 关闭 (line {self.getpos()[0]})")

    def close(self):
        super().close()
        for tag, pos in self.stack:
            self.errors.append(f"未闭合 <{tag}> at line {pos[0]}")


c = Checker()
c.feed(html_src)
c.close()

print("=== HTML ===")
print("标签配平错误:", c.errors or "无")
print("img 缺 alt:", c.imgs_no_alt or "无")
print("class 数量:", len(c.classes), " id 数量:", len(c.ids))

# CSS 括号配平
depth = 0
for i, ch in enumerate(css_src):
    if ch == "{":
        depth += 1
    elif ch == "}":
        depth -= 1
        if depth < 0:
            print("CSS 括号提前闭合 at", i)
            break
print("CSS 括号净深:", depth)

# CSS 里定义的类
css_classes = set(re.findall(r"\.([A-Za-z_][\w-]*)", re.sub(r"/\*.*?\*/", "", css_src, flags=re.S)))
used = c.classes
undefined = sorted(used - css_classes)
unused = sorted(css_classes - used)
print("\n=== 类名交叉引用 ===")
print("HTML 用了但 CSS 没定义:", undefined or "无")
print("CSS 定义了但 HTML 没用:", unused or "无")

# JS 里引用的 id 是否都存在
js_ids = set(re.findall(r"getElementById\(['\"]([\w-]+)['\"]\)", js_src))
print("\n=== JS ===")
print("引用的 id:", sorted(js_ids))
print("缺失的 id:", sorted(js_ids - c.ids) or "无")

# a 标签 target=_blank 是否有 rel=noopener
blank = re.findall(r"<a\b[^>]*target=\"_blank\"[^>]*>", html_src)
bad = [b for b in blank if "noopener" not in b]
print("\n=== 安全 ===")
print("target=_blank 总数:", len(blank), " 缺 rel=noopener:", len(bad))

# 检查 lang / viewport / title / description
print("\n=== 基础 ===")
for pat, name in [(r'<html lang="([^"]+)"', "lang"),
                  (r'name="viewport" content="([^"]+)"', "viewport"),
                  (r"<title>([^<]+)</title>", "title"),
                  (r'name="description" content="([^"]{0,40})', "description")]:
    m = re.search(pat, html_src)
    print(f"{name:12s}:", m.group(1) if m else "缺失")

# 外链统一
links = set(re.findall(r'href="(https://[^"]+)"', html_src))
print("\n外链域名:", sorted({re.match(r"https://([^/]+)", l).group(1) for l in links}))
