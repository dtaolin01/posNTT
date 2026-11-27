-- =====================================================================
--  PosToko — User database & hak akses (tingkat DATABASE, bukan user aplikasi)
--  Tiap aplikasi login ke PostgreSQL dengan user-nya sendiri.
--  Ganti password di bawah sebelum dipakai sungguhan!
-- =====================================================================
SET search_path TO pos, public;

DO $$ BEGIN
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_kasir') THEN
        CREATE ROLE app_kasir LOGIN PASSWORD 'GANTI_password_kasir';
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_backoffice') THEN
        CREATE ROLE app_backoffice LOGIN PASSWORD 'GANTI_password_backoffice';
    END IF;
    IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app_sync') THEN
        CREATE ROLE app_sync LOGIN PASSWORD 'GANTI_password_sync';
    END IF;
END $$;

GRANT USAGE ON SCHEMA pos TO app_kasir, app_backoffice, app_sync;
GRANT USAGE ON SEQUENCE sync_rev_seq TO app_kasir, app_backoffice, app_sync;

-- KASIR: hanya baca master, dan hanya menulis transaksi kasir. TIDAK bisa ubah harga.
GRANT SELECT ON ALL TABLES IN SCHEMA pos TO app_kasir;
GRANT INSERT, UPDATE ON penjualan, penjualan_detail, penjualan_bayar, shift_kasir, kas,
                        log_aktivitas, retur, retur_detail, nomor_dokumen TO app_kasir;
GRANT INSERT, UPDATE ON stok, stok_kartu TO app_kasir;   -- hanya lewat fungsi posting
GRANT INSERT ON pelanggan TO app_kasir;                  -- daftar pelanggan baru di kasir
GRANT EXECUTE ON FUNCTION fn_no_dokumen(text,text,text), fn_selesaikan_penjualan(uuid),
                          fn_batal_penjualan(uuid,uuid), fn_selesaikan_retur(uuid),
                          fn_harga(uuid,text,text,uuid,numeric), fn_stok_teks(uuid,numeric,text) TO app_kasir;

-- BACK OFFICE: boleh semuanya kecuali mengubah struktur tabel
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA pos TO app_backoffice;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA pos TO app_backoffice;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA pos TO app_backoffice;

-- SINKRON: baca & tulis semua tabel (menyalin baris apa adanya)
GRANT SELECT, INSERT, UPDATE ON ALL TABLES IN SCHEMA pos TO app_sync;
GRANT USAGE ON ALL SEQUENCES IN SCHEMA pos TO app_sync;

-- Tidak ada yang boleh DELETE: data dihapus dengan mengisi kolom dihapus_pada (soft delete)
REVOKE DELETE ON ALL TABLES IN SCHEMA pos FROM app_kasir, app_backoffice, app_sync;

ALTER ROLE app_kasir      SET search_path = pos, public;
ALTER ROLE app_backoffice SET search_path = pos, public;
ALTER ROLE app_sync       SET search_path = pos, public;
