"""
Langkah 2 impor ISX: dari isx.db (hasil muat_dump.py) buat file SQL siap jalan + laporan.

    python3 buat_impor.py isx.db keluaran/

Hasil di folder keluaran/:
  1_satuan_SEMUA_SERVER.sql   satuan baru (ZAK, BTG, ...). Tabel satuan TIDAK disinkron, jadi jalankan
                              di VPS DAN di setiap server toko (Kupang, Betun) SEBELUM file 2.
  2_master_VPS.sql            kategori, supplier, barang, satuan per barang, harga jual. Jalankan di VPS saja;
                              toko menerima lewat sinkron. Barang/harga/pelanggan CONTOH dinonaktifkan (soft delete).
  stok_awal_KPG.csv           kode;qty;hpp untuk 08_impor_saldo_awal.sql — qty DIKOSONGKAN, isi dari hitung fisik.
  laporan.md                  ringkasan + daftar data ISX yang perlu dicek manual.

Aman dijalankan ulang: ID dibuat tetap dari ID ISX (uuid5), semua INSERT memakai ON CONFLICT ... DO UPDATE.
"""
import csv, os, sqlite3, sys, uuid
from collections import Counter, defaultdict
from decimal import Decimal, ROUND_HALF_UP

db = sqlite3.connect(sys.argv[1])
out = sys.argv[2] if len(sys.argv) > 2 else 'keluaran'
os.makedirs(out, exist_ok=True)
NS = uuid.UUID('6f1d1c5e-2a7b-4c3e-9d0a-5b6e7f809a1b')
uid = lambda jenis, pk: str(uuid.uuid5(NS, f'isx:{jenis}:{pk.strip()}'))
D = lambda v: Decimal(str(v or 0).strip() or '0')
T = lambda v: (v or '').strip()
q = lambda s: 'NULL' if s is None else "'" + str(s).replace("'", "''") + "'"
rows = lambda sql: db.execute(sql).fetchall()

# ------------------------------------------------------------------ baca ISX
unit = {pk: T(d).upper() for pk, d in rows('select cUNIpk, cUNIdesc from unit')}
grup = {pk: T(d) for pk, d in rows('select cGRPpk, cGRPdesc from stockgroup')}
pemakaian = Counter({T(k).upper(): n for k, n in rows('select cIVDcode, count(*) from invoicedetail group by 1')})
terakhir = dict(rows("""select d.cIVDfkSTK, max(i.dINVdate) from invoicedetail d
                        join invoice i on i.cINVpk = d.cIVDfkINV where i.cINVspecial = 'PS' group by 1"""))

harga_akhir = {}
for kode, tgl, harga in rows("""select upper(trim(d.cIVDcode)), i.dINVdate, d.nIVDprice from invoicedetail d
        join invoice i on i.cINVpk = d.cIVDfkINV
        where i.cINVspecial = 'PS' and i.dINVdate >= '2025-01-01' and d.nIVDprice > 0 order by i.dINVdate, d.nIVDorder"""):
    harga_akhir[kode] = (tgl, D(harga))
ent = rows("""select cENTpk, cENTdesc, cENTcode, cENTadd1, nENTsupp, nENTcust, nENTterm, cENTspecial
              from entity""")
supplier = {}
for pk, nama, kode, alamat, supp, cust, term, special in ent:
    if T(special) or T(nama).upper() == 'STOCK' or int(supp or 0) != 1:   # entitas sistem ISX (awal/opname/...) dilewati
        continue
    supplier[pk] = dict(id=uid('sup', pk), kode=('ISX-' + T(kode))[:20], nama=T(nama), alamat=T(alamat) or None, tempo=int(term or 0))
pelanggan_isx = [T(n) for pk, n, k, a, s, c, t, sp in ent if int(c or 0) == 1 and not T(sp)]

barang, cek = [], defaultdict(list)
detail = defaultdict(list)
for r in rows('select cSTDfkSTK, cSTDfkUNI, nSTDfactor, cSTDcode, nSTDprice from stockdetail'):
    detail[r[0]].append(dict(sat=unit.get(r[1], '?'), isi=D(r[2]), kode=T(r[3]).upper(), harga=D(r[4])))

