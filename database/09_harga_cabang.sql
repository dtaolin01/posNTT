-- =====================================================================
--  PosToko — Harga khusus cabang boleh diubah dari BO toko (mis. admin Kupang) DAN dari BO Pusat.
--  Perubahan terakhir yang menang: baris harga khusus cabang "dimiliki" server yang terakhir mengubahnya
--  (kolom cabang_asal), jadi sinkron mengirimnya ke arah yang benar.
--    * BO toko  -> fn_simpan_harga_cabang()  -> cabang_asal = 'KPG' -> dikirim ke VPS -> turun ke Surabaya/Betun
--    * BO Pusat -> trigger harga_pemilik      -> cabang_asal = 'PST' -> turun ke toko
--  Harga UMUM (semua cabang) tetap hanya dari BO Pusat.
--
--  Aman dijalankan ulang. Untuk server yang SUDAH terpasang, jalankan di VPS DAN setiap server toko:
--     psql -U postgres -d postoko -v ON_ERROR_STOP=1 -f 09_harga_cabang.sql
--  (Instalasi baru tidak perlu: isinya sudah ada di 02, 03, 04.)
-- =====================================================================
SET search_path TO pos, public;

-- Izin baru (tabel izin tidak disinkron -> wajib ada di semua server)
INSERT INTO izin (kode, nama, kelompok) VALUES ('HARGA_CABANG', 'Ubah harga khusus cabang sendiri', 'Master')
ON CONFLICT (kode) DO NOTHING;
INSERT INTO peran_izin (peran_kode, izin_kode, mode)
SELECT p.kode, 'HARGA_CABANG', CASE WHEN p.kode IN ('OWNER', 'ADMIN') THEN 'YA' ELSE 'TIDAK' END FROM peran p
ON CONFLICT (peran_kode, izin_kode) DO NOTHING;

-- BO Pusat (user database app_backoffice): setiap harga yang disimpan menjadi milik PST.
-- Harga khusus cabang baru mendapat ID tetap dari (barang, satuan, level, cabang), sama seperti dari toko,
-- supaya dua server yang membuat harga yang sama tidak bentrok saat sinkron.
CREATE OR REPLACE FUNCTION trg_harga_pemilik() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF current_user = 'app_backoffice' THEN
        NEW.cabang_asal := 'PST';
        IF TG_OP = 'INSERT' AND NEW.cabang_id IS NOT NULL THEN
            NEW.id := pos.fn_id_harga_cabang(NEW.barang_id, NEW.satuan, NEW.level_kode, NEW.cabang_id);
        END IF;
    END IF;
    RETURN NEW;
END $$;

CREATE OR REPLACE FUNCTION fn_id_harga_cabang(p_barang uuid, p_satuan text, p_level text, p_cabang uuid) RETURNS uuid
LANGUAGE sql IMMUTABLE AS $$
    SELECT md5('harga_jual|' || p_barang || '|' || p_satuan || '|' || p_level || '|' || p_cabang)::uuid
$$;

DROP TRIGGER IF EXISTS harga_pemilik ON harga_jual;
CREATE TRIGGER harga_pemilik BEFORE INSERT OR UPDATE ON harga_jual FOR EACH ROW EXECUTE FUNCTION trg_harga_pemilik();

-- BO toko: ubah / hapus harga khusus cabang server ini. p_harga NULL atau 0 = kembali memakai harga umum.
CREATE OR REPLACE FUNCTION fn_simpan_harga_cabang(p_barang uuid, p_satuan text, p_level text, p_harga numeric, p_pengguna uuid)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE
    v_kode text := pos.fn_server_cabang();
    v_cab uuid;
    v_boleh boolean;
BEGIN
    IF v_kode IS NULL OR v_kode = 'PST' THEN
        RAISE EXCEPTION 'Harga khusus cabang dari toko hanya bisa diubah di server toko' USING ERRCODE = 'P0001';
    END IF;
    SELECT id INTO v_cab FROM cabang WHERE kode = v_kode;
    SELECT u.aktif AND u.dihapus_pada IS NULL AND (u.cabang_id IS NULL OR u.cabang_id = v_cab)
           AND (u.peran_kode = 'OWNER' OR EXISTS (SELECT 1 FROM peran_izin pi WHERE pi.peran_kode = u.peran_kode
                                                   AND pi.izin_kode = 'HARGA_CABANG' AND pi.mode = 'YA' AND pi.dihapus_pada IS NULL))
      INTO v_boleh FROM pengguna u WHERE u.id = p_pengguna;
    IF NOT COALESCE(v_boleh, false) THEN
        RAISE EXCEPTION 'User ini tidak punya izin mengubah harga cabang %', v_kode USING ERRCODE = 'P0001';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM level_harga WHERE kode = p_level) THEN
        RAISE EXCEPTION 'Level harga % tidak dikenal', p_level USING ERRCODE = 'P0001';
    END IF;
    IF NOT EXISTS (SELECT 1 FROM barang_satuan WHERE barang_id = p_barang AND satuan = p_satuan AND dihapus_pada IS NULL) THEN
        RAISE EXCEPTION 'Satuan % tidak ada di barang ini', p_satuan USING ERRCODE = 'P0001';
    END IF;
    PERFORM set_config('pos.pengguna_id', p_pengguna::text, true);   -- untuk riwayat harga

    IF COALESCE(p_harga, 0) <= 0 THEN
        UPDATE harga_jual SET dihapus_pada = now(), diubah_pada = now(), cabang_asal = v_kode
         WHERE barang_id = p_barang AND satuan = p_satuan AND level_kode = p_level AND cabang_id = v_cab AND dihapus_pada IS NULL;
    ELSE
        INSERT INTO harga_jual (id, barang_id, satuan, level_kode, cabang_id, harga, cabang_asal)
        VALUES (pos.fn_id_harga_cabang(p_barang, p_satuan, p_level, v_cab), p_barang, p_satuan, p_level, v_cab, round(p_harga, 2), v_kode)
        ON CONFLICT (barang_id, satuan, level_kode, cabang_id) DO UPDATE
           SET harga = EXCLUDED.harga, dihapus_pada = NULL, diubah_pada = now(), cabang_asal = v_kode
         WHERE harga_jual.harga IS DISTINCT FROM EXCLUDED.harga OR harga_jual.dihapus_pada IS NOT NULL;
    END IF;
END $$;

REVOKE ALL ON FUNCTION fn_simpan_harga_cabang(uuid, text, text, numeric, uuid) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION fn_simpan_harga_cabang(uuid, text, text, numeric, uuid) TO app_bo_toko, app_backoffice;
GRANT EXECUTE ON FUNCTION fn_id_harga_cabang(uuid, text, text, uuid) TO app_bo_toko, app_backoffice, app_sync;
