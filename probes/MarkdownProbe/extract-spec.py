import json, sys
src, dst = sys.argv[1], sys.argv[2]
lines = open(src, encoding='utf-8').read().split('\n')
out = []; sec = None; i = 0; n = 0
FENCE = '`' * 32
while i < len(lines):
    l = lines[i]
    if l.startswith(FENCE + ' example'):
        i += 1; md = []
        while lines[i] != '.': md.append(lines[i]); i += 1
        i += 1; html = []
        while lines[i] != FENCE: html.append(lines[i]); i += 1
        n += 1
        f = lambda xs: ''.join(x + '\n' for x in xs).replace('→', '\t')
        out.append({'example': n, 'section': sec, 'markdown': f(md), 'html': f(html)})
    elif l.startswith('## ') or l.startswith('### '):
        sec = l.lstrip('#').strip()
    elif l.startswith('# ') and 'Appendix' in l:
        break
    i += 1
json.dump(out, open(dst, 'w'), indent=0)
from collections import Counter
for s, c in Counter(e['section'] for e in out).items(): print(c, s)
print(len(out))