for pk, nama, fkgrp, fkent, ppn, pokok, beli in rows(
        'select cSTKpk, cSTKdesc, cSTKfkGRP, cSTKfkENT, nSTKPPN, nstkpokok, nSTKbuy from stock order by cSTKdesc'):
    nama = T(nama); us = detail[pk]
    for u in [u for u in us if u['isi'] <= 0]:
        cek['Satuan dengan isi 0 di ISX (DILEWATI)'].append(f"{nama} — {u['sat']} ({u['kode']})")
    us = [u for u in us if u['isi'] > 0]
    dasar_kand = [u for u in us if u['isi'] == 1]
    # satuan dasar: isi 1, utamakan yang punya harga lalu yang paling sering terjual
    dasar = sorted(dasar_kand, key=lambda u: (u['harga'] > 0, pemakaian[u['kode']]), reverse=True)[0]
    sisa, satuan = [], [dict(dasar, barcode=None)]
    for u in us:
        if u is dasar: continue
        if u['sat'] == dasar['sat'] or any(u['sat'] == s['sat'] for s in satuan):
            cek['Satuan kembar dalam satu barang (DILEWATI)'].append(f"{nama} — {u['sat']} ({u['kode']})")
            continue
        if u['isi'] == 1:
            cek['Dua satuan berisi 1 (dipertahankan, cek konversinya)'].append(
                f"{nama} — dasar {dasar['sat']}, juga {u['sat']} isi 1 ({u['kode']})")
        satuan.append(dict(u, barcode=u['kode']))
    for s in satuan:   # harga 0 di master ISX tapi masih terjual sejak 2025 -> pakai harga penjualan terakhir
        if s['harga'] <= 0 and s['kode'] in harga_akhir:
            s['harga'] = harga_akhir[s['kode']][1]
            cek['Harga diambil dari penjualan terakhir (harga master ISX 0) — cek ulang'].append(
                f"{nama} — {s['sat']} {s['harga']:,.0f} (terjual {harga_akhir[s['kode']][0]})")
    harga_ada = [s for s in satuan if s['harga'] > 0]
    if not harga_ada:
        cek['Barang TANPA harga jual — diimpor NONAKTIF (isi harga lalu aktifkan di BO Pusat)'].append(f"{nama} ({dasar['kode']}), terakhir terjual {terakhir.get(pk) or 'belum pernah'}")
    hpp = D(pokok) if D(pokok) > 0 else D(beli)
    if hpp > 0 and dasar['harga'] > 0 and hpp > dasar['harga']:
        cek['HPP ISX lebih besar dari harga jual satuan dasar (HPP dikosongkan di CSV)'].append(
            f"{nama} — HPP {hpp:,.0f} vs harga {dasar['sat']} {dasar['harga']:,.0f}")
        hpp = Decimal(0)
    barang.append(dict(id=uid('stk', pk), kode=dasar['kode'][:30], nama=nama[:200], kategori=grup.get(fkgrp),
                       supplier=supplier.get(fkent, {}).get('id'), dasar=dasar['sat'], ppn=int(ppn or 0) == 1,
                       satuan=satuan, hpp=hpp, terakhir=terakhir.get(pk), aktif=bool(harga_ada)))

semua_sat = sorted({s['sat'] for b in barang for s in b['satuan']})
kategori = sorted({b['kategori'] for b in barang if b['kategori']})

# ------------------------------------------------------------------ 1. satuan (semua server)
with open(f'{out}/1_satuan_SEMUA_SERVER.sql', 'w', encoding='utf-8') as f:
    f.write("-- Satuan dari ISX. Jalankan di VPS DAN setiap server toko SEBELUM 2_master_VPS.sql (tabel satuan tidak disinkron).\n")
    f.write("SET search_path TO pos, public;\n\\set ON_ERROR_STOP on\n")
    f.write('INSERT INTO satuan (kode, nama) VALUES\n  ' +
            ',\n  '.join(f"({q(s)}, {q(s.title())})" for s in semua_sat) + '\nON CONFLICT (kode) DO NOTHING;\n')

# ------------------------------------------------------------------ 2. master (VPS)
L = []
w = L.append
w("-- Impor master dari ISX (Toko Lasiana). Jalankan di VPS (database sumber master) sebagai postgres:")
w("--   psql -d postoko -v ON_ERROR_STOP=1 -f 2_master_VPS.sql")
w("SET search_path TO pos, public;\n\\set ON_ERROR_STOP on\nBEGIN;")
w("-- Pastikan satuan sudah ada (file 1).")
w("DO $$ BEGIN IF (SELECT count(*) FROM satuan WHERE kode IN (" + ','.join(q(s) for s in semua_sat) + f")) < {len(semua_sat)} THEN")
w("  RAISE EXCEPTION 'Jalankan 1_satuan_SEMUA_SERVER.sql dulu'; END IF; END $$;")

