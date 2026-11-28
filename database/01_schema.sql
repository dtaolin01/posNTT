-- =====================================================================
--  PosToko — Skema database PostgreSQL (versi 16 ke atas, diuji di 18)
--  Dipakai SAMA PERSIS di: server toko Betun, server toko Kupang, dan VPS.
--
--  Prinsip desain:
--  1. Primary key memakai UUID  -> data dari banyak cabang tidak bentrok saat disinkron.
--  2. Setiap tabel yang disinkron punya kolom:
--        cabang_asal  : cabang yang membuat baris ini
--        rev          : nomor urut perubahan (diisi trigger), dipakai program sinkron
--        dibuat_pada / diubah_pada / dihapus_pada (soft delete, data tidak benar-benar dihapus)
--  3. Stok SELALU disimpan dalam SATUAN DASAR (mis. KLG). Satuan lain (CRT, DZ) hanya konversi.
--  4. Uang: numeric(18,2). Jumlah barang: numeric(18,3) supaya bisa pecahan (mis. 2,5 meter).
-- =====================================================================

CREATE SCHEMA IF NOT EXISTS pos;
SET search_path TO pos, public;

-- Nomor urut perubahan global untuk sinkron
CREATE SEQUENCE IF NOT EXISTS sync_rev_seq;

