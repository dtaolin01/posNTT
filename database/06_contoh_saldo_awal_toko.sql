-- =====================================================================
--  PosToko — CONTOH saldo awal stok di toko
--  Jalankan di server TOKO setelah sinkron pertama (data barang & gudang sudah ada).
--  Untuk data asli: pakai fitur Impor / Stok Opname di back office.
--  Baris di bawah hanya memposting gudang milik cabang server ini.
-- =====================================================================
SET search_path TO pos, public;

-- Saldo awal stok contoh (HPP per satuan dasar)
SELECT fn_posting_stok(g.id, b.id, v.qty, 0, 'SALDO_AWAL', 'SALDO-AWAL', NULL, v.hpp)
  FROM (VALUES
    ('BTN','CTI-05-PTH', 45, 80000), ('KPG','CTI-05-PTH', 18, 80500),
    ('BTN','CKB-01-PTH', 60, 75000), ('BTN','THN-A-1L', 40, 25000),
    ('BTN','ROL-9IN', 24, 27000),    ('BTN','KUS-3IN', 5, 6700),
    ('BTN','DMP-500', 15, 27000),    ('BTN','AMP-120', 300, 1400)
  ) AS v(cab, kode, qty, hpp)
  JOIN cabang c ON c.kode = v.cab JOIN gudang g ON g.cabang_id = c.id JOIN barang b ON b.kode = v.kode
 WHERE c.kode = :'cabang';   -- jalankan: psql -v cabang=BTN -f 06_contoh_saldo_awal_toko.sql