w("\n-- Nonaktifkan data CONTOH (barang, harga, satuan, pelanggan, supplier, salesman, kategori, merek). Soft delete = ikut tersinkron ke toko.")
ids = ','.join(q(b['id']) for b in barang)
w(f"CREATE TEMP TABLE impor_id (id uuid PRIMARY KEY) ON COMMIT DROP;\nINSERT INTO impor_id VALUES {','.join('(' + q(b['id']) + ')' for b in barang)};")
w("UPDATE harga_bertingkat SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND barang_id NOT IN (SELECT id FROM impor_id);")
w("UPDATE harga_jual       SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND barang_id NOT IN (SELECT id FROM impor_id);")
w("UPDATE barang_satuan    SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND barang_id NOT IN (SELECT id FROM impor_id);")
w("UPDATE barang SET aktif = false, dihapus_pada = now() WHERE dihapus_pada IS NULL AND id NOT IN (SELECT id FROM impor_id);")
w("UPDATE pelanggan SET aktif = false, dihapus_pada = now() WHERE dihapus_pada IS NULL AND kode IN ('PLG-0001','PLG-0002','PLG-0003');")
w("UPDATE salesman  SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND nama = 'Budi';")
w("UPDATE supplier  SET aktif = false, dihapus_pada = now() WHERE dihapus_pada IS NULL AND kode = 'SUP-001';")
w("UPDATE kategori  SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND nama IN ('Cat Tembok','Cat Kayu','Pelarut','Alat Cat','Dempul');")
w("UPDATE merek     SET dihapus_pada = now() WHERE dihapus_pada IS NULL AND nama IN ('[Merek A]','[Merek B]');")

w("\n-- Kategori")
w("INSERT INTO kategori (id, nama) VALUES\n  " + ',\n  '.join(f"({q(uid('grp', k))}, {q(k)})" for k in kategori) +
  "\nON CONFLICT (nama) DO UPDATE SET dihapus_pada = NULL, diubah_pada = now();")
w("\n-- Supplier")
w("INSERT INTO supplier (id, kode, nama, alamat, tempo_hari) VALUES\n  " +
  ',\n  '.join(f"({q(s['id'])}, {q(s['kode'])}, {q(s['nama'])}, {q(s['alamat'])}, {s['tempo']})" for s in supplier.values()) +
  "\nON CONFLICT (kode) DO UPDATE SET nama = EXCLUDED.nama, alamat = EXCLUDED.alamat, aktif = true, dihapus_pada = NULL, diubah_pada = now();")

w("\n-- Barang")
nilai = []
for b in barang:
    kat = f"(SELECT id FROM kategori WHERE nama = {q(b['kategori'])})" if b['kategori'] else 'NULL'
    nilai.append(f"({q(b['id'])}, {q(b['kode'])}, {q(b['nama'])}, {kat}, {q(b['supplier'])}::uuid, {q(b['dasar'])}, {str(b['ppn']).lower()}, {str(b['aktif']).lower()})")
w("INSERT INTO barang (id, kode, nama, kategori_id, supplier_id, satuan_dasar, kena_ppn, aktif) VALUES\n  " + ',\n  '.join(nilai) +
  "\nON CONFLICT (id) DO UPDATE SET kode = EXCLUDED.kode, nama = EXCLUDED.nama, kategori_id = EXCLUDED.kategori_id,"
  " supplier_id = EXCLUDED.supplier_id, satuan_dasar = EXCLUDED.satuan_dasar, kena_ppn = EXCLUDED.kena_ppn,"
  " aktif = EXCLUDED.aktif, dihapus_pada = NULL, diubah_pada = now();")

w("\n-- Satuan per barang (kode ISX satuan non-dasar disimpan sebagai barcode, jadi bisa diketik/scan di kasir)")
nilai = [f"({q(uid('std', b['id'] + s['sat']))}, {q(b['id'])}, {q(s['sat'])}, {s['isi']}, {q(s['barcode'])}, {str(s['harga'] > 0 or s is b['satuan'][0]).lower()})"
         for b in barang for s in b['satuan']]
w("INSERT INTO barang_satuan (id, barang_id, satuan, isi, barcode, bisa_jual) VALUES\n  " + ',\n  '.join(nilai) +
  "\nON CONFLICT (barang_id, satuan) DO UPDATE SET isi = EXCLUDED.isi, barcode = EXCLUDED.barcode, bisa_jual = EXCLUDED.bisa_jual,"
  " dihapus_pada = NULL, diubah_pada = now();")

