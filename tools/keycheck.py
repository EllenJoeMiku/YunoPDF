# -*- coding: utf-8 -*-
"""校验 Strings.cs 五个字典键集合一致。"""
import io, re

p = r'E:\YunoPDF\src\YunoPDF\Localization\Strings.cs'
s = io.open(p, encoding='utf-8').read()

names = ['ZhHans', 'ZhHant', 'English', 'Japanese', 'Korean']
sets = {}
for n in names:
    m = re.search(r'Dictionary<string, string>\s+' + n + r'\s*=\s*new\(\)\s*\{(.*?)\n    \};', s, re.S)
    assert m, n
    keys = re.findall(r'\["([^"]+)"\]\s*=', m.group(1))
    sets[n] = keys
    dup = [k for k in set(keys) if keys.count(k) > 1]
    print(n, 'keys=', len(keys), 'dup=', dup)

base = sets['ZhHans']
for n in names[1:]:
    miss = [k for k in base if k not in sets[n]]
    extra = [k for k in sets[n] if k not in base]
    print(n, 'missing=', miss, 'extra=', extra)
