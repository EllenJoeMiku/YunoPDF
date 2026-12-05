# -*- coding: utf-8 -*-
"""从 Edge --dump-dom 的输出里抽取 _measure.html 注入的 MEASURE 区块。

用法：python tools\\_site_measure_read.py shots\\measure-504.txt [...]
只打印关键几行，便于在多种视口宽度之间对比。
"""
import io
import sys

KEYS = ("DOC_H", "cards", "gallery", "gallery-dialog", "steps", "faq",
        "oss-badges", "SCROLL_W", "REVEAL_IN")


def read(path):
    text = io.open(path, encoding="utf-8", errors="replace").read()
    # 注意：必须先定位 <pre id="MEASURE">，否则会命中注入脚本里拼字符串的那两个标记
    anchor = text.find('<pre id="MEASURE">')
    if anchor < 0:
        return None
    i = text.find("MEASURE-BEGIN", anchor)
    j = text.find("MEASURE-END", anchor)
    if i < 0 or j < i:
        return None
    body = text[i + len("MEASURE-BEGIN"):j]
    out = {}
    for line in body.splitlines():
        line = line.strip()
        if "=" not in line:
            continue
        k, _, v = line.partition("=")
        out[k.strip()] = v.strip()
    return out


def main():
    if len(sys.argv) < 2:
        print("usage: python tools\\_site_measure_read.py <dump.txt> [...]")
        return 2
    for path in sys.argv[1:]:
        data = read(path)
        if data is None:
            print("%s : NO MEASURE BLOCK" % path)
            continue
        print("=== %s" % path)
        for k in KEYS:
            if k in data:
                print("   %-14s %s" % (k, data[k]))
        print()


if __name__ == "__main__":
    raise SystemExit(main())
