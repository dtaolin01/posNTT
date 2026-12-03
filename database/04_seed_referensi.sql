-- =====================================================================
--  PosToko — Data REFERENSI (satuan, level harga, peran, izin)
--  Jalankan di SEMUA server (VPS dan setiap server toko), karena tabel ini tidak disinkron.
-- =====================================================================
SET search_path TO pos, public;

-- Satuan & level harga ------------------------------------------------
INSERT INTO satuan (kode, nama) VALUES
  ('KLG','Kaleng'), ('CRT','Karton'), ('DZ','Lusin'), ('PCS','Pcs'), ('LBR','Lembar'),
  ('PAK','Pak'), ('PIL','Pail'), ('SAK','Sak'), ('BTL','Botol'), ('KG','Kilogram'), ('M','Meter');
-- Satuan yang dipakai data ISX Toko Lasiana (Kupang). Harus ada di SEMUA server sebelum barang tersinkron.
INSERT INTO satuan (kode, nama) VALUES
  ('BJ','Biji'), ('BTG','Batang'), ('DOS','Dos'), ('EMBER','Ember'), ('IKAT','Ikat'), ('KARUNG','Karung'),
  ('KLNG','Kaleng'), ('KTK','Kotak'), ('LEMBAR','Lembar'), ('METER','Meter'), ('PAIL','Pail'), ('PETI','Peti'),
  ('PSG','Pasang'), ('ROL','Rol'), ('ZAK','Zak'), ('ZET','Set')
ON CONFLICT (kode) DO NOTHING;

INSERT INTO level_harga (kode, nama, urutan) VALUES
  ('ECER','Eceran',1), ('GROSIR_A','Grosir A',2), ('GROSIR_B','Grosir B',3);

-- Peran & hak akses (sesuai layar "User & Hak Akses") -------------------
INSERT INTO peran (kode, nama) VALUES
  ('OWNER','Owner'), ('ADMIN','Admin Cabang'), ('KASIR','Kasir'), ('GUDANG','Gudang'), ('SALES','Sales');

INSERT INTO izin (kode, nama, kelompok) VALUES
  ('KASIR_JUAL',        'Jual di kasir',                    'Kasir'),
  ('KASIR_DISKON',      'Diskon manual di kasir',           'Kasir'),
  ('KASIR_HAPUS_ITEM',  'Hapus item / batal nota',          'Kasir'),
  ('RETUR_JUAL',        'Retur penjualan',                  'Penjualan'),
  ('FAKTUR_BUAT',       'Buat faktur grosir',               'Penjualan'),
  ('HARGA_UBAH',        'Ubah harga jual',                  'Master'),
  ('LIHAT_HPP',         'Lihat HPP & laba',                 'Laporan'),
  ('STOK_TERIMA_MUTASI','Penerimaan barang & mutasi',       'Stok'),
  ('OPNAME_POSTING',    'Posting stok opname',              'Stok'),
  ('LAPORAN_SEMUA',     'Lihat laporan semua cabang',       'Laporan'),
  ('ADMIN_SISTEM',      'Kelola user & pengaturan',         'Sistem');

INSERT INTO peran_izin (peran_kode, izin_kode, mode)
SELECT p.kode, i.kode,
       CASE
         WHEN p.kode = 'OWNER' THEN 'YA'
         WHEN p.kode = 'ADMIN'  AND i.kode IN ('KASIR_JUAL','KASIR_DISKON','KASIR_HAPUS_ITEM','RETUR_JUAL','FAKTUR_BUAT','STOK_TERIMA_MUTASI') THEN 'YA'
         WHEN p.kode = 'KASIR'  AND i.kode = 'KASIR_JUAL' THEN 'YA'
         WHEN p.kode = 'KASIR'  AND i.kode IN ('KASIR_DISKON','KASIR_HAPUS_ITEM','RETUR_JUAL') THEN 'SPV'
         WHEN p.kode = 'GUDANG' AND i.kode = 'STOK_TERIMA_MUTASI' THEN 'YA'
         WHEN p.kode = 'SALES'  AND i.kode = 'FAKTUR_BUAT' THEN 'YA'
         ELSE 'TIDAK'
       END
  FROM peran p CROSS JOIN izin i;

