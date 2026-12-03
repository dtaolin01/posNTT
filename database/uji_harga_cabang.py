"""
Uji harga khusus cabang dua arah (09_harga_cabang.sql) dengan algoritma sinkron yang sama dengan PosToko.Sync,
memakai user database sungguhan: app_sync (sinkron), app_bo_toko (BO Kupang), app_backoffice (BO Pusat).
Jalankan: python uji_harga_cabang.py   (MENGHAPUS & membuat ulang database uji_vps, uji_kpg!)
Koneksi superuser lewat variabel lingkungan PSQL, mis.  PSQL="sudo -u postgres psql"  (bawaan: psql -h localhost -U postgres)
"""
import json, os, shlex, subprocess, sys, tempfile

PSQL = shlex.split(os.environ.get('PSQL', 'psql -h localhost -p 5432 -U postgres')) + ['-v', 'ON_ERROR_STOP=1', '-q', '-At']
D = os.path.dirname(os.path.abspath(__file__)) + os.sep
MASTER = ['cabang', 'gudang', 'terminal', 'kategori', 'merek', 'supplier', 'barang', 'barang_satuan', 'harga_jual',
          'harga_bertingkat', 'salesman', 'pengguna', 'peran_izin', 'pelanggan', 'pengaturan']


def run(db, sql=None, f=None, var=None, peran=None, gagal_ok=False):
    if peran and sql: sql = f'SET ROLE {peran}; ' + sql
    cmd = PSQL + (['-v', var] if var else []) + (['-f', f] if f else ['-c', sql]) + ['-d', db]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode and not gagal_ok: print('ERR', db, (sql or f)[:300], r.stderr); sys.exit(1)
    return (r.stdout.strip(), r.stderr.strip()) if gagal_ok else r.stdout.strip()


def meta(db, t):
    cols = run(db, f"SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns "
                   f"WHERE table_schema='pos' AND table_name='{t}' AND column_name<>'rev' AND is_generated='NEVER'").split(',')
    pk = run(db, f"SELECT string_agg(a.attname, ',') FROM pg_index i JOIN pg_attribute a ON a.attrelid=i.indrelid "
                 f"AND a.attnum = ANY(i.indkey) WHERE i.indrelid='pos.{t}'::regclass AND i.indisprimary").split(',')
    return cols, pk


def salin(src, dst, t, filt, status_db, arah):
    n0 = int(run(status_db, f"SELECT rev_terakhir FROM pos.sync_status WHERE tujuan='VPS' AND arah='{arah}' AND tabel='{t}'") or 0)
    out = run(src, f"SELECT json_build_object('rev', rev, 'row', row_to_json(x))::text FROM pos.{t} x WHERE rev > {n0} AND {filt} ORDER BY rev")
    if not out: return 0
    cols, pk = meta(dst, t)
    c = ', '.join(cols); upd = ', '.join(f'{x} = EXCLUDED.{x}' for x in cols if x not in pk)
    tpl = (f"INSERT INTO pos.{t} ({c}) SELECT {c} FROM jsonb_populate_record(NULL::pos.{t}, $J$%s$J$::jsonb) "
           f"ON CONFLICT ({', '.join(pk)}) DO UPDATE SET {upd}")
    rows = [json.loads(l) for l in out.splitlines()]
    sql = 'BEGIN;\nSET ROLE app_sync;\n' + ';\n'.join(tpl % json.dumps(r['row']) for r in rows) + ';\nCOMMIT;'
    tmp = os.path.join(tempfile.gettempdir(), 'up_harga.sql'); open(tmp, 'w', encoding='utf-8').write(sql); run(dst, f=tmp)
    run(status_db, f"INSERT INTO pos.sync_status VALUES ('VPS','{arah}','{t}',{max(r['rev'] for r in rows)},now()) "
                   f"ON CONFLICT (tujuan, arah, tabel) DO UPDATE SET rev_terakhir = EXCLUDED.rev_terakhir, waktu = now()")
    return len(rows)


def sinkron(toko, kode):
    t = sum(salin('uji_vps', toko, x, f"cabang_asal <> '{kode}'", toko, 'TERIMA') for x in MASTER)
    k = sum(salin(toko, 'uji_vps', x, f"cabang_asal = '{kode}'", toko, 'KIRIM') for x in MASTER)
    return t, k


def cek(judul, nyata, harap):
    ok = nyata == harap
    print(('  OK   ' if ok else '  GAGAL') + f' {judul}: {nyata}' + ('' if ok else f'  (harap {harap})'))
    if not ok: sys.exit(1)


for db in ['uji_vps', 'uji_kpg']:
    run('postgres', f'DROP DATABASE IF EXISTS {db}'); run('postgres', f'CREATE DATABASE {db}')
    for f in ['01_schema.sql', '02_functions.sql', '03_roles.sql', '04_seed_referensi.sql', '09_harga_cabang.sql']: run(db, f=D + f)
run('uji_vps', f=D + '05_seed_pusat.sql'); run('uji_vps', f=D + '05b_contoh_barang.sql')
run('uji_vps', f=D + '07_identitas_server.sql', var='cabang=PST'); run('uji_kpg', f=D + '07_identitas_server.sql', var='cabang=KPG')
sinkron('uji_kpg', 'KPG')

