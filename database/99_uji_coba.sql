-- =====================================================================
--  Skrip uji coba: menjalankan alur mockup dari awal sampai akhir.
--  Database percobaan (BUKAN produksi), urutan: 01, 02, 03, 04, 05, lalu 06 dua kali
--  (psql -v cabang=BTN ... dan psql -v cabang=KPG ...), baru file ini.
-- =====================================================================
SET search_path TO pos, public;
\set ON_ERROR_STOP on
\echo '--- 1. Harga & konversi satuan'
SELECT fn_harga(b.id, 'KLG', 'ECER', (SELECT id FROM cabang WHERE kode='BTN'), 1) AS klg_betun,
       fn_harga(b.id, 'KLG', 'ECER', (SELECT id FROM cabang WHERE kode='KPG'), 1) AS klg_kupang,
       fn_harga(b.id, 'KLG', 'ECER', (SELECT id FROM cabang WHERE kode='BTN'), 6) AS klg_beli6,
       fn_harga(b.id, 'CRT', 'GROSIR_A', (SELECT id FROM cabang WHERE kode='BTN'), 1) AS crt_grosir,
       fn_stok_teks(b.id, 45) AS teks_45, fn_stok_teks(b.id, 45, 'DZ') AS teks_45_dz
  FROM barang b WHERE kode = 'CTI-05-PTH';

\echo '--- 2. Nota kasir BTN (sesuai mockup): 1 CRT + 1 KLG cat, 2 kuas, 2 thinner, 10 amplas = 568.000'
DO $$
DECLARE v_id uuid; v_no text; c uuid; g uuid; t uuid;
BEGIN
    SELECT id INTO c FROM cabang WHERE kode='BTN';
    SELECT id INTO g FROM gudang WHERE cabang_id = c;
    SELECT id INTO t FROM terminal WHERE cabang_id = c;
    v_no := fn_no_dokumen('BTN', 'T01', '261127');
    INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, terminal_id, level_kode, cara_bayar,
                           subtotal, dpp, ppn, total, harga_termasuk_ppn, cabang_asal)
    VALUES (v_no, 'POS', c, g, t, 'ECER', 'TUNAI', 568000, 511712, 56288, 568000, true, 'BTN')
    RETURNING id INTO v_id;
    INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, jumlah, cabang_asal)
    SELECT v_id, x.urut, b.id, x.sat, bs.isi, x.qty, x.harga, x.qty * x.harga, 'BTN'
      FROM (VALUES (1,'CTI-05-PTH','CRT',1,375000), (2,'CTI-05-PTH','KLG',1,95000), (3,'KUS-3IN','PCS',2,9000),
                   (4,'THN-A-1L','KLG',2,30000), (5,'AMP-120','LBR',10,2000)) AS x(urut, kode, sat, qty, harga)
      JOIN barang b ON b.kode = x.kode JOIN barang_satuan bs ON bs.barang_id = b.id AND bs.satuan = x.sat;
    INSERT INTO penjualan_bayar (penjualan_id, metode, jumlah, cabang_asal) VALUES (v_id, 'TUNAI', 600000, 'BTN');
    PERFORM fn_selesaikan_penjualan(v_id);
    RAISE NOTICE 'Nota % selesai', v_no;
END $$;
SELECT kode, stok_teks, qty FROM v_stok WHERE cabang_kode='BTN' AND kode IN ('CTI-05-PTH','KUS-3IN','THN-A-1L','AMP-120') ORDER BY kode;

\echo '--- 3. Stok tidak cukup harus DITOLAK (jual 6 kuas, stok tinggal 3)'
DO $$
DECLARE v_id uuid; c uuid; g uuid;
BEGIN
    SELECT id INTO c FROM cabang WHERE kode='BTN'; SELECT id INTO g FROM gudang WHERE cabang_id = c;
    INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, level_kode, subtotal, dpp, ppn, total, cabang_asal)
    VALUES (fn_no_dokumen('BTN','T01','261127'), 'POS', c, g, 'ECER', 54000, 48649, 5351, 54000, 'BTN') RETURNING id INTO v_id;
    INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, jumlah, cabang_asal)
    SELECT v_id, 1, id, 'PCS', 1, 6, 9000, 54000, 'BTN' FROM barang WHERE kode='KUS-3IN';
    INSERT INTO penjualan_bayar (penjualan_id, metode, jumlah, cabang_asal) VALUES (v_id, 'TUNAI', 54000, 'BTN');
    BEGIN
        PERFORM fn_selesaikan_penjualan(v_id);
        RAISE EXCEPTION 'GAGAL UJI: seharusnya ditolak';
    EXCEPTION WHEN SQLSTATE 'P0001' THEN
        RAISE NOTICE 'OK ditolak: %', SQLERRM;
    END;
END $$;

