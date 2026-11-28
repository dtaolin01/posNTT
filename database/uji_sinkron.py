"""
Uji algoritma sinkron (sama dengan PosToko.Sync/Sinkronisasi.cs) memakai 3 database: vps, btn, kpg.
Butuh: Python 3 dan psql. Atur koneksi lewat variabel PSQL di bawah.
Jalankan: python uji_sinkron.py   (MENGHAPUS & membuat ulang database vps, btn, kpg!)
"""
import subprocess, json, sys, os, tempfile
# Sesuaikan host/port/user dengan PostgreSQL percobaan Anda (mis. '-h', 'localhost', '-p', '5432')
PSQL = ['psql', '-h', 'localhost', '-p', '5432', '-U', 'postgres', '-v', 'ON_ERROR_STOP=1', '-q', '-At']
D = os.path.dirname(os.path.abspath(__file__)) + os.sep

def run(db, sql=None, f=None, var=None):
    cmd = PSQL + ([f'-v', var] if var else []) + (['-f', f] if f else ['-c', sql]) + [db]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode: print('ERR', db, (sql or f)[:200], r.stderr); sys.exit(1)
    return r.stdout.strip()

MASTER = ['cabang','gudang','terminal','kategori','merek','supplier','barang','barang_satuan','harga_jual',
          'harga_bertingkat','salesman','pelanggan','pengguna','pengaturan']
TRANSAKSI = ['stok','stok_kartu','shift_kasir','kas','pesanan_jual','pesanan_jual_detail','penjualan','penjualan_detail',
             'penjualan_bayar','pesanan_beli','pesanan_beli_detail','pembelian','pembelian_detail','retur','retur_detail',
             'pembayaran','pembayaran_alokasi','mutasi','mutasi_detail','mutasi_terima','mutasi_terima_detail',
             'opname','opname_detail','log_aktivitas']
SEMUA = MASTER + TRANSAKSI
ANTAR_CABANG = {'mutasi','mutasi_detail','mutasi_terima','mutasi_terima_detail','pelanggan'}

def meta(db, t):
    cols = run(db, f"SELECT string_agg(column_name, ',' ORDER BY ordinal_position) FROM information_schema.columns "
                   f"WHERE table_schema='pos' AND table_name='{t}' AND column_name<>'rev' AND is_generated='NEVER'").split(',')
    pk = run(db, f"SELECT string_agg(a.attname, ',') FROM pg_index i JOIN pg_attribute a ON a.attrelid=i.indrelid "
                 f"AND a.attnum = ANY(i.indkey) WHERE i.indrelid='pos.{t}'::regclass AND i.indisprimary").split(',')
    return cols, pk

def upsert_sql(t, cols, pk):
    c = ', '.join(cols)
    upd = ', '.join(f'{x} = EXCLUDED.{x}' for x in cols if x not in pk)
    return (f"INSERT INTO pos.{t} ({c}) SELECT {c} FROM jsonb_populate_record(NULL::pos.{t}, $J$%s$J$::jsonb) "
            f"ON CONFLICT ({', '.join(pk)}) DO UPDATE SET {upd}")

def last(db, tujuan, arah, t):
    v = run(db, f"SELECT rev_terakhir FROM pos.sync_status WHERE tujuan='{tujuan}' AND arah='{arah}' AND tabel='{t}'")
    return int(v or 0)

def set_last(db, tujuan, arah, t, rev):
    run(db, f"INSERT INTO pos.sync_status VALUES ('{tujuan}','{arah}','{t}',{rev},now()) "
            f"ON CONFLICT (tujuan, arah, tabel) DO UPDATE SET rev_terakhir = {rev}, waktu = now()")

def salin(src, dst, t, filt, status_db, tujuan, arah):
    n0 = last(status_db, tujuan, arah, t)
    out = run(src, f"SELECT json_build_object('rev', rev, 'row', row_to_json(x))::text FROM pos.{t} x "
                   f"WHERE rev > {n0} AND {filt} ORDER BY rev")
    if not out: return 0
    cols, pk = meta(dst, t); tpl = upsert_sql(t, cols, pk)
    rows = [json.loads(l) for l in out.splitlines()]
    sql = 'BEGIN;\n' + ';\n'.join(tpl % json.dumps(r['row']) for r in rows) + ';\nCOMMIT;'
    tmp = os.path.join(tempfile.gettempdir(), 'up.sql')
    open(tmp, 'w', encoding='utf-8').write(sql); run(dst, f=tmp)
    set_last(status_db, tujuan, arah, t, max(r['rev'] for r in rows))
    return len(rows)

def kirim(toko_db, kode):
    tot = sum(salin(toko_db, 'vps', t, f"cabang_asal = '{kode}'", toko_db, 'VPS', 'KIRIM') for t in SEMUA)
    print(f'  {kode} -> VPS: {tot} baris')

def terima(toko_db, kode):
    tot = 0
    for t in SEMUA:
        if t in MASTER or t in ANTAR_CABANG:
            tot += salin('vps', toko_db, t, f"cabang_asal <> '{kode}'", toko_db, 'VPS', 'TERIMA')
    print(f'  VPS -> {kode}: {tot} baris')

