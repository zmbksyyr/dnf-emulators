"""删掉没人用的 CSS 选择器：python cssprune.py <frontend 目录> [--apply]
判定：选择器里出现的 class / id（:not() 里的不算）只要有一个在 html/js 源码里找不到（字面量或 "前缀-" 拼接），这条选择器就是死的。
"""
import re, sys, os
root = sys.argv[1]
apply = '--apply' in sys.argv
src = ''
for dp, dn, fn in os.walk(os.path.join(root, 'js')):
    for f in fn:
        if f.endswith('.js'):
            src += open(os.path.join(dp, f), encoding='utf-8').read() + '\n'
for f in ('index.html', 'launcher.html'):
    src += open(os.path.join(root, f), encoding='utf-8').read() + '\n'
# 动态拼接的前缀：'xxx-' + 变量
prefixes = set(re.findall(r'''["'`]([A-Za-z][\w-]*-)["'`]\s*\+''', src))
prefixes |= set(re.findall(r'''`([A-Za-z][\w-]*-)\$\{''', src))
tokens = set(re.findall(r'[A-Za-z_][\w-]*', src))
cache = {}
def used(name):
    if name in cache: return cache[name]
    ok = name in tokens or any(name.startswith(p) for p in prefixes)
    cache[name] = ok
    return ok
ALWAYS = {'theme-light', 'theme-dark'}
def selector_dead(sel):
    s = re.sub(r':not\([^)]*\)', '', sel)
    s = re.sub(r'\[[^\]]*\]', '', s)
    s = re.sub(r'::?[\w-]+(\([^)]*\))?', '', s)
    for m in re.finditer(r'([.#])([A-Za-z_][\w-]*)', s):
        n = m.group(2)
        if n in ALWAYS: continue
        if not used(n): return n
    return None

def parse(css):
    """返回 [(kind, text_before_block, body, start, end)] 顶层块列表。"""
    out = []; i = 0; n = len(css)
    while i < n:
        # skip whitespace/comments between blocks, keep them as 'raw'
        j = i
        while j < n:
            if css.startswith('/*', j):
                k = css.find('*/', j + 2); j = (k + 2) if k >= 0 else n
            elif css[j].isspace(): j += 1
            else: break
        if j > i: out.append(('raw', css[i:j], None)); i = j
        if i >= n: break
        # read prelude until '{' or ';'
        k = i; depth = 0
        while k < n and css[k] not in '{;':
            if css.startswith('/*', k):
                e = css.find('*/', k + 2); k = (e + 2) if e >= 0 else n
            else: k += 1
        if k >= n: out.append(('raw', css[i:], None)); break
        if css[k] == ';':
            out.append(('raw', css[i:k+1], None)); i = k + 1; continue
        prelude = css[i:k]
        # find matching brace
        d = 0; m = k
        while m < n:
            if css.startswith('/*', m):
                e = css.find('*/', m + 2); m = (e + 2) if e >= 0 else n; continue
            if css[m] == '{': d += 1
            elif css[m] == '}':
                d -= 1
                if d == 0: break
            m += 1
        body = css[k+1:m]
        out.append(('block', prelude, body)); i = m + 1
    return out

stats = {'removed_rules': 0, 'trimmed_selectors': 0}
deadnames = {}
def prune(css):
    parts = parse(css); res = []
    for kind, a, b in parts:
        if kind == 'raw': res.append(a); continue
        pre = a.strip()
        if pre.startswith('@media') or pre.startswith('@supports'):
            inner = prune(b)
            if inner.strip():
                res.append(a + '{' + inner + '}')
            else:
                stats['removed_rules'] += 1
            continue
        if pre.startswith('@'):
            res.append(a + '{' + b + '}'); continue
        sels = [s for s in re.split(r',(?![^(]*\))', a)]
        keep = []
        for s in sels:
            d = selector_dead(s)
            if d: deadnames[d] = deadnames.get(d, 0) + 1
            else: keep.append(s)
        if not keep:
            stats['removed_rules'] += 1
            # 去掉块前紧挨的空白，保持文件整洁
            continue
        if len(keep) != len(sels):
            stats['trimmed_selectors'] += len(sels) - len(keep)
            lead = re.match(r'\s*', a).group(0)
            a2 = lead + ','.join(k.strip() if i else k.lstrip() for i, k in enumerate(keep))
            a2 = re.sub(r',\s*', ',\n', a2) if '\n' in a else a2
            res.append(a2.rstrip() + ' {' + b + '}')
        else:
            res.append(a + '{' + b + '}')
    return ''.join(res)

for f in ('app.css', 'classic.css', 'compat-miniblink.css', 'minimal.css', 'ui.css', 'launcher.css'):
    p = os.path.join(root, 'css', f)
    raw = open(p, 'rb').read().decode('utf-8')
    crlf = '\r\n' in raw
    css = raw.replace('\r\n', '\n')
    before = len(css)
    stats = {'removed_rules': 0, 'trimmed_selectors': 0}
    out = prune(css)
    out = re.sub(r'\n{3,}', '\n\n', out)
    print('%-22s %7d -> %7d bytes  rules removed %4d  selectors trimmed %4d' % (f, before, len(out), stats['removed_rules'], stats['trimmed_selectors']))
    if apply:
        open(p, 'wb').write((out.replace('\n', '\r\n') if crlf else out).encode('utf-8'))
top = sorted(deadnames.items(), key=lambda x: -x[1])[:60]
print('dead class/id names (top):', ', '.join('%s(%d)' % t for t in top))