w("\n-- Harga jual ECER umum (semua cabang). ISX hanya punya satu harga per satuan.")
nilai = [f"({q(uid('hrg', b['id'] + s['sat']))}, {q(b['id'])}, {q(s['sat'])}, 'ECER', {s['harga'].quantize(Decimal('1'), ROUND_HALF_UP)})"
         for b in barang for s in b['satuan'] if s['harga'] > 0]
w("INSERT INTO harga_jual (id, barang_id, satuan, level_kode, harga) VALUES\n  " + ',\n  '.join(nilai) +
  "\nON CONFLICT (barang_id, satuan, level_kode, cabang_id) DO UPDATE SET harga = EXCLUDED.harga, dihapus_pada = NULL, diubah_pada = now();")

w("\n-- Ringkasan")
w("SELECT (SELECT count(*) FROM barang WHERE dihapus_pada IS NULL) AS barang,"
  " (SELECT count(*) FROM barang_satuan WHERE dihapus_pada IS NULL) AS satuan,"
  " (SELECT count(*) FROM harga_jual WHERE dihapus_pada IS NULL) AS harga,"
  " (SELECT count(*) FROM supplier WHERE dihapus_pada IS NULL) AS supplier,"
  " (SELECT count(*) FROM kategori WHERE dihapus_pada IS NULL) AS kategori;")
w("COMMIT;")
open(f'{out}/2_master_VPS.sql', 'w', encoding='utf-8').write('\n'.join(L) + '\n')

# ------------------------------------------------------------------ stok awal (template)
with open(f'{out}/stok_awal_KPG.csv', 'w', newline='', encoding='utf-8') as f:
    c = csv.writer(f, delimiter=';'); c.writerow(['kode', 'qty', 'hpp'])
    for b in barang:
        c.writerow([b['kode'], '', f"{b['hpp']:.2f}" if b['hpp'] > 0 else ''])
with open(f'{out}/daftar_hitung_stok_KPG.csv', 'w', newline='', encoding='utf-8-sig') as f:
    c = csv.writer(f, delimiter=';'); c.writerow(['kategori', 'kode', 'nama', 'satuan_dasar', 'satuan_lain', 'qty_fisik_dalam_satuan_dasar'])
    for b in sorted(barang, key=lambda b: (b['kategori'] or '', b['nama'])):
        c.writerow([b['kategori'] or '', b['kode'], b['nama'], b['dasar'],
                    ', '.join(f"{s['sat']}={s['isi']:g}" for s in b['satuan'][1:]), ''])

# ------------------------------------------------------------------ laporan
n_sat = sum(len(b['satuan']) for b in barang); n_hrg = sum(1 for b in barang for s in b['satuan'] if s['harga'] > 0)
R = [f"# Laporan impor ISX (Toko Lasiana)\n",
     f"| Data | Jumlah |\n|---|---|",
     f"| Barang | {len(barang)} (aktif {sum(b['aktif'] for b in barang)}, nonaktif tanpa harga {sum(not b['aktif'] for b in barang)}) |", f"| Barang dengan lebih dari 1 satuan | {sum(len(b['satuan']) > 1 for b in barang)} |",
     f"| Satuan per barang | {n_sat} |", f"| Harga jual (ECER) | {n_hrg} |",
     f"| Kategori | {len(kategori)} |", f"| Supplier | {len(supplier)} |",
     f"| Satuan baru (ditambah ke tabel satuan) | {', '.join(semua_sat)} |",
     f"| Barang ditandai kena PPN (ISX nSTKPPN=1) | {sum(b['ppn'] for b in barang)} |",
     f"| Barang dengan HPP dari ISX | {sum(b['hpp'] > 0 for b in barang)} |",
     f"| Barang tidak terjual sejak 2025 | {sum(1 for b in barang if not b['terakhir'] or b['terakhir'] < '2025-01-01')} |",
     "", f"Pelanggan ISX yang TIDAK diimpor (bukan pelanggan kredit, semua penjualan ISX tunai): {', '.join(pelanggan_isx)}",
     "", "Stok & piutang TIDAK diimpor: stok ISX tidak akurat (pembelian tidak dicatat sejak 2021, 600+ barang minus), "
         "tidak ada penjualan kredit. Stok awal diisi dari hitung fisik (stok_awal_KPG.csv).", ""]
for judul, isi in cek.items():
    R.append(f"\n## {judul} ({len(isi)})\n")
    R += [f"- {x}" for x in isi]
open(f'{out}/laporan.md', 'w', encoding='utf-8').write('\n'.join(R) + '\n')
print('\n'.join(R[:16]))
for judul, isi in cek.items(): print(f'{judul}: {len(isi)}')