# ---------------- skenario ----------------
for db in ['vps', 'btn', 'kpg']:
    subprocess.run(PSQL[:-2] + ['-q', '-c', f'DROP DATABASE IF EXISTS {db}', 'postgres'], capture_output=True)
    run('postgres', f'CREATE DATABASE {db}')
    for f in ['01_schema.sql', '02_functions.sql', '03_roles.sql', '04_seed_referensi.sql']: run(db, f=D + f)
run('vps', f=D + '05_seed_pusat.sql'); run('vps', f=D + '05b_contoh_barang.sql')
print('1. sinkron pertama: master turun ke toko'); terima('btn', 'BTN'); terima('kpg', 'KPG')
run('btn', f=D + '06_contoh_saldo_awal_toko.sql', var='cabang=BTN')
run('kpg', f=D + '06_contoh_saldo_awal_toko.sql', var='cabang=KPG')
print('   stok BTN:', run('btn', "SELECT string_agg(kode||'='||stok_teks, ', ') FROM pos.v_stok WHERE cabang_kode='BTN' AND kode LIKE 'CTI%'"))

print('2. BTN jual & kirim mutasi 3 CRT ke KPG')
run('btn', """SET search_path TO pos;
DO $$ DECLARE m uuid; c uuid; g uuid; t uuid; v uuid; BEGIN
  SELECT id INTO c FROM cabang WHERE kode='BTN'; SELECT id INTO g FROM gudang WHERE cabang_id=c; SELECT id INTO t FROM terminal WHERE cabang_id=c;
  INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, terminal_id, level_kode, subtotal, dpp, ppn, total, cabang_asal)
  VALUES (fn_no_dokumen('BTN','T01','261127'),'POS',c,g,t,'ECER',375000,337838,37162,375000,'BTN') RETURNING id INTO v;
  INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, jumlah, cabang_asal)
  SELECT v,1,id,'CRT',4,1,375000,375000,'BTN' FROM barang WHERE kode='CTI-05-PTH';
  INSERT INTO penjualan_bayar (penjualan_id, metode, jumlah, cabang_asal) VALUES (v,'TUNAI',400000,'BTN');
  PERFORM fn_selesaikan_penjualan(v);
  INSERT INTO mutasi (no, dari_gudang_id, ke_gudang_id, cabang_asal)
  VALUES ('MT-2611-0007', g, (SELECT gg.id FROM gudang gg JOIN cabang cc ON cc.id=gg.cabang_id WHERE cc.kode='KPG'), 'BTN') RETURNING id INTO m;
  INSERT INTO mutasi_detail (mutasi_id, barang_id, satuan, isi, qty_kirim, cabang_asal)
  SELECT m, id, 'CRT', 4, 3, 'BTN' FROM barang WHERE kode='CTI-05-PTH';
  PERFORM fn_kirim_mutasi(m, NULL);
END $$;""")
kirim('btn', 'BTN'); terima('kpg', 'KPG')
print('   KPG melihat mutasi:', run('kpg', "SELECT no||' '||status_gabungan FROM pos.v_mutasi"))

print('3. KPG terima mutasi')
run('kpg', """SET search_path TO pos;
DO $$ DECLARE t uuid; BEGIN
  INSERT INTO mutasi_terima (mutasi_id, cabang_asal) SELECT id, 'KPG' FROM mutasi WHERE no='MT-2611-0007' RETURNING id INTO t;
  INSERT INTO mutasi_terima_detail (mutasi_terima_id, mutasi_detail_id, qty_terima, cabang_asal)
  SELECT t, md.id, 3, 'KPG' FROM mutasi_detail md JOIN mutasi m ON m.id=md.mutasi_id WHERE m.no='MT-2611-0007';
  PERFORM fn_terima_mutasi(t);
END $$;""")
kirim('kpg', 'KPG'); terima('btn', 'BTN')
print('   BTN melihat mutasi:', run('btn', "SELECT no||' '||status_gabungan FROM pos.v_mutasi"))
print('4. VPS (Surabaya) melihat semua cabang:')
print('  ', run('vps', "SELECT string_agg(cabang_kode||' '||kode||'='||stok_teks||' hpp '||round(hpp), ' | ' ORDER BY cabang_kode) FROM pos.v_stok WHERE kode='CTI-05-PTH'"))
print('  ', run('vps', "SELECT string_agg(c.kode||' nota '||jumlah_nota||' omzet '||omzet, ' | ') FROM pos.v_penjualan_harian h JOIN pos.cabang c ON c.id=h.cabang_id"))
print('5. Owner ubah harga di VPS -> turun ke BTN')
run('vps', "UPDATE pos.harga_jual SET harga = 99000 WHERE level_kode='ECER' AND satuan='KLG' AND cabang_id IS NULL AND barang_id=(SELECT id FROM pos.barang WHERE kode='CTI-05-PTH')")
terima('btn', 'BTN')
print('   harga KLG di BTN:', run('btn', "SELECT pos.fn_harga(id,'KLG','ECER',(SELECT id FROM pos.cabang WHERE kode='BTN'),1) FROM pos.barang WHERE kode='CTI-05-PTH'"))
print('6. Sinkron ulang tanpa perubahan (harus 0):'); kirim('btn', 'BTN'); terima('btn', 'BTN')
