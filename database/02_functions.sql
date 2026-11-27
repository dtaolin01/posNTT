-- =====================================================================
--  PosToko — Fungsi, trigger, dan view
--  Logika penting (posting stok, HPP, nomor dokumen) ditaruh di database supaya
--  aplikasi kasir dan back office PASTI menghitung dengan cara yang sama.
-- =====================================================================
SET search_path TO pos, public;

-- ---------------------------------------------------------------------
--  1. Trigger: isi rev & diubah_pada setiap ada insert/update
--     (dipakai program sinkron: "kirim semua baris dengan rev > rev_terakhir")
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION trg_set_rev() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    NEW.rev := nextval('pos.sync_rev_seq');
    NEW.diubah_pada := now();
    RETURN NEW;
END $$;

DO $$
DECLARE t record;
BEGIN
    FOR t IN SELECT table_name FROM information_schema.columns
             WHERE table_schema = 'pos' AND column_name = 'rev'
    LOOP
        EXECUTE format('CREATE TRIGGER set_rev BEFORE INSERT OR UPDATE ON pos.%I
                        FOR EACH ROW EXECUTE FUNCTION pos.trg_set_rev()', t.table_name);
    END LOOP;
END $$;

-- ---------------------------------------------------------------------
--  2. Pengaturan (dengan nilai default)
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_setting_bool(p_kunci text, p_cabang uuid, p_default boolean)
RETURNS boolean LANGUAGE sql STABLE AS $$
    SELECT COALESCE(
        (SELECT (nilai #>> '{}')::boolean FROM pos.pengaturan
          WHERE kunci = p_kunci AND cabang_id = p_cabang AND dihapus_pada IS NULL),
        (SELECT (nilai #>> '{}')::boolean FROM pos.pengaturan
          WHERE kunci = p_kunci AND cabang_id IS NULL AND dihapus_pada IS NULL),
        p_default)
$$;

-- ---------------------------------------------------------------------
--  3. Nomor dokumen berurutan per cabang + jenis + periode
--     contoh: fn_no_dokumen('BTN','FJ','2611') -> 'BTN-FJ-2611-0142'
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_no_dokumen(p_cabang text, p_jenis text, p_periode text)
RETURNS text LANGUAGE plpgsql AS $$
DECLARE v_no int;
BEGIN
    INSERT INTO pos.nomor_dokumen (cabang_kode, jenis, periode, terakhir)
    VALUES (p_cabang, p_jenis, p_periode, 1)
    ON CONFLICT (cabang_kode, jenis, periode)
    DO UPDATE SET terakhir = pos.nomor_dokumen.terakhir + 1
    RETURNING terakhir INTO v_no;
    RETURN format('%s-%s-%s-%s', p_cabang, p_jenis, p_periode, lpad(v_no::text, 4, '0'));
END $$;

-- ---------------------------------------------------------------------
--  4. Tampilan stok dalam satuan besar: 45 KLG -> '11 CRT 1 KLG'
--     p_satuan NULL = pakai satuan terkecil yang lebih besar dari satuan dasar
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_stok_teks(p_barang uuid, p_qty numeric, p_satuan text DEFAULT NULL)
RETURNS text LANGUAGE plpgsql STABLE AS $$
DECLARE
    v_dasar text; v_sat text; v_isi numeric; v_besar numeric; v_sisa numeric;
BEGIN
    SELECT satuan_dasar INTO v_dasar FROM pos.barang WHERE id = p_barang;
    IF p_satuan IS NULL THEN
        SELECT satuan, isi INTO v_sat, v_isi FROM pos.barang_satuan
         WHERE barang_id = p_barang AND isi > 1 AND dihapus_pada IS NULL
         ORDER BY isi LIMIT 1;
    ELSE
        SELECT satuan, isi INTO v_sat, v_isi FROM pos.barang_satuan
         WHERE barang_id = p_barang AND satuan = p_satuan AND dihapus_pada IS NULL;
    END IF;
    IF v_sat IS NULL OR v_isi <= 1 OR p_qty < v_isi THEN
        RETURN trim(to_char(p_qty, 'FM999999990.###'), '.') || ' ' || v_dasar;
    END IF;
    v_besar := trunc(p_qty / v_isi);
    v_sisa  := p_qty - v_besar * v_isi;
    RETURN v_besar || ' ' || v_sat ||
           CASE WHEN v_sisa > 0 THEN ' ' || trim(to_char(v_sisa, 'FM999999990.###'), '.') || ' ' || v_dasar ELSE '' END;
END $$;

-- ---------------------------------------------------------------------
--  5. Penentuan harga jual (aturan yang SAMA dipakai di PosToko.Core/PenentuHarga.cs)
--     Urutan prioritas:
--       a. harga bertingkat khusus cabang   (min_qty terbesar yang <= qty)
--       b. harga bertingkat umum
--       c. harga jual khusus cabang
--       d. harga jual umum
--       e. jika level bukan ECER dan tidak ada harga -> pakai harga ECER
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_harga(p_barang uuid, p_satuan text, p_level text, p_cabang uuid, p_qty numeric DEFAULT 1)
RETURNS numeric LANGUAGE plpgsql STABLE AS $$
DECLARE v numeric;
BEGIN
    SELECT harga INTO v FROM pos.harga_bertingkat
     WHERE barang_id = p_barang AND satuan = p_satuan AND level_kode = p_level
       AND min_qty <= p_qty AND (cabang_id = p_cabang OR cabang_id IS NULL) AND dihapus_pada IS NULL
     ORDER BY (cabang_id IS NULL), min_qty DESC LIMIT 1;
    IF v IS NOT NULL THEN RETURN v; END IF;

    SELECT harga INTO v FROM pos.harga_jual
     WHERE barang_id = p_barang AND satuan = p_satuan AND level_kode = p_level
       AND (cabang_id = p_cabang OR cabang_id IS NULL) AND dihapus_pada IS NULL
     ORDER BY (cabang_id IS NULL) LIMIT 1;
    IF v IS NOT NULL THEN RETURN v; END IF;

    IF p_level <> 'ECER' THEN
        RETURN pos.fn_harga(p_barang, p_satuan, 'ECER', p_cabang, p_qty);
    END IF;
    RETURN NULL;   -- belum ada harga: aplikasi wajib menolak penjualan
END $$;

-- ---------------------------------------------------------------------
--  6. Posting stok: SATU-SATUNYA cara mengubah stok.
--     Mengunci baris stok (FOR UPDATE) supaya 2 kasir yang menjual barang terakhir
--     bersamaan tidak membuat stok minus.
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_posting_stok(
    p_gudang uuid, p_barang uuid, p_masuk numeric, p_keluar numeric,
    p_jenis text, p_ref_no text, p_ref_id uuid, p_hpp_masuk numeric DEFAULT NULL)
RETURNS numeric LANGUAGE plpgsql AS $$
DECLARE
    v_qty numeric; v_hpp numeric; v_cabang uuid; v_kode text; v_saldo numeric;
BEGIN
    SELECT g.cabang_id, c.kode INTO v_cabang, v_kode
      FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id WHERE g.id = p_gudang;

    INSERT INTO pos.stok (gudang_id, barang_id, qty, hpp, cabang_asal)
    VALUES (p_gudang, p_barang, 0, 0, v_kode) ON CONFLICT DO NOTHING;

    SELECT qty, hpp INTO v_qty, v_hpp FROM pos.stok
     WHERE gudang_id = p_gudang AND barang_id = p_barang FOR UPDATE;

    v_saldo := v_qty + p_masuk - p_keluar;

    IF v_saldo < 0 AND p_jenis IN ('JUAL','MUTASI_KELUAR','RETUR_BELI')
       AND NOT pos.fn_setting_bool('stok_boleh_minus', v_cabang, false) THEN
        RAISE EXCEPTION 'Stok tidak cukup untuk %: tersedia %, diminta %',
            (SELECT nama FROM pos.barang WHERE id = p_barang),
            pos.fn_stok_teks(p_barang, v_qty), pos.fn_stok_teks(p_barang, p_keluar)
            USING ERRCODE = 'P0001';
    END IF;

    -- HPP rata-rata bergerak: hanya berubah saat barang masuk dengan harga diketahui
    IF p_masuk > 0 AND p_hpp_masuk IS NOT NULL THEN
        IF v_qty <= 0 THEN
            v_hpp := p_hpp_masuk;
        ELSE
            v_hpp := round((v_qty * v_hpp + p_masuk * p_hpp_masuk) / (v_qty + p_masuk), 4);
        END IF;
    END IF;

    UPDATE pos.stok SET qty = v_saldo, hpp = v_hpp
     WHERE gudang_id = p_gudang AND barang_id = p_barang;

    INSERT INTO pos.stok_kartu (gudang_id, barang_id, jenis, qty_masuk, qty_keluar, saldo, hpp, ref_no, ref_id, cabang_asal)
    VALUES (p_gudang, p_barang, p_jenis, p_masuk, p_keluar, v_saldo, v_hpp, p_ref_no, p_ref_id, v_kode);

    RETURN v_saldo;
END $$;

-- ---------------------------------------------------------------------
--  7. Selesaikan penjualan (nota kasir ATAU faktur): kurangi stok, kunci HPP, cek aturan
--     Dipanggil aplikasi di dalam satu transaksi setelah header + detail + bayar disimpan.
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_selesaikan_penjualan(p_id uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE
    h pos.penjualan%ROWTYPE; d record; v_hpp numeric; v_bayar numeric; v_sisa_limit numeric;
BEGIN
    SELECT * INTO h FROM pos.penjualan WHERE id = p_id FOR UPDATE;
    IF h.status = 'SELESAI' THEN RAISE EXCEPTION 'Nota % sudah selesai', h.no; END IF;
    IF h.status = 'BATAL'   THEN RAISE EXCEPTION 'Nota % sudah dibatalkan', h.no; END IF;

    FOR d IN SELECT pd.*, b.nama FROM pos.penjualan_detail pd JOIN pos.barang b ON b.id = pd.barang_id
              WHERE pd.penjualan_id = p_id AND pd.dihapus_pada IS NULL ORDER BY urut
    LOOP
        SELECT hpp INTO v_hpp FROM pos.stok WHERE gudang_id = h.gudang_id AND barang_id = d.barang_id;
        v_hpp := COALESCE(v_hpp, 0);

        -- tolak jual di bawah modal: harga per satuan dasar (setelah diskon, TANPA PPN) vs HPP
        IF v_hpp > 0 AND (d.jumlah / d.qty_dasar)
                         * (CASE WHEN h.harga_termasuk_ppn AND h.total > 0 THEN h.dpp / h.total ELSE 1 END) < v_hpp
           AND NOT pos.fn_setting_bool('boleh_jual_dibawah_hpp', h.cabang_id, false) THEN
            RAISE EXCEPTION 'Harga % di bawah modal (HPP)', d.nama USING ERRCODE = 'P0002';
        END IF;

        PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, 0, d.qty_dasar, 'JUAL', h.no, h.id);
        UPDATE pos.penjualan_detail SET hpp = v_hpp WHERE id = d.id;
    END LOOP;

    IF h.cara_bayar = 'TUNAI' THEN
        SELECT COALESCE(sum(jumlah), 0) INTO v_bayar FROM pos.penjualan_bayar
         WHERE penjualan_id = p_id AND dihapus_pada IS NULL;
        IF v_bayar < h.total THEN
            RAISE EXCEPTION 'Pembayaran kurang: total %, dibayar %', h.total, v_bayar USING ERRCODE = 'P0003';
        END IF;
    ELSE
        IF h.pelanggan_id IS NULL THEN RAISE EXCEPTION 'Penjualan kredit wajib memilih pelanggan'; END IF;
        SELECT p.limit_kredit - COALESCE((SELECT sum(sisa) FROM pos.v_piutang v WHERE v.pelanggan_id = p.id), 0)
          INTO v_sisa_limit FROM pos.pelanggan p WHERE p.id = h.pelanggan_id;
        IF h.total > v_sisa_limit AND pos.fn_setting_bool('limit_kredit_wajib', h.cabang_id, true) THEN
            RAISE EXCEPTION 'Melebihi limit kredit pelanggan (sisa limit %)', v_sisa_limit USING ERRCODE = 'P0004';
        END IF;
    END IF;

    UPDATE pos.penjualan SET status = 'SELESAI' WHERE id = p_id;
END $$;

-- Batal nota yang sudah selesai: stok dikembalikan
CREATE OR REPLACE FUNCTION fn_batal_penjualan(p_id uuid, p_oleh uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE h pos.penjualan%ROWTYPE; d record;
BEGIN
    SELECT * INTO h FROM pos.penjualan WHERE id = p_id FOR UPDATE;
    IF h.status = 'BATAL' THEN RETURN; END IF;
    IF h.status = 'SELESAI' THEN
        FOR d IN SELECT * FROM pos.penjualan_detail WHERE penjualan_id = p_id AND dihapus_pada IS NULL LOOP
            PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, d.qty_dasar, 0, 'RETUR_JUAL', h.no || '/BATAL', h.id);
        END LOOP;
    END IF;
    UPDATE pos.penjualan SET status = 'BATAL', dibatalkan_oleh = p_oleh WHERE id = p_id;
END $$;

-- ---------------------------------------------------------------------
--  8. Selesaikan penerimaan barang: tambah stok, hitung HPP, update sisa PO
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_selesaikan_pembelian(p_id uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE h pos.pembelian%ROWTYPE; d record; v_sisa numeric;
BEGIN
    SELECT * INTO h FROM pos.pembelian WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DRAFT' THEN RAISE EXCEPTION 'Penerimaan % tidak berstatus DRAFT', h.no; END IF;

    FOR d IN SELECT * FROM pos.pembelian_detail WHERE pembelian_id = p_id AND dihapus_pada IS NULL LOOP
        -- HPP per satuan dasar = harga per satuan beli / isi
        PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, d.qty_dasar, 0, 'BELI', h.no, h.id,
                                    round(d.harga / d.isi, 4));
        IF h.pesanan_id IS NOT NULL THEN
            UPDATE pos.pesanan_beli_detail SET qty_diterima = qty_diterima + d.qty_dasar / isi
             WHERE pesanan_id = h.pesanan_id AND barang_id = d.barang_id AND dihapus_pada IS NULL;
        END IF;
    END LOOP;

    IF h.pesanan_id IS NOT NULL THEN
        SELECT sum(greatest(qty - qty_diterima, 0)) INTO v_sisa FROM pos.pesanan_beli_detail
         WHERE pesanan_id = h.pesanan_id AND dihapus_pada IS NULL;
        UPDATE pos.pesanan_beli SET status = CASE WHEN v_sisa > 0 THEN 'SEBAGIAN' ELSE 'SELESAI' END
         WHERE id = h.pesanan_id;
    END IF;

    UPDATE pos.pembelian SET status = 'SELESAI' WHERE id = p_id;
END $$;

-- ---------------------------------------------------------------------
--  9. Mutasi antar cabang
--     kirim  : dijalankan di server cabang PENGIRIM  -> stok asal berkurang
--     terima : dijalankan di server cabang PENERIMA  -> stok tujuan bertambah (HPP ikut dari pengirim)
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_kirim_mutasi(p_id uuid, p_oleh uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE h pos.mutasi%ROWTYPE; d record;
BEGIN
    SELECT * INTO h FROM pos.mutasi WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DRAFT' THEN RAISE EXCEPTION 'Mutasi % sudah dikirim/batal', h.no; END IF;
    FOR d IN SELECT * FROM pos.mutasi_detail WHERE mutasi_id = p_id AND dihapus_pada IS NULL LOOP
        -- simpan HPP pengirim di baris mutasi, supaya cabang penerima bisa memakainya
        UPDATE pos.mutasi_detail SET hpp = (SELECT hpp FROM pos.stok WHERE gudang_id = h.dari_gudang_id AND barang_id = d.barang_id)
         WHERE id = d.id;
        PERFORM pos.fn_posting_stok(h.dari_gudang_id, d.barang_id, 0, d.qty_kirim * d.isi, 'MUTASI_KELUAR', h.no, h.id);
    END LOOP;
    UPDATE pos.mutasi SET status = 'DIKIRIM', tgl_kirim = now(), dikirim_oleh = p_oleh WHERE id = p_id;
END $$;

CREATE OR REPLACE FUNCTION fn_terima_mutasi(p_terima_id uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE t pos.mutasi_terima%ROWTYPE; h pos.mutasi%ROWTYPE; d record;
BEGIN
    SELECT * INTO t FROM pos.mutasi_terima WHERE id = p_terima_id FOR UPDATE;
    SELECT * INTO h FROM pos.mutasi WHERE id = t.mutasi_id;
    IF h.status <> 'DIKIRIM' THEN RAISE EXCEPTION 'Mutasi % belum dikirim', h.no; END IF;
    IF t.status = 'SELESAI' THEN RAISE EXCEPTION 'Mutasi % sudah diterima', h.no; END IF;
    FOR d IN SELECT md.barang_id, md.isi, md.hpp, td.qty_terima
               FROM pos.mutasi_terima_detail td JOIN pos.mutasi_detail md ON md.id = td.mutasi_detail_id
              WHERE td.mutasi_terima_id = p_terima_id AND td.dihapus_pada IS NULL
    LOOP
        -- HPP ikut dari pengirim (kolom mutasi_detail.hpp, tersinkron lewat VPS)
        IF d.qty_terima > 0 THEN
            PERFORM pos.fn_posting_stok(h.ke_gudang_id, d.barang_id, d.qty_terima * d.isi, 0, 'MUTASI_MASUK', h.no, h.id, d.hpp);
        END IF;
    END LOOP;
    UPDATE pos.mutasi_terima SET status = 'SELESAI', tgl_terima = now() WHERE id = p_terima_id;
END $$;

-- ---------------------------------------------------------------------
--  10. Posting stok opname: stok disamakan dengan hitungan fisik
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_posting_opname(p_id uuid, p_disetujui uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE h pos.opname%ROWTYPE; d record; v_now numeric; v_selisih numeric;
BEGIN
    SELECT * INTO h FROM pos.opname WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DIAJUKAN' THEN RAISE EXCEPTION 'Opname % belum diajukan', h.no; END IF;
    FOR d IN SELECT * FROM pos.opname_detail WHERE opname_id = p_id AND qty_fisik IS NOT NULL AND dihapus_pada IS NULL LOOP
        -- Selisih = fisik - stok sistem yang DIKUNCI saat hitung dimulai.
        -- Transaksi yang terjadi selama hitung tetap tercatat sendiri, jadi tidak dobel.
        v_selisih := d.qty_fisik - d.qty_sistem;
        IF v_selisih > 0 THEN
            PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, v_selisih, 0, 'OPNAME', h.no, h.id);
        ELSIF v_selisih < 0 THEN
            PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, 0, -v_selisih, 'OPNAME', h.no, h.id);
        END IF;
    END LOOP;
    UPDATE pos.opname SET status = 'DIPOSTING', disetujui_oleh = p_disetujui WHERE id = p_id;
END $$;

-- ---------------------------------------------------------------------
--  11. Retur
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_selesaikan_retur(p_id uuid) RETURNS void LANGUAGE plpgsql AS $$
DECLARE h pos.retur%ROWTYPE; d record;
BEGIN
    SELECT * INTO h FROM pos.retur WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DRAFT' THEN RAISE EXCEPTION 'Retur % tidak berstatus DRAFT', h.no; END IF;
    FOR d IN SELECT * FROM pos.retur_detail WHERE retur_id = p_id AND dihapus_pada IS NULL LOOP
        IF h.jenis = 'JUAL' AND d.kembali_ke_stok THEN
            PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, d.qty * d.isi, 0, 'RETUR_JUAL', h.no, h.id);
        ELSIF h.jenis = 'BELI' THEN
            PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, 0, d.qty * d.isi, 'RETUR_BELI', h.no, h.id);
        END IF;
    END LOOP;
    UPDATE pos.retur SET status = 'SELESAI' WHERE id = p_id;
END $$;

-- ---------------------------------------------------------------------
--  12. VIEW untuk laporan & layar
-- ---------------------------------------------------------------------
-- Sisa piutang per faktur kredit
CREATE OR REPLACE VIEW v_piutang AS
SELECT p.id AS penjualan_id, p.no, p.cabang_id, p.pelanggan_id, p.tanggal::date AS tanggal, p.jatuh_tempo,
       p.total,
       COALESCE((SELECT sum(r.total) FROM pos.retur r
                  WHERE r.penjualan_id = p.id AND r.status = 'SELESAI' AND r.penyelesaian = 'POTONG_TAGIHAN'), 0) AS retur,
       COALESCE((SELECT sum(a.jumlah) FROM pos.pembayaran_alokasi a JOIN pos.pembayaran b ON b.id = a.pembayaran_id
                  WHERE a.penjualan_id = p.id AND a.dihapus_pada IS NULL AND b.dihapus_pada IS NULL), 0) AS dibayar,
       p.total
       - COALESCE((SELECT sum(r.total) FROM pos.retur r
                  WHERE r.penjualan_id = p.id AND r.status = 'SELESAI' AND r.penyelesaian = 'POTONG_TAGIHAN'), 0)
       - COALESCE((SELECT sum(a.jumlah) FROM pos.pembayaran_alokasi a JOIN pos.pembayaran b ON b.id = a.pembayaran_id
                  WHERE a.penjualan_id = p.id AND a.dihapus_pada IS NULL AND b.dihapus_pada IS NULL), 0) AS sisa,
       greatest(current_date - p.jatuh_tempo, 0) AS hari_lewat
  FROM pos.penjualan p
 WHERE p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI' AND p.dihapus_pada IS NULL;

-- Stok per gudang dengan teks satuan besar (layar Barang & Opname)
CREATE OR REPLACE VIEW v_stok AS
SELECT s.gudang_id, g.cabang_id, c.kode AS cabang_kode, s.barang_id, b.kode, b.nama, b.satuan_dasar,
       s.qty, s.hpp, round(s.qty * s.hpp, 2) AS nilai,
       pos.fn_stok_teks(s.barang_id, s.qty) AS stok_teks,
       (s.qty <= b.stok_minimum) AS menipis
  FROM pos.stok s
  JOIN pos.gudang g ON g.id = s.gudang_id
  JOIN pos.cabang c ON c.id = g.cabang_id
  JOIN pos.barang b ON b.id = s.barang_id;

-- Status mutasi gabungan (pengirim + penerima)
CREATE OR REPLACE VIEW v_mutasi AS
SELECT m.*, CASE WHEN m.status = 'BATAL' THEN 'BATAL'
                 WHEN t.status = 'SELESAI' THEN 'SELESAI'
                 WHEN m.status = 'DIKIRIM' THEN 'DIKIRIM'
                 ELSE 'DRAFT' END AS status_gabungan,
       t.tgl_terima
  FROM pos.mutasi m LEFT JOIN pos.mutasi_terima t ON t.mutasi_id = m.id AND t.dihapus_pada IS NULL;

-- Ringkasan penjualan harian per cabang (Beranda & laporan harian)
CREATE OR REPLACE VIEW v_penjualan_harian AS
SELECT p.cabang_id, p.tanggal::date AS tanggal, count(*) AS jumlah_nota, sum(p.total) AS omzet,
       sum(p.total - p.ppn) - COALESCE(sum(x.hpp_total), 0) AS laba_kotor
  FROM pos.penjualan p
  LEFT JOIN LATERAL (SELECT sum(d.qty_dasar * d.hpp) AS hpp_total FROM pos.penjualan_detail d
                      WHERE d.penjualan_id = p.id AND d.dihapus_pada IS NULL) x ON true
 WHERE p.status = 'SELESAI' AND p.dihapus_pada IS NULL
 GROUP BY p.cabang_id, p.tanggal::date;

-- ---------------------------------------------------------------------
--  13. Notifikasi real-time: harga/barang berubah -> kasir memuat ulang (LISTEN harga_berubah)
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION trg_notify_harga() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    PERFORM pg_notify('harga_berubah', NEW.barang_id::text);
    RETURN NEW;
END $$;
CREATE TRIGGER notify_harga AFTER INSERT OR UPDATE ON harga_jual FOR EACH ROW EXECUTE FUNCTION trg_notify_harga();
CREATE TRIGGER notify_harga AFTER INSERT OR UPDATE ON harga_bertingkat FOR EACH ROW EXECUTE FUNCTION trg_notify_harga();
CREATE TRIGGER notify_harga AFTER INSERT OR UPDATE ON barang_satuan FOR EACH ROW EXECUTE FUNCTION trg_notify_harga();

CREATE OR REPLACE FUNCTION trg_notify_penjualan() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF NEW.status = 'SELESAI' AND (OLD.status IS DISTINCT FROM 'SELESAI') THEN
        PERFORM pg_notify('penjualan_baru', NEW.cabang_id::text);
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER notify_penjualan AFTER UPDATE ON penjualan FOR EACH ROW EXECUTE FUNCTION trg_notify_penjualan();

-- Catat perubahan harga ke riwayat
CREATE OR REPLACE FUNCTION trg_riwayat_harga() RETURNS trigger LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' OR NEW.harga IS DISTINCT FROM OLD.harga THEN
        INSERT INTO pos.harga_riwayat (barang_id, satuan, level_kode, cabang_id, harga_lama, harga_baru, diubah_oleh)
        VALUES (NEW.barang_id, NEW.satuan, NEW.level_kode, NEW.cabang_id,
                CASE WHEN TG_OP = 'UPDATE' THEN OLD.harga END, NEW.harga,
                NULLIF(current_setting('pos.pengguna_id', true), '')::uuid);
    END IF;
    RETURN NEW;
END $$;
CREATE TRIGGER riwayat_harga AFTER INSERT OR UPDATE ON harga_jual FOR EACH ROW EXECUTE FUNCTION trg_riwayat_harga();