-- ---------------------------------------------------------------------
--  ORGANISASI: cabang, gudang, terminal kasir
-- ---------------------------------------------------------------------
CREATE TABLE cabang (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kode          varchar(3)  NOT NULL UNIQUE,          -- BTN, KPG, PST
    nama          varchar(100) NOT NULL,
    alamat        text,
    telp          varchar(30),
    npwp          varchar(30),
    is_pusat      boolean NOT NULL DEFAULT false,       -- kantor pusat (Surabaya) tidak punya kasir/gudang
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE gudang (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    kode          varchar(10) NOT NULL,
    nama          varchar(100) NOT NULL,
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE (cabang_id, kode)
);

CREATE TABLE terminal (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    gudang_id     uuid NOT NULL REFERENCES gudang(id),   -- kasir mengambil stok dari gudang ini
    kode          varchar(5) NOT NULL,                   -- T01, T02
    nama          varchar(50),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE (cabang_id, kode)
);

-- ---------------------------------------------------------------------
--  USER & HAK AKSES
-- ---------------------------------------------------------------------
CREATE TABLE peran (
    kode          varchar(20) PRIMARY KEY,               -- OWNER, ADMIN, KASIR, GUDANG, SALES
    nama          varchar(50) NOT NULL
);

CREATE TABLE izin (
    kode          varchar(40) PRIMARY KEY,               -- mis. KASIR_DISKON, HARGA_UBAH
    nama          varchar(100) NOT NULL,
    kelompok      varchar(30) NOT NULL
);

-- mode: YA = boleh, SPV = boleh setelah PIN supervisor, TIDAK = dilarang
CREATE TABLE peran_izin (
    peran_kode    varchar(20) NOT NULL REFERENCES peran(kode),
    izin_kode     varchar(40) NOT NULL REFERENCES izin(kode),
    mode          varchar(5)  NOT NULL CHECK (mode IN ('YA','SPV','TIDAK')),
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',      -- matriks hak akses diatur Pusat, turun ke toko
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    PRIMARY KEY (peran_kode, izin_kode)
);

CREATE TABLE pengguna (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    username      varchar(30) NOT NULL UNIQUE,
    nama          varchar(100) NOT NULL,
    pin_hash      text NOT NULL,                         -- hash (BCrypt/PBKDF2), JANGAN simpan PIN asli
    peran_kode    varchar(20) NOT NULL REFERENCES peran(kode),
    cabang_id     uuid REFERENCES cabang(id),            -- NULL = boleh semua cabang (Owner)
    aktif         boolean NOT NULL DEFAULT true,
    terakhir_login timestamptz,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  MASTER BARANG, SATUAN, HARGA
-- ---------------------------------------------------------------------
CREATE TABLE satuan (
    kode          varchar(10) PRIMARY KEY,               -- KLG, CRT, DZ, PCS, LBR, PIL, PAK
    nama          varchar(50) NOT NULL
);

CREATE TABLE kategori (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    nama          varchar(100) NOT NULL UNIQUE,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE merek (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    nama          varchar(100) NOT NULL UNIQUE,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE supplier (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kode          varchar(20) NOT NULL UNIQUE,
    nama          varchar(150) NOT NULL,
    alamat        text,
    telp          varchar(30),
    tempo_hari    int NOT NULL DEFAULT 0,
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE barang (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kode          varchar(30) NOT NULL UNIQUE,
    nama          varchar(200) NOT NULL,
    kategori_id   uuid REFERENCES kategori(id),
    merek_id      uuid REFERENCES merek(id),
    supplier_id   uuid REFERENCES supplier(id),          -- supplier utama
    satuan_dasar  varchar(10) NOT NULL REFERENCES satuan(kode),
    kena_ppn      boolean NOT NULL DEFAULT true,
    stok_minimum  numeric(18,3) NOT NULL DEFAULT 0,      -- dalam satuan dasar
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE INDEX barang_nama_idx ON barang USING btree (lower(nama));

-- Satuan yang dimiliki sebuah barang. Satuan dasar WAJIB ada dengan isi = 1.
CREATE TABLE barang_satuan (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL REFERENCES satuan(kode),
    isi           numeric(18,3) NOT NULL CHECK (isi > 0), -- 1 CRT = 4 (KLG)
    barcode       varchar(50) UNIQUE,                     -- scan barcode karton -> langsung CRT
    bisa_jual     boolean NOT NULL DEFAULT true,
    bisa_beli     boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE (barang_id, satuan)
);

CREATE TABLE level_harga (
    kode          varchar(10) PRIMARY KEY,               -- ECER, GROSIR_A, GROSIR_B
    nama          varchar(50) NOT NULL,
    urutan        int NOT NULL
);

-- Harga jual per barang + satuan + level. cabang_id NULL = berlaku di semua cabang.
-- Harga khusus cabang (cabang_id terisi) MENGALAHKAN harga umum.
CREATE TABLE harga_jual (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL REFERENCES satuan(kode),
    level_kode    varchar(10) NOT NULL REFERENCES level_harga(kode),
    cabang_id     uuid REFERENCES cabang(id),
    harga         numeric(18,2) NOT NULL CHECK (harga >= 0),
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE NULLS NOT DISTINCT (barang_id, satuan, level_kode, cabang_id)
);

-- Harga bertingkat: beli minimal X (dalam satuan ini) -> harga per satuan turun.
CREATE TABLE harga_bertingkat (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL REFERENCES satuan(kode),
    level_kode    varchar(10) NOT NULL REFERENCES level_harga(kode),
    cabang_id     uuid REFERENCES cabang(id),
    min_qty       numeric(18,3) NOT NULL CHECK (min_qty > 0),
    harga         numeric(18,2) NOT NULL CHECK (harga >= 0),
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE NULLS NOT DISTINCT (barang_id, satuan, level_kode, cabang_id, min_qty)
);

-- Riwayat perubahan harga (untuk tab "Riwayat Harga")
CREATE TABLE harga_riwayat (
    id            bigserial PRIMARY KEY,
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    level_kode    varchar(10) NOT NULL,
    cabang_id     uuid,
    harga_lama    numeric(18,2),
    harga_baru    numeric(18,2) NOT NULL,
    diubah_oleh   uuid REFERENCES pengguna(id),
    waktu         timestamptz NOT NULL DEFAULT now()
);

-- ---------------------------------------------------------------------
--  PELANGGAN & SALESMAN
-- ---------------------------------------------------------------------
CREATE TABLE salesman (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    nama          varchar(100) NOT NULL,
    cabang_id     uuid REFERENCES cabang(id),
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE pelanggan (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kode          varchar(20) NOT NULL UNIQUE,
    nama          varchar(150) NOT NULL,
    alamat        text,
    telp          varchar(30),
    level_kode    varchar(10) NOT NULL DEFAULT 'ECER' REFERENCES level_harga(kode),
    cabang_id     uuid REFERENCES cabang(id),            -- NULL = pelanggan semua cabang
    limit_kredit  numeric(18,2) NOT NULL DEFAULT 0,      -- 0 = tidak boleh kredit
    tempo_hari    int NOT NULL DEFAULT 0,
    salesman_id   uuid REFERENCES salesman(id),
    npwp          varchar(30),
    aktif         boolean NOT NULL DEFAULT true,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  STOK: saldo per gudang + buku besar mutasi (kartu stok)
-- ---------------------------------------------------------------------
CREATE TABLE stok (
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    qty           numeric(18,3) NOT NULL DEFAULT 0,      -- SATUAN DASAR
    hpp           numeric(18,4) NOT NULL DEFAULT 0,      -- HPP rata-rata per satuan dasar di gudang ini
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, diubah_pada timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (gudang_id, barang_id)
);

-- Setiap perubahan stok WAJIB tercatat di sini. Saldo di tabel stok = jumlah semua baris ini.
CREATE TABLE stok_kartu (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    waktu         timestamptz NOT NULL DEFAULT now(),
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    jenis         varchar(15) NOT NULL CHECK (jenis IN ('JUAL','BELI','RETUR_JUAL','RETUR_BELI',
                         'MUTASI_KELUAR','MUTASI_MASUK','OPNAME','SALDO_AWAL')),
    qty_masuk     numeric(18,3) NOT NULL DEFAULT 0,
    qty_keluar    numeric(18,3) NOT NULL DEFAULT 0,
    saldo         numeric(18,3) NOT NULL,                -- saldo setelah transaksi ini
    hpp           numeric(18,4),                         -- HPP per satuan dasar saat itu
    ref_no        varchar(40) NOT NULL,                  -- nomor dokumen sumber
    ref_id        uuid,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE INDEX stok_kartu_brg_idx ON stok_kartu (barang_id, gudang_id, waktu);

-- ---------------------------------------------------------------------
--  KASIR: shift & kas
-- ---------------------------------------------------------------------
CREATE TABLE shift_kasir (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    terminal_id   uuid NOT NULL REFERENCES terminal(id),
    pengguna_id   uuid NOT NULL REFERENCES pengguna(id),
    nama_shift    varchar(30),
    buka_pada     timestamptz NOT NULL DEFAULT now(),
    tutup_pada    timestamptz,
    modal_awal    numeric(18,2) NOT NULL DEFAULT 0,
    uang_fisik    numeric(18,2),                         -- diisi saat tutup shift
    rincian_uang  jsonb,                                 -- {"100000": 5, "50000": 3, ...}
    status        varchar(10) NOT NULL DEFAULT 'BUKA' CHECK (status IN ('BUKA','TUTUP')),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
-- satu terminal hanya boleh punya satu shift yang sedang buka
CREATE UNIQUE INDEX shift_satu_buka ON shift_kasir (terminal_id) WHERE status = 'BUKA';

CREATE TABLE kas (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    shift_id      uuid REFERENCES shift_kasir(id),       -- jika dari laci kasir
    tanggal       date NOT NULL DEFAULT current_date,
    jenis         varchar(6) NOT NULL CHECK (jenis IN ('MASUK','KELUAR')),
    kategori      varchar(50) NOT NULL,                  -- Setoran, Beli bensin, dll
    jumlah        numeric(18,2) NOT NULL CHECK (jumlah > 0),
    keterangan    text,
    dibuat_oleh   uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  PENJUALAN: nota kasir (POS) & faktur grosir memakai tabel yang sama
-- ---------------------------------------------------------------------
CREATE TABLE pesanan_jual (           -- SO
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    tanggal       date NOT NULL DEFAULT current_date,
    pelanggan_id  uuid NOT NULL REFERENCES pelanggan(id),
    salesman_id   uuid REFERENCES salesman(id),
    status        varchar(10) NOT NULL DEFAULT 'BUKA' CHECK (status IN ('BUKA','SEBAGIAN','SELESAI','BATAL')),
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE TABLE pesanan_jual_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    pesanan_id    uuid NOT NULL REFERENCES pesanan_jual(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,
    qty           numeric(18,3) NOT NULL,
    qty_terkirim  numeric(18,3) NOT NULL DEFAULT 0,
    harga         numeric(18,2) NOT NULL,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE penjualan (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,           -- BTN-T01-261127-0042 / BTN-FJ-2611-0142
    jenis         varchar(6) NOT NULL CHECK (jenis IN ('POS','FAKTUR')),
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    terminal_id   uuid REFERENCES terminal(id),
    shift_id      uuid REFERENCES shift_kasir(id),
    tanggal       timestamptz NOT NULL DEFAULT now(),
    pelanggan_id  uuid REFERENCES pelanggan(id),         -- NULL = Umum
    level_kode    varchar(10) NOT NULL REFERENCES level_harga(kode),
    salesman_id   uuid REFERENCES salesman(id),
    pesanan_id    uuid REFERENCES pesanan_jual(id),
    cara_bayar    varchar(6) NOT NULL DEFAULT 'TUNAI' CHECK (cara_bayar IN ('TUNAI','KREDIT')),
    jatuh_tempo   date,
    subtotal      numeric(18,2) NOT NULL DEFAULT 0,
    diskon_nota   numeric(18,2) NOT NULL DEFAULT 0,
    dpp           numeric(18,2) NOT NULL DEFAULT 0,
    ppn           numeric(18,2) NOT NULL DEFAULT 0,
    total         numeric(18,2) NOT NULL DEFAULT 0,
    harga_termasuk_ppn boolean NOT NULL DEFAULT true,
    status        varchar(8) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','TUNDA','SELESAI','BATAL')),
    no_seri_pajak varchar(40),
    keterangan    text,
    dicetak_kali  int NOT NULL DEFAULT 0,
    kembalian     numeric(18,2) NOT NULL DEFAULT 0,      -- kembalian tunai yang keluar dari laci
    dibuat_oleh   uuid REFERENCES pengguna(id),
    dibatalkan_oleh uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE INDEX penjualan_tgl_idx ON penjualan (cabang_id, tanggal);
CREATE INDEX penjualan_plg_idx ON penjualan (pelanggan_id) WHERE cara_bayar = 'KREDIT';

CREATE TABLE penjualan_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    penjualan_id  uuid NOT NULL REFERENCES penjualan(id),
    urut          int NOT NULL,
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,                -- isi satuan saat transaksi (dikunci)
    qty           numeric(18,3) NOT NULL CHECK (qty > 0),
    qty_dasar     numeric(18,3) GENERATED ALWAYS AS (qty * isi) STORED,
    harga         numeric(18,2) NOT NULL,
    diskon        numeric(18,2) NOT NULL DEFAULT 0,      -- total diskon baris (Rp)
    diskon_teks   varchar(20),                           -- yang diketik: "2%", "3%+1%"
    jumlah        numeric(18,2) NOT NULL,                -- qty*harga - diskon
    hpp           numeric(18,4) NOT NULL DEFAULT 0,      -- HPP per satuan dasar saat dijual
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE INDEX penjualan_detail_idx ON penjualan_detail (penjualan_id);

CREATE TABLE penjualan_bayar (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    penjualan_id  uuid NOT NULL REFERENCES penjualan(id),
    metode        varchar(10) NOT NULL CHECK (metode IN ('TUNAI','DEBIT','KREDIT','QRIS','TRANSFER','VOUCHER')),
    jumlah        numeric(18,2) NOT NULL,
    referensi     varchar(60),                           -- no. approval EDC, ref QRIS
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  PEMBELIAN: PO & penerimaan barang
-- ---------------------------------------------------------------------
CREATE TABLE pesanan_beli (           -- PO
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    cabang_id     uuid NOT NULL REFERENCES cabang(id),   -- cabang tujuan barang
    tanggal       date NOT NULL DEFAULT current_date,
    supplier_id   uuid NOT NULL REFERENCES supplier(id),
    kirim_paling_lambat date,
    tempo_hari    int NOT NULL DEFAULT 0,
    subtotal      numeric(18,2) NOT NULL DEFAULT 0,
    ppn           numeric(18,2) NOT NULL DEFAULT 0,
    total         numeric(18,2) NOT NULL DEFAULT 0,
    status        varchar(10) NOT NULL DEFAULT 'BUKA' CHECK (status IN ('BUKA','SEBAGIAN','SELESAI','BATAL')),
    keterangan    text,
    dibuat_oleh   uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE TABLE pesanan_beli_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    pesanan_id    uuid NOT NULL REFERENCES pesanan_beli(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,
    qty           numeric(18,3) NOT NULL,
    qty_diterima  numeric(18,3) NOT NULL DEFAULT 0,     -- dalam satuan PO
    harga         numeric(18,2) NOT NULL,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE pembelian (              -- penerimaan barang / faktur pembelian
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    tanggal       date NOT NULL DEFAULT current_date,
    supplier_id   uuid NOT NULL REFERENCES supplier(id),
    no_faktur_supplier varchar(50),
    pesanan_id    uuid REFERENCES pesanan_beli(id),
    cara_bayar    varchar(6) NOT NULL DEFAULT 'KREDIT' CHECK (cara_bayar IN ('TUNAI','KREDIT')),
    jatuh_tempo   date,
    subtotal      numeric(18,2) NOT NULL DEFAULT 0,
    ppn           numeric(18,2) NOT NULL DEFAULT 0,
    total         numeric(18,2) NOT NULL DEFAULT 0,
    kendaraan     varchar(30),
    diperiksa_oleh varchar(100),
    status        varchar(8) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','SELESAI','BATAL')),
    dibuat_oleh   uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE TABLE pembelian_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    pembelian_id  uuid NOT NULL REFERENCES pembelian(id),
    urut          int NOT NULL,
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,
    qty           numeric(18,3) NOT NULL CHECK (qty > 0),
    qty_dasar     numeric(18,3) GENERATED ALWAYS AS (qty * isi) STORED,
    harga         numeric(18,2) NOT NULL,
    jumlah        numeric(18,2) NOT NULL,
    pesanan_detail_id uuid REFERENCES pesanan_beli_detail(id),
    exp_batch     varchar(40),
    catatan       text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  RETUR (penjualan & pembelian dalam satu tabel)
-- ---------------------------------------------------------------------
CREATE TABLE retur (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    jenis         varchar(4) NOT NULL CHECK (jenis IN ('JUAL','BELI')),
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    tanggal       date NOT NULL DEFAULT current_date,
    penjualan_id  uuid REFERENCES penjualan(id),
    pembelian_id  uuid REFERENCES pembelian(id),
    penyelesaian  varchar(14) NOT NULL CHECK (penyelesaian IN ('POTONG_TAGIHAN','UANG_KEMBALI','TUKAR_BARANG')),
    shift_id      uuid REFERENCES shift_kasir(id),       -- retur di kasir: uang kembali keluar dari laci shift ini
    pelanggan_id  uuid REFERENCES pelanggan(id),
    disetujui_spv uuid REFERENCES pengguna(id),
    keterangan    text,
    subtotal      numeric(18,2) NOT NULL DEFAULT 0,
    ppn           numeric(18,2) NOT NULL DEFAULT 0,
    total         numeric(18,2) NOT NULL DEFAULT 0,
    status        varchar(8) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','SELESAI','BATAL')),
    dibuat_oleh   uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    CHECK ((jenis = 'JUAL' AND penjualan_id IS NOT NULL) OR (jenis = 'BELI' AND pembelian_id IS NOT NULL))
);
CREATE TABLE retur_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    retur_id      uuid NOT NULL REFERENCES retur(id),
    penjualan_detail_id uuid REFERENCES penjualan_detail(id),   -- baris nota asal (cek qty retur tidak melebihi)
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,
    qty           numeric(18,3) NOT NULL CHECK (qty > 0),
    harga         numeric(18,2) NOT NULL,
    jumlah        numeric(18,2) NOT NULL,
    alasan        varchar(100),
    kembali_ke_stok boolean NOT NULL DEFAULT true,       -- barang rusak tidak masuk stok jual
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- ---------------------------------------------------------------------
--  PEMBAYARAN piutang (dari pelanggan) & hutang (ke supplier)
-- ---------------------------------------------------------------------
CREATE TABLE pembayaran (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,           -- BTN-KW-2612-0057
    jenis         varchar(7) NOT NULL CHECK (jenis IN ('PIUTANG','HUTANG')),
    cabang_id     uuid NOT NULL REFERENCES cabang(id),
    tanggal       date NOT NULL DEFAULT current_date,
    pelanggan_id  uuid REFERENCES pelanggan(id),
    supplier_id   uuid REFERENCES supplier(id),
    metode        varchar(10) NOT NULL CHECK (metode IN ('TUNAI','TRANSFER','GIRO','QRIS')),
    jumlah        numeric(18,2) NOT NULL CHECK (jumlah > 0),
    referensi     varchar(60),
    keterangan    text,
    dibuat_oleh   uuid REFERENCES pengguna(id),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    CHECK ((jenis = 'PIUTANG' AND pelanggan_id IS NOT NULL) OR (jenis = 'HUTANG' AND supplier_id IS NOT NULL))
);
-- satu pembayaran bisa melunasi beberapa faktur
CREATE TABLE pembayaran_alokasi (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    pembayaran_id uuid NOT NULL REFERENCES pembayaran(id),
    penjualan_id  uuid REFERENCES penjualan(id),
    pembelian_id  uuid REFERENCES pembelian(id),
    jumlah        numeric(18,2) NOT NULL CHECK (jumlah > 0),
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    CHECK (num_nonnulls(penjualan_id, pembelian_id) = 1)
);

-- ---------------------------------------------------------------------
--  MUTASI ANTAR CABANG & STOK OPNAME
-- ---------------------------------------------------------------------
CREATE TABLE mutasi (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,           -- MT-2611-0007
    dari_gudang_id uuid NOT NULL REFERENCES gudang(id),
    ke_gudang_id  uuid NOT NULL REFERENCES gudang(id),
    -- Status DITERIMA tidak disimpan di sini: dilihat dari tabel mutasi_terima (dibuat cabang penerima).
    -- Alasannya: setiap baris hanya boleh diubah oleh cabang pemiliknya (cabang_asal), supaya sinkron tidak bentrok.
    status        varchar(8) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','DIKIRIM','BATAL')),
    kendaraan     varchar(30),
    sopir         varchar(100),
    tgl_kirim     timestamptz,
    dikirim_oleh  uuid REFERENCES pengguna(id),
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    CHECK (dari_gudang_id <> ke_gudang_id)
);
CREATE TABLE mutasi_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    mutasi_id     uuid NOT NULL REFERENCES mutasi(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    satuan        varchar(10) NOT NULL,
    isi           numeric(18,3) NOT NULL,
    qty_kirim     numeric(18,3) NOT NULL CHECK (qty_kirim > 0),
    hpp           numeric(18,4),                         -- HPP per satuan dasar saat dikirim (diisi fn_kirim_mutasi)
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- Dibuat oleh cabang PENERIMA saat barang sampai
CREATE TABLE mutasi_terima (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    mutasi_id     uuid NOT NULL UNIQUE REFERENCES mutasi(id),
    tgl_terima    timestamptz NOT NULL DEFAULT now(),
    diterima_oleh uuid REFERENCES pengguna(id),
    status        varchar(8) NOT NULL DEFAULT 'DRAFT' CHECK (status IN ('DRAFT','SELESAI')),
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE TABLE mutasi_terima_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    mutasi_terima_id uuid NOT NULL REFERENCES mutasi_terima(id),
    mutasi_detail_id uuid NOT NULL REFERENCES mutasi_detail(id),
    qty_terima    numeric(18,3) NOT NULL CHECK (qty_terima >= 0),   -- dalam satuan yang sama dgn qty_kirim
    keterangan    text,                                  -- mis. "1 pecah di jalan"
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

CREATE TABLE opname (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    no            varchar(40) NOT NULL UNIQUE,
    gudang_id     uuid NOT NULL REFERENCES gudang(id),
    tanggal       date NOT NULL DEFAULT current_date,
    status        varchar(9) NOT NULL DEFAULT 'HITUNG' CHECK (status IN ('HITUNG','DIAJUKAN','DIPOSTING','BATAL')),
    kategori      text,                                  -- keterangan cakupan, mis. "Cat Tembok, Pelarut"
    diajukan_pada timestamptz,
    dibuat_oleh   uuid REFERENCES pengguna(id),
    disetujui_oleh uuid REFERENCES pengguna(id),
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);
CREATE TABLE opname_detail (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    opname_id     uuid NOT NULL REFERENCES opname(id),
    barang_id     uuid NOT NULL REFERENCES barang(id),
    qty_sistem    numeric(18,3) NOT NULL,                -- satuan dasar, dikunci saat mulai hitung
    qty_fisik     numeric(18,3),                         -- satuan dasar
    fisik_teks    varchar(60),                           -- yang diketik petugas, mis. "11 CRT + 1 KLG"
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE (opname_id, barang_id)
);

-- ---------------------------------------------------------------------
--  SISTEM: nomor dokumen, pengaturan, log, status sinkron
-- ---------------------------------------------------------------------
CREATE TABLE nomor_dokumen (
    cabang_kode   varchar(3) NOT NULL,
    jenis         varchar(10) NOT NULL,                  -- FJ, BPB, KW, RJ, T01 ...
    periode       varchar(6) NOT NULL,                   -- 2611 atau 261127
    terakhir      int NOT NULL DEFAULT 0,
    PRIMARY KEY (cabang_kode, jenis, periode)
);

CREATE TABLE pengaturan (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    kunci         varchar(60) NOT NULL,
    cabang_id     uuid REFERENCES cabang(id),            -- NULL = berlaku umum
    nilai         jsonb NOT NULL,
    keterangan    text,
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE NULLS NOT DISTINCT (kunci, cabang_id)
);

CREATE TABLE log_aktivitas (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    waktu         timestamptz NOT NULL DEFAULT now(),
    pengguna_id   uuid REFERENCES pengguna(id),
    disetujui_spv uuid REFERENCES pengguna(id),          -- jika butuh PIN supervisor
    cabang_kode   varchar(3),
    aksi          varchar(60) NOT NULL,                  -- HAPUS_ITEM, BATAL_NOTA, UBAH_HARGA ...
    ref_no        varchar(40),
    detail        jsonb,
    cabang_asal   varchar(3) NOT NULL,
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz
);

-- Dipakai program sinkron: sampai rev berapa data sudah dikirim / diterima
CREATE TABLE sync_status (
    tujuan        varchar(20) NOT NULL,                  -- 'VPS' (di toko) atau kode cabang (di VPS)
    arah          varchar(6)  NOT NULL CHECK (arah IN ('KIRIM','TERIMA')),
    tabel         varchar(60) NOT NULL,
    rev_terakhir  bigint NOT NULL DEFAULT 0,
    waktu         timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (tujuan, arah, tabel)
);

-- ---------------------------------------------------------------------
--  TAMBAHAN v0.2
-- ---------------------------------------------------------------------
-- Identitas server ini (SATU baris, TIDAK disinkron): 'PST' di VPS, 'BTN' / 'KPG' di server toko.
-- Dipakai fn_posting_stok untuk menolak perubahan stok cabang lain (mis. dari VPS ke stok Betun).
CREATE TABLE server_identitas (
    satu          boolean PRIMARY KEY DEFAULT true CHECK (satu),
    cabang_kode   varchar(3) NOT NULL,
    dipasang_pada timestamptz NOT NULL DEFAULT now()
);

-- Nota yang DITUNDA di kasir (F5) lalu dipanggil lagi (F6). Hanya ada di server toko, tidak disinkron.
CREATE TABLE nota_tunda (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    terminal_id   uuid NOT NULL REFERENCES terminal(id),
    pengguna_id   uuid REFERENCES pengguna(id),
    pelanggan_id  uuid REFERENCES pelanggan(id),
    level_kode    varchar(10) NOT NULL,
    label         varchar(60),                           -- mis. "Bpk. topi merah"
    isi           jsonb NOT NULL,                        -- [{barang_id, satuan, qty, harga, diskon, harga_manual}]
    total         numeric(18,2) NOT NULL DEFAULT 0,
    dibuat_pada   timestamptz NOT NULL DEFAULT now(),
    dipanggil_pada timestamptz                           -- terisi = sudah dipanggil kembali
);

-- Persetujuan dari Owner (dibuat di VPS / BO Pusat, turun ke toko lewat sinkron).
-- Contoh: opname yang diajukan toko -> Owner setujui -> server toko memposting stoknya sendiri.
CREATE TABLE persetujuan (
    id            uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    jenis         varchar(12) NOT NULL CHECK (jenis IN ('OPNAME')),
    ref_id        uuid NOT NULL,
    ref_no        varchar(40),
    untuk_cabang  varchar(3) NOT NULL,
    keputusan     varchar(6) NOT NULL CHECK (keputusan IN ('SETUJU','TOLAK')),
    catatan       text,
    oleh          uuid REFERENCES pengguna(id),
    diproses_pada timestamptz,                           -- diisi server toko saat dijalankan (kolom lokal)
    cabang_asal   varchar(3) NOT NULL DEFAULT 'PST',
    rev           bigint, dibuat_pada timestamptz NOT NULL DEFAULT now(),
    diubah_pada   timestamptz NOT NULL DEFAULT now(), dihapus_pada timestamptz,
    UNIQUE (jenis, ref_id)
);
