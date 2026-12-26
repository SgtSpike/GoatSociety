"""Edit unit stats by name: python tune.py "Pecker" hp=50 atk=9 -- "Hog Brawler" gold=48"""
import re, sys, pathlib
p = pathlib.Path(__file__).parent.parent / "Sim" / "Defs.cs"
F = ['wood','gold','food','sec','hp','atk','cd','range','speed','sight','armor','rad']
s = p.read_text(encoding='utf-8')
for part in ' '.join('\0' if a == '--' else a.replace(' ', '\1') for a in sys.argv[1:]).split('\0'):
    name, *kv = part.split(); name = name.replace('\1', ' ')
    m = re.search(r'(U\(\w, Role\.\w+,\s*"' + re.escape(name) + r'", "[^"]*",\s*)([^)]*)\)', s)
    if not m: sys.exit('no unit ' + name)
    v = [x.strip() for x in m.group(2).split(',')]
    for e in kv: k, n = e.split('='); v[F.index(k)] = n
    s = s[:m.start(2)] + ', '.join(x.rjust(3) for x in v) + s[m.end(2):]
p.write_text(s, encoding='utf-8')
