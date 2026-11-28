-- =====================================================================
--  PosToko — Data awal PUSAT: cabang, gudang, terminal, user, pengaturan
--  Jalankan HANYA di SATU database sumber master:
--    * normalnya di VPS, atau
--    * di server toko Kupang selama masa uji sebelum VPS siap (lihat docs/PANDUAN-PASANG-KUPANG.md).
--  Server lain mendapat data ini lewat sinkron.
--
--  ID cabang/gudang/terminal SENGAJA dibuat tetap (bukan acak) supaya sama di semua server
--  dan mudah ditulis di appsettings.json.
-- =====================================================================
SET search_path TO pos, public;

INSERT INTO cabang (id, kode, nama, alamat, is_pusat, cabang_asal) VALUES
  ('10000000-0000-4000-8000-000000000001', 'PST', 'Kantor Pusat Surabaya', 'Surabaya', true,  'PST'),
  ('10000000-0000-4000-8000-000000000002', 'BTN', 'Toko Betun',            'Betun, NTT', false, 'PST'),
  ('10000000-0000-4000-8000-000000000003', 'KPG', 'Toko Kupang',           'Kupang, NTT', false, 'PST');

INSERT INTO gudang (id, cabang_id, kode, nama, cabang_asal) VALUES
  ('20000000-0000-4000-8000-000000000002', '10000000-0000-4000-8000-000000000002', 'UTAMA', 'Gudang Utama Betun',  'PST'),
  ('20000000-0000-4000-8000-000000000003', '10000000-0000-4000-8000-000000000003', 'UTAMA', 'Gudang Utama Kupang', 'PST');

INSERT INTO terminal (id, cabang_id, gudang_id, kode, nama, cabang_asal) VALUES
  ('30000000-0000-4000-8000-000000000002', '10000000-0000-4000-8000-000000000002', '20000000-0000-4000-8000-000000000002', 'T01', 'Kasir 1', 'PST'),
  ('30000000-0000-4000-8000-000000000003', '10000000-0000-4000-8000-000000000003', '20000000-0000-4000-8000-000000000003', 'T01', 'Kasir 1', 'PST');

-- User aplikasi + PIN awal (WAJIB diganti di BO Pusat > User & Hak Akses sebelum dipakai sungguhan):
--   owner 1234 · adminbtn 1111 · maria 2222 · adminkpg 3333 · yanti 4444 · gudangbtn 5555 · budi 6666
INSERT INTO pengguna (username, nama, pin_hash, peran_kode, cabang_id, cabang_asal) VALUES
  ('owner',    'Owner',      'PBKDF2$100000$DYnkdUNifJP+cSO2vl9iKw==$FWdGJWuZeus21sHZ/RR++xYI150iKT9cLsce7bYKJEQ=', 'OWNER',  NULL, 'PST'),
  ('adminbtn', 'Admin BTN',  'PBKDF2$100000$phdZi39SEJgZCkX0FIFElw==$wmUfUh3SL4evrGFZ6XZCDYWGI8QR+JheNmdoDf+6rSA=', 'ADMIN',  '10000000-0000-4000-8000-000000000002', 'PST'),
  ('maria',    'Maria',      'PBKDF2$100000$pODj4AbFj3F+jQNyUpyfOA==$IQxGgDSHw0cWIAP9i6PuYsLr5g/yELI7RQuANeTxdFk=', 'KASIR',  '10000000-0000-4000-8000-000000000002', 'PST'),
  ('adminkpg', 'Admin KPG',  'PBKDF2$100000$puIVbIjbJ5DW4Mf0GdY6Vw==$bwdwSPWZ8MMHmzEqaupCkV598qCLUNboj0hpLSqlG9Y=', 'ADMIN',  '10000000-0000-4000-8000-000000000003', 'PST'),
  ('yanti',    'Yanti',      'PBKDF2$100000$KptMi8vZJe87aHwzjv+Wlg==$0IT1yFov1MdIc0dh9BbpF16wrIFkfW2M96k3zrguh/4=', 'KASIR',  '10000000-0000-4000-8000-000000000003', 'PST'),
  ('gudangbtn','Gudang BTN', 'PBKDF2$100000$Yd27P7Fks4cq1PhXHdJ+0A==$Ky+8D+Vm5e7hjBecCd86RaSNs/bFJDO1tREI09wrwwM=', 'GUDANG', '10000000-0000-4000-8000-000000000002', 'PST'),
  ('budi',     'Budi',       'PBKDF2$100000$A7jAD6igwFDTkMG0RY6+5g==$pveEESkencH/K/73TogeTPHJXLBKXbyEuYI4O8/2sz0=', 'SALES',  '10000000-0000-4000-8000-000000000002', 'PST');

-- Pengaturan default ---------------------------------------------------
INSERT INTO pengaturan (kunci, nilai, keterangan) VALUES
  ('stok_boleh_minus',        'false', 'Tolak penjualan jika stok tidak cukup'),
  ('boleh_jual_dibawah_hpp',  'false', 'Tolak harga jual di bawah HPP'),
  ('limit_kredit_wajib',      'true',  'Faktur kredit tidak boleh melewati limit pelanggan'),
  ('ppn_persen',              '11',    'Tarif PPN'),
  ('harga_termasuk_ppn',      'true',  'Harga jual eceran sudah termasuk PPN'),
  ('pkp',                     'true',  'Toko berstatus PKP (cetak PPN di nota)'),
  ('pembulatan_total',        '0',     'Pembulatan total nota kasir ke bawah (0 = tidak, 100 = ke Rp 100)'),
  ('nama_toko',               '"[NAMA TOKO]"', 'Nama toko di kop nota'),
  ('npwp',                    '""',    'NPWP toko'),
  ('catatan_kaki_struk',      '"Barang yang sudah dibeli tidak dapat ditukar/dikembalikan kecuali ada perjanjian."', 'Teks bawah struk'),
  ('catatan_kaki_faktur',     '"Barang yang sudah dibeli tidak dapat dikembalikan."', 'Teks bawah faktur'),
  ('rekening_bank',           '"[Bank] [No. rekening] a.n. [nama]"', 'Rekening pembayaran transfer di faktur');

INSERT INTO pengaturan (kunci, cabang_id, nilai, keterangan) VALUES
  ('alamat_toko', '10000000-0000-4000-8000-000000000002', '"[Alamat toko Betun]"', 'Alamat di kop nota'),
  ('telp_toko',   '10000000-0000-4000-8000-000000000002', '"[nomor]"', 'Telp/WA di kop nota'),
  ('alamat_toko', '10000000-0000-4000-8000-000000000003', '"[Alamat toko Kupang]"', 'Alamat di kop nota'),
  ('telp_toko',   '10000000-0000-4000-8000-000000000003', '"[nomor]"', 'Telp/WA di kop nota');
