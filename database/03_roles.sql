-- =====================================================================
--  PosToko — User database & hak akses (tingkat DATABASE, bukan user aplikasi)
--  Tiap aplikasi login ke PostgreSQL dengan user-nya sendiri:
--
--    app_kasir       Kasir.exe (PC depan)                    -> TIDAK bisa melihat HPP / harga beli
--    app_bo_toko     BackOffice.exe mode TOKO (Betun/Kupang)  -> TIDAK bisa melihat HPP / harga beli / laba
--    app_backoffice  BackOffice.exe mode PUSAT (Surabaya)     -> semua
--    app_sync        PosToko.Sync (PC belakang toko)          -> menyalin baris apa adanya
--
--  Pembatasan HPP dilakukan DI DATABASE (izin per kolom), jadi walaupun aplikasinya diakali,
--  user app_kasir / app_bo_toko tetap ditolak PostgreSQL ("permission denied") saat membaca kolom HPP.
--
--  Password di bawah hanya contoh. Skrip pemasangan (installer/skrip) menggantinya otomatis.
--  File ini aman dijalankan ulang.
-- =====================================================================
SET search_path TO pos, public;

DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['app_kasir','app_bo_toko','app_backoffice','app_sync'] LOOP
        IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = r) THEN
            EXECUTE format('CREATE ROLE %I LOGIN PASSWORD %L', r, 'GANTI_' || r);
        END IF;
    END LOOP;
END $$;

GRANT USAGE ON SCHEMA pos TO app_kasir, app_bo_toko, app_backoffice, app_sync;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA pos TO app_kasir, app_bo_toko, app_backoffice, app_sync;

-- Fungsi: default PostgreSQL mengizinkan semua orang menjalankan fungsi. Kita tutup, lalu buka satu per satu.
REVOKE EXECUTE ON ALL FUNCTIONS IN SCHEMA pos FROM PUBLIC;
ALTER DEFAULT PRIVILEGES IN SCHEMA pos REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;

-- ---------------------------------------------------------------- BACK OFFICE PUSAT: semuanya
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA pos TO app_backoffice;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA pos TO app_backoffice;

-- ---------------------------------------------------------------- SINKRON: baca & tulis semua tabel
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA pos TO app_sync;
GRANT EXECUTE ON FUNCTION fn_proses_persetujuan(), fn_server_cabang() TO app_sync;

-- ---------------------------------------------------------------- KASIR & BO TOKO: baca semua, KECUALI kolom HPP
GRANT SELECT ON ALL TABLES IN SCHEMA pos TO app_kasir, app_bo_toko;

-- Tabel & kolom rahasia (modal / harga beli / laba). Izin SELECT tabel dicabut,
-- lalu diberikan lagi PER KOLOM tanpa kolom-kolom ini.
DO $$
DECLARE
    rahasia jsonb := '{
        "stok": ["hpp"],
        "stok_kartu": ["hpp"],
        "penjualan_detail": ["hpp"],
        "mutasi_detail": ["hpp"],
        "pembelian": ["subtotal","ppn","total"],
        "pembelian_detail": ["harga","jumlah"],
        "pesanan_beli": ["subtotal","ppn","total"],
        "pesanan_beli_detail": ["harga"]
    }';
    t text; kolom text; peran text;
BEGIN
    FOR t IN SELECT jsonb_object_keys(rahasia) LOOP
        SELECT string_agg(quote_ident(column_name), ', ' ORDER BY ordinal_position) INTO kolom
          FROM information_schema.columns
         WHERE table_schema = 'pos' AND table_name = t
           AND NOT (rahasia -> t) ? column_name;
        FOREACH peran IN ARRAY ARRAY['app_kasir','app_bo_toko'] LOOP
            EXECUTE format('REVOKE SELECT ON pos.%I FROM %I', t, peran);
            EXECUTE format('GRANT SELECT (%s) ON pos.%I TO %I', kolom, t, peran);
        END LOOP;
    END LOOP;
