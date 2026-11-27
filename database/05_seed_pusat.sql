-- =====================================================================
--  PosToko — Data awal PUSAT + CONTOH (sesuai mockup)
--  Jalankan HANYA di VPS (server pusat). Server toko mendapat data ini lewat sinkron pertama.
--  Ganti/hapus data contoh sebelum dipakai sungguhan.
-- =====================================================================
SET search_path TO pos, public;

-- Cabang & gudang -----------------------------------------------------
INSERT INTO cabang (kode, nama, is_pusat, cabang_asal) VALUES
  ('PST', 'Kantor Pusat Surabaya', true,  'PST'),
  ('BTN', 'Toko Betun',            false, 'PST'),
  ('KPG', 'Toko Kupang',           false, 'PST');

INSERT INTO gudang (cabang_id, kode, nama, cabang_asal)
SELECT id, 'UTAMA', 'Gudang Utama ' || nama, 'PST' FROM cabang WHERE kode IN ('BTN','KPG');   -- data master selalu milik PST

INSERT INTO terminal (cabang_id, gudang_id, kode, nama, cabang_asal)
SELECT c.id, g.id, 'T01', 'Kasir 1', 'PST' FROM cabang c JOIN gudang g ON g.cabang_id = c.id;

-- User aplikasi. pin_hash di bawah HANYA contoh; aplikasi akan meminta ganti PIN saat login pertama.
INSERT INTO pengguna (username, nama, pin_hash, peran_kode, cabang_id, cabang_asal) VALUES
  ('owner',  'Owner',     'GANTI_SAAT_LOGIN_PERTAMA', 'OWNER', NULL, 'PST'),
  ('adminbtn','Admin BTN','GANTI_SAAT_LOGIN_PERTAMA', 'ADMIN', (SELECT id FROM cabang WHERE kode='BTN'), 'PST'),
  ('adminkpg','Admin KPG','GANTI_SAAT_LOGIN_PERTAMA', 'ADMIN', (SELECT id FROM cabang WHERE kode='KPG'), 'PST'),
  ('maria',  'Maria',     'GANTI_SAAT_LOGIN_PERTAMA', 'KASIR', (SELECT id FROM cabang WHERE kode='BTN'), 'PST'),
  ('yanti',  'Yanti',     'GANTI_SAAT_LOGIN_PERTAMA', 'KASIR', (SELECT id FROM cabang WHERE kode='KPG'), 'PST');

-- Pengaturan default ---------------------------------------------------
INSERT INTO pengaturan (kunci, nilai, keterangan) VALUES
  ('stok_boleh_minus',        'false', 'Tolak penjualan jika stok tidak cukup'),
  ('boleh_jual_dibawah_hpp',  'false', 'Tolak harga jual di bawah HPP'),
  ('limit_kredit_wajib',      'true',  'Faktur kredit tidak boleh melewati limit pelanggan'),
  ('ppn_persen',              '11',    'Tarif PPN'),
  ('harga_termasuk_ppn',      'true',  'Harga jual eceran sudah termasuk PPN'),
  ('pembulatan_total',        '0',     'Pembulatan total nota (0 = tidak dibulatkan)'),
  ('catatan_kaki_struk',      '"Barang yang sudah dibeli tidak dapat ditukar/dikembalikan kecuali ada perjanjian."', 'Teks bawah struk');

-- ============================ DATA CONTOH ============================
INSERT INTO kategori (nama) VALUES ('Cat Tembok'), ('Cat Kayu'), ('Pelarut'), ('Alat Cat'), ('Dempul');
INSERT INTO merek (nama) VALUES ('[Merek A]'), ('[Merek B]');
INSERT INTO supplier (kode, nama, tempo_hari) VALUES ('SUP-001', 'CV Sumber Warna', 30);
INSERT INTO salesman (nama, cabang_id) VALUES ('Budi', (SELECT id FROM cabang WHERE kode='BTN'));

INSERT INTO barang (kode, nama, kategori_id, satuan_dasar, stok_minimum, supplier_id)
SELECT v.kode, v.nama, (SELECT id FROM kategori WHERE nama = v.kat), v.dasar, v.minimum,
       (SELECT id FROM supplier WHERE kode = 'SUP-001')
  FROM (VALUES
    ('CTI-05-PTH','Cat Tembok Interior 5 kg Putih','Cat Tembok','KLG', 8),
    ('CKB-01-PTH','Cat Kayu & Besi 1 kg Putih',    'Cat Kayu',  'KLG', 12),
    ('THN-A-1L',  'Thinner A 1 L',                 'Pelarut',   'KLG', 12),
    ('ROL-9IN',   'Roller Cat 9 inci',             'Alat Cat',  'PCS', 6),
    ('KUS-3IN',   'Kuas 3 inci',                   'Alat Cat',  'PCS', 12),
    ('DMP-500',   'Dempul Kayu 500 g',             'Dempul',    'PCS', 6),
    ('AMP-120',   'Amplas No. 120',                'Alat Cat',  'LBR', 50)
  ) AS v(kode, nama, kat, dasar, minimum);