B = "(SELECT id FROM pos.barang WHERE kode='THN-A-1L')"
ADMIN = "(SELECT id FROM pos.pengguna WHERE username='adminkpg')"
KASIR = "(SELECT id FROM pos.pengguna WHERE username='yanti')"
KPG = "(SELECT id FROM pos.cabang WHERE kode='KPG')"
harga = lambda db: run(db, f"SELECT COALESCE((SELECT harga::int || ' ' || cabang_asal || CASE WHEN dihapus_pada IS NULL THEN '' ELSE ' DIHAPUS' END "
                           f"FROM pos.harga_jual WHERE barang_id={B} AND satuan='KLG' AND level_kode='ECER' AND cabang_id={KPG}), '-')")
eceran_kupang = lambda db: run(db, f"SELECT pos.fn_harga({B}, 'KLG', 'ECER', {KPG}, 1)::int")

print('1. Harga awal Thinner di Kupang = harga umum')
cek('harga di kasir Kupang', eceran_kupang('uji_kpg'), '30000')

print('2. Admin Kupang mengubah harga khusus Kupang dari BO toko (user database app_bo_toko)')
run('uji_kpg', f"SELECT pos.fn_simpan_harga_cabang({B}, 'KLG', 'ECER', 32000, {ADMIN})", peran='app_bo_toko')
cek('Kupang', harga('uji_kpg'), '32000 KPG')
cek('harga di kasir Kupang', eceran_kupang('uji_kpg'), '32000')
cek('sinkron Kupang (terima, kirim)', sinkron('uji_kpg', 'KPG'), (0, 1))
cek('VPS / Surabaya', harga('uji_vps'), '32000 KPG')

print('3. Kasir tanpa izin ditolak')
_, err = run('uji_kpg', f"SELECT pos.fn_simpan_harga_cabang({B}, 'KLG', 'ECER', 1000, {KASIR})", peran='app_bo_toko', gagal_ok=True)
cek('ditolak', 'tidak punya izin' in err, True)

print('4. Owner di Surabaya menimpa harga Kupang dari BO Pusat (user database app_backoffice, cara simpan BarangRepository)')
run('uji_vps', f"INSERT INTO pos.harga_jual (barang_id, satuan, level_kode, cabang_id, harga) VALUES ({B}, 'KLG', 'ECER', {KPG}, 33500) "
               f"ON CONFLICT (barang_id, satuan, level_kode, cabang_id) DO UPDATE SET harga = EXCLUDED.harga, dihapus_pada = NULL "
               f"WHERE pos.harga_jual.harga IS DISTINCT FROM EXCLUDED.harga OR pos.harga_jual.dihapus_pada IS NOT NULL", peran='app_backoffice')
cek('VPS', harga('uji_vps'), '33500 PST')
cek('sinkron Kupang (terima, kirim)', sinkron('uji_kpg', 'KPG'), (1, 0))
cek('Kupang', harga('uji_kpg'), '33500 PST')
cek('harga di kasir Kupang', eceran_kupang('uji_kpg'), '33500')

print('5. Kupang mengubah lagi -> menang lagi')
run('uji_kpg', f"SELECT pos.fn_simpan_harga_cabang({B}, 'KLG', 'ECER', 31000, {ADMIN})", peran='app_bo_toko')
cek('sinkron Kupang (terima, kirim)', sinkron('uji_kpg', 'KPG'), (0, 1))
cek('VPS', harga('uji_vps'), '31000 KPG')

print('6. Kupang menghapus harga khusus -> kembali ke harga umum di semua server')
run('uji_kpg', f"SELECT pos.fn_simpan_harga_cabang({B}, 'KLG', 'ECER', NULL, {ADMIN})", peran='app_bo_toko')
cek('sinkron Kupang (terima, kirim)', sinkron('uji_kpg', 'KPG'), (0, 1))
cek('VPS', harga('uji_vps'), '31000 KPG DIHAPUS')
cek('harga di kasir Kupang', eceran_kupang('uji_kpg'), '30000')

print('7. Harga khusus BARU dibuat bersamaan di Surabaya & Kupang (satuan DZ) -> ID sama, sinkron tidak macet')
run('uji_vps', f"INSERT INTO pos.harga_jual (barang_id, satuan, level_kode, cabang_id, harga) VALUES ({B}, 'DZ', 'ECER', {KPG}, 350000) "
               f"ON CONFLICT (barang_id, satuan, level_kode, cabang_id) DO UPDATE SET harga = EXCLUDED.harga, dihapus_pada = NULL", peran='app_backoffice')
run('uji_kpg', f"SELECT pos.fn_simpan_harga_cabang({B}, 'DZ', 'ECER', 352000, {ADMIN})", peran='app_bo_toko')
sinkron('uji_kpg', 'KPG')
ids = run('uji_vps', f"SELECT count(DISTINCT id) || ' baris ' || string_agg(harga::int::text, ',') FROM pos.harga_jual "
                     f"WHERE barang_id={B} AND satuan='DZ' AND cabang_id={KPG}")
cek('VPS punya satu baris', ids.split(' baris')[0], '1')

print('8. Harga UMUM tidak bisa diubah dari toko (app_bo_toko tidak punya hak UPDATE tabel)')
_, err = run('uji_kpg', f"UPDATE pos.harga_jual SET harga = 1 WHERE barang_id={B} AND cabang_id IS NULL", peran='app_bo_toko', gagal_ok=True)
cek('ditolak', 'permission denied' in err, True)

print('SEMUA UJI HARGA CABANG LULUS')