END $$;
-- View yang memuat HPP / laba / hutang: tertutup untuk toko (pakai v_stok_toko, v_penjualan_harian_toko)
REVOKE SELECT ON v_stok, v_penjualan_harian, v_hutang FROM app_kasir, app_bo_toko;
-- PIN (hash) tidak perlu dibaca langsung; login lewat aplikasi membandingkan hash. Tetap bisa dibaca
-- karena verifikasi dilakukan di aplikasi (PBKDF2). Yang dilindungi adalah PIN aslinya (tidak disimpan).

-- KASIR: hanya menulis transaksi kasir. TIDAK bisa ubah harga atau master.
GRANT INSERT, UPDATE ON penjualan, penjualan_detail, penjualan_bayar, shift_kasir, kas,
                        log_aktivitas, retur, retur_detail, nomor_dokumen, nota_tunda TO app_kasir;
GRANT INSERT ON pelanggan TO app_kasir;                  -- daftar pelanggan baru di kasir
GRANT EXECUTE ON FUNCTION fn_no_dokumen(text,text,text), fn_no_otomatis(text,text,text), fn_server_cabang(),
                          fn_selesaikan_penjualan(uuid), fn_batal_penjualan(uuid,uuid), fn_selesaikan_retur(uuid),
                          fn_harga(uuid,text,text,uuid,numeric), fn_stok_teks(uuid,numeric,text),
                          fn_setting_bool(text,uuid,boolean) TO app_kasir;

-- BO TOKO: transaksi cabangnya sendiri. Master (barang, harga, user, supplier) hanya dari Pusat.
GRANT INSERT, UPDATE ON penjualan, penjualan_detail, penjualan_bayar, shift_kasir, kas, log_aktivitas,
                        retur, retur_detail, nomor_dokumen, nota_tunda, pelanggan, salesman,
                        pembayaran, pembayaran_alokasi, pesanan_jual, pesanan_jual_detail,
                        mutasi, mutasi_detail, mutasi_terima, mutasi_terima_detail,
                        opname, opname_detail TO app_bo_toko;
GRANT EXECUTE ON FUNCTION fn_no_dokumen(text,text,text), fn_no_otomatis(text,text,text), fn_server_cabang(),
                          fn_selesaikan_penjualan(uuid), fn_batal_penjualan(uuid,uuid), fn_selesaikan_retur(uuid),
                          fn_harga(uuid,text,text,uuid,numeric), fn_stok_teks(uuid,numeric,text),
                          fn_setting_bool(text,uuid,boolean),
                          fn_terima_dari_po(uuid,uuid,jsonb,text,text,text,uuid,text),
                          fn_kirim_mutasi(uuid,uuid), fn_terima_mutasi(uuid),
                          fn_mulai_opname(uuid,uuid[],text,uuid), fn_proses_persetujuan() TO app_bo_toko;
-- fn_posting_stok, fn_posting_opname, fn_selesaikan_pembelian, fn_putuskan_opname: TIDAK diberikan ke toko.

-- Tidak ada yang boleh DELETE: data dihapus dengan mengisi kolom dihapus_pada (soft delete)
REVOKE DELETE, TRUNCATE ON ALL TABLES IN SCHEMA pos FROM app_kasir, app_bo_toko, app_backoffice, app_sync;

-- Jam & tanggal laporan memakai WITA (Betun & Kupang). VPS Ubuntu bawaannya UTC.
DO $$
DECLARE r text;
BEGIN
    FOREACH r IN ARRAY ARRAY['app_kasir','app_bo_toko','app_backoffice','app_sync'] LOOP
        EXECUTE format('ALTER ROLE %I SET search_path = pos, public', r);
        EXECUTE format('ALTER ROLE %I SET timezone = %L', r, 'Asia/Makassar');
    END LOOP;
END $$;
