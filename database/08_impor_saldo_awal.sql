-- =====================================================================
--  PosToko — Impor STOK AWAL dari file CSV (mis. hasil ekspor POSX / Excel)
--  Jalankan di SERVER TOKO (stok hanya boleh diubah di server pemiliknya), sebagai user postgres:
--
--     psql -U postgres -d postoko -v cabang=KPG -v file='C:/PosToko/stok_awal.csv' -f 08_impor_saldo_awal.sql
--
--  Format CSV (baris pertama judul, pemisah titik koma, angka pakai titik desimal atau tanpa desimal):
--     kode;qty;hpp
--     CTI-05-PTH;45;80000
--  qty dalam SATUAN DASAR barang, hpp = harga modal per satuan dasar (tanpa PPN).
--  Barang yang kodenya tidak dikenal dilaporkan dan dilewati. Barang yang SUDAH punya stok di cabang ini dilewati
--  (supaya tidak terimpor dua kali) — untuk koreksi pakai Stok Opname.
-- =====================================================================
SET search_path TO pos, public;
\set ON_ERROR_STOP on

CREATE TEMP TABLE impor_stok (kode text, qty numeric, hpp numeric);
-- (psql tidak mengganti variabel langsung di dalam \copy, jadi perintahnya disusun dulu)
\set salin '\\copy impor_stok FROM ' :'file' ' WITH (FORMAT csv, HEADER true, DELIMITER '';'')'
:salin

\echo '--- Kode yang TIDAK dikenal (dilewati):'
SELECT i.kode FROM impor_stok i LEFT JOIN barang b ON upper(b.kode) = upper(trim(i.kode)) WHERE b.id IS NULL;

\echo '--- Diposting sebagai SALDO_AWAL:'
SELECT b.kode, i.qty, i.hpp,
       fn_posting_stok(g.id, b.id, i.qty, 0, 'SALDO_AWAL', 'SALDO-AWAL', NULL, i.hpp) AS saldo
  FROM impor_stok i
  JOIN barang b ON upper(b.kode) = upper(trim(i.kode))
  JOIN cabang c ON c.kode = upper(:'cabang')
  JOIN gudang g ON g.cabang_id = c.id AND g.kode = 'UTAMA'
 WHERE i.qty > 0
   AND NOT EXISTS (SELECT 1 FROM stok_kartu k WHERE k.gudang_id = g.id AND k.barang_id = b.id);