-- Satuan per barang: (kode barang, satuan, isi, barcode)
INSERT INTO barang_satuan (barang_id, satuan, isi, barcode)
SELECT b.id, v.sat, v.isi, v.barcode FROM (VALUES
    ('CTI-05-PTH','KLG', 1, '8991234500011'), ('CTI-05-PTH','CRT', 4, '8991234500042'), ('CTI-05-PTH','DZ', 12, '8991234500127'),
    ('CKB-01-PTH','KLG', 1, '8991234600018'), ('CKB-01-PTH','DZ', 12, '8991234600124'),
    ('THN-A-1L',  'KLG', 1, '8991234700015'), ('THN-A-1L',  'DZ', 12, '8991234700121'),
    ('ROL-9IN',   'PCS', 1, '8991234800012'), ('ROL-9IN',   'DZ', 12, NULL),
    ('KUS-3IN',   'PCS', 1, '8991234900019'), ('KUS-3IN',   'DZ', 12, NULL),
    ('DMP-500',   'PCS', 1, '8991235000015'), ('DMP-500',   'DZ', 12, NULL),
    ('AMP-120',   'LBR', 1, NULL),            ('AMP-120',   'PAK', 50, NULL)
  ) AS v(kode, sat, isi, barcode) JOIN barang b ON b.kode = v.kode;

-- Harga umum: (kode, satuan, ECER, GROSIR_A, GROSIR_B)
INSERT INTO harga_jual (barang_id, satuan, level_kode, harga)
SELECT b.id, v.sat, l.kode, CASE l.kode WHEN 'ECER' THEN v.ecer WHEN 'GROSIR_A' THEN v.ga ELSE v.gb END
  FROM (VALUES
    ('CTI-05-PTH','KLG',   95000,   90000,   88000),
    ('CTI-05-PTH','CRT',  375000,  355000,  348000),
    ('CTI-05-PTH','DZ',  1100000, 1050000, 1030000),
    ('CKB-01-PTH','KLG',   90000,   85000,   83000),
    ('CKB-01-PTH','DZ',  1060000, 1020000, 1000000),
    ('THN-A-1L',  'KLG',   30000,   28000,   27500),
    ('THN-A-1L',  'DZ',   345000,  330000,  324000),
    ('ROL-9IN',   'PCS',   35000,   32000,   31000),
    ('ROL-9IN',   'DZ',   400000,  384000,  372000),
    ('KUS-3IN',   'PCS',    9000,    8000,    7800),
    ('KUS-3IN',   'DZ',   102000,   96000,   93000),
    ('DMP-500',   'PCS',   34000,   32000,   31000),
    ('DMP-500',   'DZ',   396000,  384000,  372000),
    ('AMP-120',   'LBR',    2000,    1700,    1650),
    ('AMP-120',   'PAK',   90000,   82000,   80000)
  ) AS v(kode, sat, ecer, ga, gb)
  JOIN barang b ON b.kode = v.kode CROSS JOIN level_harga l;

-- Harga khusus Kupang (eceran) & harga bertingkat eceran Cat Tembok
INSERT INTO harga_jual (barang_id, satuan, level_kode, cabang_id, harga)
SELECT b.id, v.sat, 'ECER', (SELECT id FROM cabang WHERE kode='KPG'), v.harga
  FROM (VALUES ('CTI-05-PTH','KLG',97000), ('CTI-05-PTH','CRT',383000)) AS v(kode, sat, harga)
  JOIN barang b ON b.kode = v.kode;

INSERT INTO harga_bertingkat (barang_id, satuan, level_kode, min_qty, harga)
SELECT id, 'KLG', 'ECER', 6, 92000 FROM barang WHERE kode = 'CTI-05-PTH';

-- Pelanggan contoh
INSERT INTO pelanggan (kode, nama, level_kode, cabang_id, limit_kredit, tempo_hari, salesman_id)
VALUES ('PLG-0001', 'Toko Sinar Jaya', 'GROSIR_A', (SELECT id FROM cabang WHERE kode='BTN'), 25000000, 30,
        (SELECT id FROM salesman WHERE nama='Budi'));

