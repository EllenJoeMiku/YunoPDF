"""站点自检：检查 HTML 引用的本地资源是否都存在、外链是否成对出现。"""
import os
import re

WS = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SITE = os.path.join(WS, "site")

html = open(os.path.join(SITE, "index.html"), encoding="utf-8").read()

refs = set(re.findall(r'(?:src|href)="([^"]+)"', html))
local = [r for r in refs if not r.startswith(("http://", "https://", "#", "mailto:"))]
missing = [r for r in local if not os.path.exists(os.path.join(SITE, r))]
print("本地引用:", len(local))
for r in sorted(local):
    print("  ", "OK " if os.path.exists(os.path.join(SITE, r)) else "MISS", r)
print("缺失:", missing or "无")

ext = sorted(r for r in refs if r.startswith("http"))
print("\n外链:", len(ext))
for r in ext:
    print("  ", r)

# 统计
print("\n字数(去标签):", len(re.sub(r"<[^>]+>", "", html)))
print("HTML 大小: %.1f KB" % (len(html.encode()) / 1024))
