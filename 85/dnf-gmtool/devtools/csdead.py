"""找 C# 里定义了但没人调用的方法：python csdead.py <src 目录>
规则：方法名在全部 .cs（去掉注释、排除 bin/obj）里只出现在定义处 → 孤岛。
"""
import os
import re
import sys
from collections import defaultdict

root = sys.argv[1]
files = {}
for dp, dn, fn in os.walk(root):
    if '\\bin' in dp or '/bin' in dp or '\\obj' in dp or '/obj' in dp:
        continue
    for f in fn:
        if f.endswith('.cs'):
            p = os.path.join(dp, f)
            files[p] = open(p, encoding='utf-8-sig').read()

def strip_comments(t):
    t = re.sub(r'/\*[\s\S]*?\*/', '', t)
    t = re.sub(r'(?m)//.*$', '', t)
    return t

code = {p: strip_comments(t) for p, t in files.items()}
alltext = '\n'.join(code.values())
DEF = re.compile(r'^\s*(?:public|private|internal|protected)\s+(?:static\s+|override\s+|virtual\s+|readonly\s+|unsafe\s+|extern\s+)*[\w<>\[\],\s\.\?]+?\s+(\w+)\s*\(', re.M)
SKIP = {'Main', 'Dispose', 'ToString', 'Equals', 'GetHashCode', 'OnLoad', 'OnShown', 'OnPaint', 'OnHandleCreated',
        'OnSizeChanged', 'OnFormClosing', 'WndProc', 'OnResize', 'OnActivated', 'OnDeactivate', 'Run', 'Invoke'}
defs = defaultdict(list)
for p, t in code.items():
    for m in DEF.finditer(t):
        name = m.group(1)
        if name in SKIP or name[0].islower() and 'extern' in m.group(0):
            continue
        if 'extern' in m.group(0):
            continue
        defs[name].append(os.path.relpath(p, root))
dead = []
for name, where in sorted(defs.items()):
    n = len(re.findall(r'\b%s\b' % re.escape(name), alltext))
    if n <= len(where):
        dead.append((name, where))
for name, where in dead:
    print('%-32s %s' % (name, ', '.join(sorted(set(where)))))
print('total', len(dead))