\echo '--- 4. Faktur grosir kredit Toko Sinar Jaya (Grosir A, PPN 11% ditambahkan) = 5.673.210'
DO $$
DECLARE v_id uuid; c uuid; g uuid; p uuid;
BEGIN
    SELECT id INTO c FROM cabang WHERE kode='BTN'; SELECT id INTO g FROM gudang WHERE cabang_id = c;
    SELECT id INTO p FROM pelanggan WHERE kode='PLG-0001';
    INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, pelanggan_id, level_kode, cara_bayar, jatuh_tempo,
                           subtotal, dpp, ppn, total, harga_termasuk_ppn, cabang_asal)
    VALUES (fn_no_dokumen('BTN','FJ','2611'), 'FAKTUR', c, g, p, 'GROSIR_A', 'KREDIT', current_date + 30,
            5111000, 5111000, 562210, 5673210, false, 'BTN') RETURNING id INTO v_id;
    INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, jumlah, cabang_asal)
    SELECT v_id, x.urut, b.id, x.sat, bs.isi, x.qty, fn_harga(b.id, x.sat, 'GROSIR_A', c, x.qty),
           x.qty * fn_harga(b.id, x.sat, 'GROSIR_A', c, x.qty), 'BTN'
      FROM (VALUES (1,'CTI-05-PTH','CRT',5), (2,'CKB-01-PTH','DZ',2), (3,'THN-A-1L','KLG',12),
                   (4,'ROL-9IN','DZ',2), (5,'DMP-500','PCS',6)) AS x(urut, kode, sat, qty)
      JOIN barang b ON b.kode = x.kode JOIN barang_satuan bs ON bs.barang_id = b.id AND bs.satuan = x.sat;
    PERFORM fn_selesaikan_penjualan(v_id);
END $$;
SELECT no, total, (SELECT sum(jumlah) FROM penjualan_detail d WHERE d.penjualan_id = p.id) AS subtotal_detail
  FROM penjualan p WHERE jenis = 'FAKTUR';
SELECT no, total, dibayar, sisa FROM v_piutang;

\echo '--- 5. Mutasi BTN -> KPG: kirim 3 CRT cat, terima 3 CRT'
DO $$
DECLARE m uuid; md uuid; t uuid; gb uuid; gk uuid;
BEGIN
    SELECT g.id INTO gb FROM gudang g JOIN cabang c ON c.id=g.cabang_id WHERE c.kode='BTN';
    SELECT g.id INTO gk FROM gudang g JOIN cabang c ON c.id=g.cabang_id WHERE c.kode='KPG';
    INSERT INTO mutasi (no, dari_gudang_id, ke_gudang_id, kendaraan, sopir, cabang_asal)
    VALUES ('MT-2611-0007', gb, gk, '[No. polisi]', '[Sopir]', 'BTN') RETURNING id INTO m;
    INSERT INTO mutasi_detail (mutasi_id, barang_id, satuan, isi, qty_kirim, cabang_asal)
    SELECT m, id, 'CRT', 4, 3, 'BTN' FROM barang WHERE kode='CTI-05-PTH' RETURNING id INTO md;
    PERFORM fn_kirim_mutasi(m, NULL);
    -- di server Kupang:
    INSERT INTO mutasi_terima (mutasi_id, cabang_asal) VALUES (m, 'KPG') RETURNING id INTO t;
    INSERT INTO mutasi_terima_detail (mutasi_terima_id, mutasi_detail_id, qty_terima, cabang_asal) VALUES (t, md, 3, 'KPG');
    PERFORM fn_terima_mutasi(t);
END $$;
SELECT cabang_kode, kode, stok_teks, round(hpp) AS hpp FROM v_stok WHERE kode='CTI-05-PTH' ORDER BY cabang_kode;
SELECT no, status_gabungan FROM v_mutasi;

\echo '--- 6. Penerimaan barang: 10 CRT cat @ 320.000 -> stok +40 KLG, HPP rata-rata berubah'
DO $$
DECLARE v_id uuid; c uuid; g uuid;
BEGIN
    SELECT id INTO c FROM cabang WHERE kode='BTN'; SELECT id INTO g FROM gudang WHERE cabang_id = c;
    INSERT INTO pembelian (no, cabang_id, gudang_id, supplier_id, subtotal, ppn, total, cabang_asal)
    VALUES (fn_no_dokumen('BTN','BPB','2612'), c, g, (SELECT id FROM supplier LIMIT 1), 3200000, 352000, 3552000, 'BTN')
    RETURNING id INTO v_id;
    INSERT INTO pembelian_detail (pembelian_id, urut, barang_id, satuan, isi, qty, harga, jumlah, cabang_asal)
    SELECT v_id, 1, id, 'CRT', 4, 10, 320000, 3200000, 'BTN' FROM barang WHERE kode='CTI-05-PTH';
    PERFORM fn_selesaikan_pembelian(v_id);
END $$;
SELECT cabang_kode, stok_teks, qty, round(hpp) AS hpp FROM v_stok WHERE kode='CTI-05-PTH' AND cabang_kode='BTN';

\echo '--- 7. Kartu stok Cat Tembok di Betun'
SELECT jenis, qty_masuk, qty_keluar, saldo, ref_no FROM stok_kartu k JOIN barang b ON b.id=k.barang_id
 JOIN gudang g ON g.id=k.gudang_id JOIN cabang c ON c.id=g.cabang_id
 WHERE b.kode='CTI-05-PTH' AND c.kode='BTN' ORDER BY k.waktu, k.dibuat_pada;

\echo '--- 8. Ringkasan harian'
SELECT c.kode, h.jumlah_nota, h.omzet, round(h.laba_kotor) AS laba_kotor FROM v_penjualan_harian h JOIN cabang c ON c.id=h.cabang_id;
\echo 'SEMUA UJI SELESAI'
