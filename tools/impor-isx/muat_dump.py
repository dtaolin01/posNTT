"""
Langkah 1 impor ISX/POSX: muat dump MySQL (allbackup_*.sql / ismaster_*.sql) ke file SQLite.
Tidak butuh MySQL. Tabel berisi password (user, user_group, cabang) TIDAK dimuat.

    python3 muat_dump.py allbackup_03-12-2026_1144.sql isx.db
"""
import re, sqlite3, sys
SKIP = {'user', 'user_group', 'cabang'}
db = sqlite3.connect(sys.argv[2] if len(sys.argv) > 2 else 'isx.db')
db.execute('PRAGMA journal_mode=OFF'); db.execute('PRAGMA synchronous=OFF')
cols = {}; cur = None

def nilai(s, i):
    """parse satu tuple mulai s[i]=='(' ; return (list, index setelah ')')"""
    out = []; i += 1; n = len(s)
    while True:
        c = s[i]
        if c == "'":
            j = i + 1; buf = []
            while True:
                ch = s[j]
                if ch == '\\':
                    nx = s[j+1]; buf.append({'n': '\n', 'r': '\r', 't': '\t', '0': '\0', 'Z': '\x1a'}.get(nx, nx)); j += 2
                elif ch == "'":
                    if s[j+1] == "'": buf.append("'"); j += 2
                    else: j += 1; break
                else: buf.append(ch); j += 1
            out.append(''.join(buf)); i = j
        else:
            j = i
            while s[j] not in ',)': j += 1
            tok = s[i:j].strip()
            if tok == 'NULL': out.append(None)
            else:
                try: out.append(int(tok))
                except ValueError:
                    try: out.append(float(tok))
                    except ValueError: out.append(tok)
            i = j
        if s[i] == ',': i += 1; continue
        if s[i] == ')': return out, i + 1

for line in open(sys.argv[1], encoding='latin-1'):
    m = re.match(r"CREATE TABLE `(\w+)`", line)
    if m: cur = m.group(1); cols[cur] = []; continue
    if cur and line.startswith('  `'): cols[cur].append(line.split('`')[1]); continue
    if cur and line.startswith(')'):
        if cur not in SKIP:
            db.execute(f'DROP TABLE IF EXISTS "{cur}"')
            db.execute(f'CREATE TABLE "{cur}" (' + ','.join(f'"{c}"' for c in cols[cur]) + ')')
        cur = None; continue
    if line.startswith('INSERT INTO `'):
        t = line.split('`')[1]
        if t in SKIP: continue
        i = line.index(' VALUES ') + 8; rows = []; L = len(line)
        while i < L and line[i] == '(':
            r, i = nilai(line, i); rows.append(r)
            if i < L and line[i] == ',': i += 1
        db.executemany(f'INSERT INTO "{t}" VALUES (' + ','.join('?' * len(cols[t])) + ')', rows)
db.commit()
for (t,) in db.execute("select name from sqlite_master where type='table' order by name"):
    n = db.execute(f'select count(*) from "{t}"').fetchone()[0]
    if n: print(t, n)
