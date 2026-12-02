#!/usr/bin/env python3
# Explo, MIT License. See LICENSE.
# Lists the interface text to translate: every string literal passed to L.T, L.F and L.P in src/**/*.cs.
#
#   python scripts/l10n_keys.py              print the keys as a JSON list
#   python scripts/l10n_keys.py --check      report keys missing from (or left over in) each Lang/<code>.json
#   python scripts/l10n_keys.py --sync       add missing keys ("" = untranslated) and drop unused ones in every catalog
import json, os, re, sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, 'src')
LANG = os.path.join(SRC, 'Explo.Core', 'Lang')
LIT = r'"((?:[^"\\\n]|\\.)*)"'
CALLS = [re.compile(r'\bL\.[TF]\(\s*' + LIT), re.compile(r'\bL\.P\([^";]*?,\s*' + LIT)]
ESC = {'"': '"', '\\': '\\','n': '\n', 't': '\t', 'r': '\r', '0': '\0', "'": "'"}


def unescape(s):
    out, i = [], 0
    while i < len(s):
        c = s[i]
        if c == '\\' and i + 1 < len(s):
            n = s[i + 1]
            if n == 'u':
                out.append(chr(int(s[i + 2:i + 6], 16))); i += 6; continue
            out.append(ESC.get(n, n)); i += 2; continue
        out.append(c); i += 1
    return ''.join(out)


def keys():
    found = {}
    for d, dirs, files in os.walk(SRC):
        dirs[:] = [x for x in dirs if x not in ('bin', 'obj')]
        for f in files:
            if not f.endswith('.cs') or f == 'L.cs': continue
            p = os.path.join(d, f)
            text = open(p, encoding='utf-8-sig').read()
            for rx in CALLS:
                for m in rx.finditer(text):
                    found.setdefault(unescape(m.group(1)), os.path.relpath(p, ROOT))
    return found


def catalogs():
    for f in sorted(os.listdir(LANG)) if os.path.isdir(LANG) else []:
        if f.endswith('.json'): yield f[:-5], os.path.join(LANG, f)


if __name__ == '__main__':
    sys.stdout.reconfigure(encoding='utf-8')
    k = keys()
    if '--check' in sys.argv or '--sync' in sys.argv:
        bad = 0
        for code, p in catalogs():
            cat = json.load(open(p, encoding='utf-8'))
            missing = [x for x in k if not cat.get(x)]
            extra = [x for x in cat if x not in k]
            print(f'{code}: {len(k) - len(missing)}/{len(k)} translated, {len(extra)} unused')
            bad += len(missing) + len(extra)
            if '--sync' in sys.argv:
                new = {x: cat.get(x, '') for x in sorted(k, key=str.lower)}
                with open(p, 'w', encoding='utf-8', newline='\n') as h:
                    json.dump(new, h, ensure_ascii=False, indent=1); h.write('\n')
        sys.exit(1 if bad and '--check' in sys.argv else 0)
    json.dump(sorted(k, key=str.lower), sys.stdout, ensure_ascii=False, indent=1)
    print()
