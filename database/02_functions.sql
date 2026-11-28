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

-- Versi yang memakai JAM SERVER (bukan jam komputer kasir yang bisa salah):
--   fn_no_otomatis('KPG','T01','YYMMDD') -> 'KPG-T01-261127-0001'
--   fn_no_otomatis('KPG','PLG','')       -> 'KPG-PLG-0001'
CREATE OR REPLACE FUNCTION fn_no_otomatis(p_cabang text, p_jenis text, p_pola text)
RETURNS text LANGUAGE plpgsql AS $$
DECLARE v_periode text := CASE WHEN p_pola = '' THEN '' ELSE to_char(now(), p_pola) END; v_no int;
BEGIN
    INSERT INTO pos.nomor_dokumen (cabang_kode, jenis, periode, terakhir)
    VALUES (p_cabang, p_jenis, v_periode, 1)
    ON CONFLICT (cabang_kode, jenis, periode)
    DO UPDATE SET terakhir = pos.nomor_dokumen.terakhir + 1
    RETURNING terakhir INTO v_no;
    IF v_periode = '' THEN
        RETURN format('%s-%s-%s', p_cabang, p_jenis, lpad(v_no::text, 4, '0'));
    END IF;
    RETURN format('%s-%s-%s-%s', p_cabang, p_jenis, v_periode, lpad(v_no::text, 4, '0'));
END $$;

-- Kode cabang server ini (NULL jika belum diatur, mis. database percobaan satu-untuk-semua)
CREATE OR REPLACE FUNCTION fn_server_cabang() RETURNS text LANGUAGE sql STABLE AS $$
    SELECT cabang_kode FROM pos.server_identitas LIMIT 1
$$;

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
RETURNS numeric LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE
    v_qty numeric; v_hpp numeric; v_cabang uuid; v_kode text; v_saldo numeric;
BEGIN
    SELECT g.cabang_id, c.kode INTO v_cabang, v_kode
      FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id WHERE g.id = p_gudang;

    -- Stok hanya boleh diubah di server cabang pemiliknya (aturan kepemilikan sinkron).
    IF pos.fn_server_cabang() IS NOT NULL AND pos.fn_server_cabang() <> v_kode THEN
        RAISE EXCEPTION 'Stok cabang % hanya boleh diubah dari server cabang % (server ini: %)',
            v_kode, v_kode, pos.fn_server_cabang() USING ERRCODE = 'P0005';
    END IF;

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
CREATE OR REPLACE FUNCTION fn_selesaikan_penjualan(p_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE
    h pos.penjualan%ROWTYPE; d record; v_hpp numeric; v_bayar numeric; v_nontunai numeric; v_sisa_limit numeric;
BEGIN
    SELECT * INTO h FROM pos.penjualan WHERE id = p_id FOR UPDATE;
    IF h.status = 'SELESAI' THEN RAISE EXCEPTION 'Nota % sudah selesai', h.no; END IF;
    IF h.status = 'BATAL'   THEN RAISE EXCEPTION 'Nota % sudah dibatalkan', h.no; END IF;
    IF NOT EXISTS (SELECT 1 FROM pos.penjualan_detail WHERE penjualan_id = p_id AND dihapus_pada IS NULL) THEN
        RAISE EXCEPTION 'Nota % masih kosong', h.no USING ERRCODE = 'P0001';
    END IF;

    FOR d IN SELECT pd.*, b.nama FROM pos.penjualan_detail pd JOIN pos.barang b ON b.id = pd.barang_id
              WHERE pd.penjualan_id = p_id AND pd.dihapus_pada IS NULL ORDER BY urut
    LOOP
        SELECT hpp INTO v_hpp FROM pos.stok WHERE gudang_id = h.gudang_id AND barang_id = d.barang_id;
        v_hpp := COALESCE(v_hpp, 0);

        -- tolak jual di bawah modal: harga per satuan dasar (setelah diskon, TANPA PPN) vs HPP
        IF v_hpp > 0 AND (d.jumlah / d.qty_dasar)
                         * (CASE WHEN h.subtotal > 0 THEN (h.subtotal - h.diskon_nota) / h.subtotal ELSE 1 END)
                         * (CASE WHEN h.harga_termasuk_ppn AND h.total > 0 THEN h.dpp / h.total ELSE 1 END) < v_hpp
           AND NOT pos.fn_setting_bool('boleh_jual_dibawah_hpp', h.cabang_id, false) THEN
            RAISE EXCEPTION 'Harga % di bawah modal (HPP)', d.nama USING ERRCODE = 'P0002';
        END IF;

        PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, 0, d.qty_dasar, 'JUAL', h.no, h.id);
        UPDATE pos.penjualan_detail SET hpp = v_hpp WHERE id = d.id;
    END LOOP;

    SELECT COALESCE(sum(jumlah), 0), COALESCE(sum(jumlah) FILTER (WHERE metode <> 'TUNAI'), 0)
      INTO v_bayar, v_nontunai
      FROM pos.penjualan_bayar WHERE penjualan_id = p_id AND dihapus_pada IS NULL;
    IF v_nontunai > h.total THEN
        RAISE EXCEPTION 'Pembayaran non-tunai melebihi total' USING ERRCODE = 'P0003';
    END IF;

    IF h.cara_bayar = 'TUNAI' THEN
        IF v_bayar < h.total THEN
            RAISE EXCEPTION 'Pembayaran kurang: total %, dibayar %', h.total, v_bayar USING ERRCODE = 'P0003';
        END IF;
        UPDATE pos.penjualan SET kembalian = v_bayar - h.total WHERE id = p_id;
    ELSE
        IF h.pelanggan_id IS NULL THEN
            RAISE EXCEPTION 'Penjualan kredit wajib memilih pelanggan' USING ERRCODE = 'P0004';
        END IF;
        IF v_bayar >= h.total THEN
            RAISE EXCEPTION 'Sudah dibayar penuh, pilih cara bayar TUNAI' USING ERRCODE = 'P0003';
        END IF;
        SELECT p.limit_kredit - COALESCE((SELECT sum(sisa) FROM pos.v_piutang v WHERE v.pelanggan_id = p.id), 0)
          INTO v_sisa_limit FROM pos.pelanggan p WHERE p.id = h.pelanggan_id;
        IF (h.total - v_bayar) > v_sisa_limit AND pos.fn_setting_bool('limit_kredit_wajib', h.cabang_id, true) THEN
            RAISE EXCEPTION 'Melebihi limit kredit pelanggan (sisa limit %)', to_char(v_sisa_limit, 'FM999G999G999G990')
                USING ERRCODE = 'P0004';
        END IF;
        UPDATE pos.penjualan SET kembalian = 0 WHERE id = p_id;
    END IF;

    UPDATE pos.penjualan SET status = 'SELESAI' WHERE id = p_id;
END $$;

-- Batal nota yang sudah selesai: stok dikembalikan
CREATE OR REPLACE FUNCTION fn_batal_penjualan(p_id uuid, p_oleh uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE h pos.penjualan%ROWTYPE; d record;
BEGIN
    SELECT * INTO h FROM pos.penjualan WHERE id = p_id FOR UPDATE;
    IF h.status = 'BATAL' THEN RETURN; END IF;
    IF EXISTS (SELECT 1 FROM pos.retur WHERE penjualan_id = p_id AND status = 'SELESAI') THEN
        RAISE EXCEPTION 'Nota % sudah pernah diretur, tidak bisa dibatalkan', h.no USING ERRCODE = 'P0001';
    END IF;
    IF EXISTS (SELECT 1 FROM pos.pembayaran_alokasi a WHERE a.penjualan_id = p_id AND a.dihapus_pada IS NULL) THEN
        RAISE EXCEPTION 'Faktur % sudah ada pembayaran piutang, tidak bisa dibatalkan', h.no USING ERRCODE = 'P0001';
    END IF;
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
CREATE OR REPLACE FUNCTION fn_selesaikan_pembelian(p_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE h pos.pembelian%ROWTYPE; d record;
BEGIN
    SELECT * INTO h FROM pos.pembelian WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DRAFT' THEN RAISE EXCEPTION 'Penerimaan % tidak berstatus DRAFT', h.no; END IF;

    FOR d IN SELECT * FROM pos.pembelian_detail WHERE pembelian_id = p_id AND dihapus_pada IS NULL LOOP
        -- HPP per satuan dasar = harga per satuan beli / isi
        PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, d.qty_dasar, 0, 'BELI', h.no, h.id,
                                    round(d.harga / d.isi, 4));
        -- Catatan: PO (milik Pusat) TIDAK diubah di sini. Jumlah diterima dihitung dari penerimaan
        -- lewat view v_po_detail, supaya aturan kepemilikan sinkron tetap terjaga.
    END LOOP;

    UPDATE pos.pembelian SET status = 'SELESAI' WHERE id = p_id;
END $$;

-- ---------------------------------------------------------------------
--  9. Mutasi antar cabang
--     kirim  : dijalankan di server cabang PENGIRIM  -> stok asal berkurang
--     terima : dijalankan di server cabang PENERIMA  -> stok tujuan bertambah (HPP ikut dari pengirim)
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_kirim_mutasi(p_id uuid, p_oleh uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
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

CREATE OR REPLACE FUNCTION fn_terima_mutasi(p_terima_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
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
CREATE OR REPLACE FUNCTION fn_posting_opname(p_id uuid, p_disetujui uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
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
CREATE OR REPLACE FUNCTION fn_selesaikan_retur(p_id uuid) RETURNS void
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE h pos.retur%ROWTYPE; d record; v_jual numeric; v_sudah numeric; v_status text;
BEGIN
    SELECT * INTO h FROM pos.retur WHERE id = p_id FOR UPDATE;
    IF h.status <> 'DRAFT' THEN RAISE EXCEPTION 'Retur % tidak berstatus DRAFT', h.no; END IF;
    IF h.jenis = 'JUAL' THEN
        SELECT status INTO v_status FROM pos.penjualan WHERE id = h.penjualan_id;
        IF v_status <> 'SELESAI' THEN RAISE EXCEPTION 'Nota asal belum selesai / sudah batal' USING ERRCODE = 'P0001'; END IF;
    END IF;
    FOR d IN SELECT rd.*, b.nama FROM pos.retur_detail rd JOIN pos.barang b ON b.id = rd.barang_id
              WHERE rd.retur_id = p_id AND rd.dihapus_pada IS NULL LOOP
        IF h.jenis = 'JUAL' THEN
            -- qty retur (satuan dasar) tidak boleh melebihi yang dibeli dikurangi retur sebelumnya
            SELECT COALESCE(sum(qty_dasar), 0) INTO v_jual FROM pos.penjualan_detail
             WHERE penjualan_id = h.penjualan_id AND barang_id = d.barang_id AND dihapus_pada IS NULL;
            SELECT COALESCE(sum(rd2.qty * rd2.isi), 0) INTO v_sudah
              FROM pos.retur_detail rd2 JOIN pos.retur r2 ON r2.id = rd2.retur_id
             WHERE r2.penjualan_id = h.penjualan_id AND r2.status = 'SELESAI' AND rd2.barang_id = d.barang_id
               AND rd2.dihapus_pada IS NULL;
            IF d.qty * d.isi > v_jual - v_sudah THEN
                RAISE EXCEPTION 'Retur % melebihi yang dibeli (sisa yang bisa diretur % )', d.nama,
                    pos.fn_stok_teks(d.barang_id, v_jual - v_sudah) USING ERRCODE = 'P0001';
            END IF;
            IF d.kembali_ke_stok THEN
                PERFORM pos.fn_posting_stok(h.gudang_id, d.barang_id, d.qty * d.isi, 0, 'RETUR_JUAL', h.no, h.id);
            END IF;
        ELSE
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
SELECT x.*, x.total - x.retur - x.dibayar AS sisa,
       greatest(current_date - x.jatuh_tempo, 0) AS hari_lewat
  FROM (
    SELECT p.id AS penjualan_id, p.no, p.cabang_id, p.pelanggan_id, p.tanggal::date AS tanggal, p.jatuh_tempo,
           p.total,
           COALESCE((SELECT sum(r.total) FROM pos.retur r
                      WHERE r.penjualan_id = p.id AND r.status = 'SELESAI' AND r.penyelesaian = 'POTONG_TAGIHAN'), 0) AS retur,
           COALESCE((SELECT sum(a.jumlah) FROM pos.pembayaran_alokasi a JOIN pos.pembayaran b ON b.id = a.pembayaran_id
                      WHERE a.penjualan_id = p.id AND a.dihapus_pada IS NULL AND b.dihapus_pada IS NULL), 0)
         + COALESCE((SELECT sum(pb.jumlah) FROM pos.penjualan_bayar pb               -- uang muka saat transaksi
                      WHERE pb.penjualan_id = p.id AND pb.dihapus_pada IS NULL), 0) AS dibayar
      FROM pos.penjualan p
     WHERE p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI' AND p.dihapus_pada IS NULL
  ) x;

-- Sisa hutang per penerimaan barang kredit (HANYA untuk BO Pusat)
CREATE OR REPLACE VIEW v_hutang AS
SELECT x.*, x.total - x.retur - x.dibayar AS sisa,
       greatest(current_date - x.jatuh_tempo, 0) AS hari_lewat
  FROM (
    SELECT p.id AS pembelian_id, p.no, p.cabang_id, p.supplier_id, p.tanggal, p.jatuh_tempo, p.no_faktur_supplier,
           p.total,
           COALESCE((SELECT sum(r.total) FROM pos.retur r
                      WHERE r.pembelian_id = p.id AND r.status = 'SELESAI' AND r.penyelesaian = 'POTONG_TAGIHAN'), 0) AS retur,
           COALESCE((SELECT sum(a.jumlah) FROM pos.pembayaran_alokasi a JOIN pos.pembayaran b ON b.id = a.pembayaran_id
                      WHERE a.pembelian_id = p.id AND a.dihapus_pada IS NULL AND b.dihapus_pada IS NULL), 0) AS dibayar
      FROM pos.pembelian p
     WHERE p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI' AND p.dihapus_pada IS NULL
  ) x;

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

-- Versi TANPA HPP / laba untuk kasir & BO toko
CREATE OR REPLACE VIEW v_stok_toko AS
SELECT s.gudang_id, g.cabang_id, c.kode AS cabang_kode, s.barang_id, b.kode, b.nama, b.satuan_dasar,
       s.qty, pos.fn_stok_teks(s.barang_id, s.qty) AS stok_teks, (s.qty <= b.stok_minimum) AS menipis
  FROM pos.stok s
  JOIN pos.gudang g ON g.id = s.gudang_id
  JOIN pos.cabang c ON c.id = g.cabang_id
  JOIN pos.barang b ON b.id = s.barang_id;

CREATE OR REPLACE VIEW v_penjualan_harian_toko AS
SELECT p.cabang_id, p.tanggal::date AS tanggal, count(*) AS jumlah_nota, sum(p.total) AS omzet
  FROM pos.penjualan p
 WHERE p.status = 'SELESAI' AND p.dihapus_pada IS NULL
 GROUP BY p.cabang_id, p.tanggal::date;

-- Mutasi dengan selisih kirim vs terima per baris
CREATE OR REPLACE VIEW v_mutasi_detail AS
SELECT md.id AS mutasi_detail_id, md.mutasi_id, md.barang_id, b.kode, b.nama, md.satuan, md.isi, md.qty_kirim,
       td.qty_terima, COALESCE(td.qty_terima, md.qty_kirim) - md.qty_kirim AS selisih, td.keterangan AS keterangan_terima
  FROM pos.mutasi_detail md
  JOIN pos.barang b ON b.id = md.barang_id
  LEFT JOIN pos.mutasi_terima t ON t.mutasi_id = md.mutasi_id AND t.dihapus_pada IS NULL
  LEFT JOIN pos.mutasi_terima_detail td ON td.mutasi_terima_id = t.id AND td.mutasi_detail_id = md.id
 WHERE md.dihapus_pada IS NULL;

-- Sisa PO dihitung dari penerimaan (tanpa kolom harga -> aman untuk toko)
CREATE OR REPLACE VIEW v_po_detail AS
SELECT d.id, d.pesanan_id, d.barang_id, b.kode, b.nama, b.satuan_dasar, d.satuan, d.isi, d.qty,
       COALESCE(t.diterima, 0) AS diterima, greatest(d.qty - COALESCE(t.diterima, 0), 0) AS sisa
  FROM pos.pesanan_beli_detail d
  JOIN pos.barang b ON b.id = d.barang_id
  LEFT JOIN LATERAL (SELECT sum(pd.qty * pd.isi) / d.isi AS diterima
                       FROM pos.pembelian_detail pd JOIN pos.pembelian p ON p.id = pd.pembelian_id
                      WHERE pd.pesanan_detail_id = d.id AND p.status = 'SELESAI' AND pd.dihapus_pada IS NULL) t ON true
 WHERE d.dihapus_pada IS NULL;

CREATE OR REPLACE VIEW v_po AS
SELECT po.id, po.no, po.cabang_id, c.kode AS cabang_kode, po.tanggal, po.supplier_id, s.nama AS supplier,
       po.kirim_paling_lambat, po.tempo_hari, po.status, po.keterangan,
       CASE WHEN po.status IN ('BATAL','SELESAI') THEN po.status
            WHEN NOT EXISTS (SELECT 1 FROM pos.v_po_detail d WHERE d.pesanan_id = po.id AND d.sisa > 0) THEN 'SELESAI'
            WHEN EXISTS (SELECT 1 FROM pos.v_po_detail d WHERE d.pesanan_id = po.id AND d.diterima > 0) THEN 'SEBAGIAN'
            ELSE 'BUKA' END AS status_gabungan
  FROM pos.pesanan_beli po JOIN pos.cabang c ON c.id = po.cabang_id JOIN pos.supplier s ON s.id = po.supplier_id
 WHERE po.dihapus_pada IS NULL;

-- ---------------------------------------------------------------------
--  12b. Penerimaan barang di TOKO dari PO Pusat.
--       Petugas toko hanya mengisi jumlah diterima; HARGA diambil dari PO (toko tidak melihat harga beli).
--       p_baris: [{"pesanan_detail_id": "...", "qty": 10, "catatan": "...", "exp_batch": "..."}]
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_terima_dari_po(
    p_po uuid, p_gudang uuid, p_baris jsonb, p_no_faktur text, p_kendaraan text, p_diperiksa text,
    p_oleh uuid, p_cara_bayar text DEFAULT 'KREDIT')
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE
    po pos.pesanan_beli%ROWTYPE; v_id uuid; v_kode text; v_cabang uuid; b jsonb; d pos.pesanan_beli_detail%ROWTYPE;
    v_urut int := 0; v_sub numeric := 0; v_ppn numeric; v_ppn_persen numeric; v_tempo int; v_qty numeric;
BEGIN
    SELECT * INTO po FROM pos.pesanan_beli WHERE id = p_po FOR UPDATE;
    IF po.id IS NULL THEN RAISE EXCEPTION 'PO tidak ditemukan' USING ERRCODE = 'P0001'; END IF;
    IF (SELECT status_gabungan FROM pos.v_po WHERE id = p_po) NOT IN ('BUKA','SEBAGIAN') THEN
        RAISE EXCEPTION 'PO % sudah selesai / dibatalkan', po.no USING ERRCODE = 'P0001';
    END IF;
    SELECT g.cabang_id, c.kode INTO v_cabang, v_kode FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id WHERE g.id = p_gudang;
    IF v_cabang <> po.cabang_id THEN
        RAISE EXCEPTION 'PO % untuk cabang lain', po.no USING ERRCODE = 'P0001';
    END IF;
    SELECT COALESCE(NULLIF(tempo_hari, 0), po.tempo_hari) INTO v_tempo FROM pos.supplier WHERE id = po.supplier_id;

    INSERT INTO pos.pembelian (no, cabang_id, gudang_id, supplier_id, no_faktur_supplier, pesanan_id, cara_bayar,
                               jatuh_tempo, kendaraan, diperiksa_oleh, dibuat_oleh, cabang_asal)
    VALUES (pos.fn_no_otomatis(v_kode, 'BPB', 'YYMM'), v_cabang, p_gudang, po.supplier_id, p_no_faktur, po.id,
            p_cara_bayar, CASE WHEN p_cara_bayar = 'KREDIT' THEN current_date + v_tempo END,
            p_kendaraan, p_diperiksa, p_oleh, v_kode)
    RETURNING id INTO v_id;

    FOR b IN SELECT * FROM jsonb_array_elements(p_baris) LOOP
        v_qty := (b->>'qty')::numeric;
        CONTINUE WHEN v_qty IS NULL OR v_qty <= 0;
        SELECT * INTO d FROM pos.pesanan_beli_detail
         WHERE id = (b->>'pesanan_detail_id')::uuid AND pesanan_id = p_po AND dihapus_pada IS NULL;
        IF d.id IS NULL THEN RAISE EXCEPTION 'Baris PO tidak cocok' USING ERRCODE = 'P0001'; END IF;
        IF v_qty > (SELECT sisa FROM pos.v_po_detail WHERE id = d.id) * 1.2 THEN   -- toleransi lebih kirim 20%
            RAISE EXCEPTION 'Jumlah diterima % jauh melebihi sisa PO', (SELECT nama FROM pos.barang WHERE id = d.barang_id)
                USING ERRCODE = 'P0001';
        END IF;
        v_urut := v_urut + 1;
        INSERT INTO pos.pembelian_detail (pembelian_id, urut, barang_id, satuan, isi, qty, harga, jumlah,
                                          pesanan_detail_id, exp_batch, catatan, cabang_asal)
        VALUES (v_id, v_urut, d.barang_id, d.satuan, d.isi, v_qty, d.harga, round(v_qty * d.harga, 2),
                d.id, b->>'exp_batch', b->>'catatan', v_kode);
        v_sub := v_sub + round(v_qty * d.harga, 2);
    END LOOP;
    IF v_urut = 0 THEN RAISE EXCEPTION 'Belum ada jumlah barang yang diterima' USING ERRCODE = 'P0001'; END IF;

    v_ppn_persen := CASE WHEN po.subtotal > 0 THEN round(po.ppn * 100 / po.subtotal) ELSE 0 END;
    v_ppn := round(v_sub * v_ppn_persen / 100);
    UPDATE pos.pembelian SET subtotal = v_sub, ppn = v_ppn, total = v_sub + v_ppn WHERE id = v_id;
    PERFORM pos.fn_selesaikan_pembelian(v_id);
    RETURN v_id;
END $$;

-- ---------------------------------------------------------------------
--  12c. Stok opname
--   mulai   : kunci stok sistem saat ini untuk barang yang dihitung (semua / per kategori)
--   setujui : dijalankan Owner (BO Pusat) -> baris persetujuan turun ke toko lewat sinkron
--   proses  : dijalankan server toko (otomatis oleh PosToko.Sync) -> stok disesuaikan di server pemiliknya
-- ---------------------------------------------------------------------
CREATE OR REPLACE FUNCTION fn_mulai_opname(p_gudang uuid, p_kategori uuid[], p_keterangan text, p_oleh uuid)
RETURNS uuid LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE v_id uuid; v_kode text;
BEGIN
    SELECT c.kode INTO v_kode FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id WHERE g.id = p_gudang;
    INSERT INTO pos.opname (no, gudang_id, kategori, keterangan, dibuat_oleh, cabang_asal)
    VALUES (pos.fn_no_otomatis(v_kode, 'OP', 'YYMM'), p_gudang,
            (SELECT string_agg(nama, ', ' ORDER BY nama) FROM pos.kategori WHERE id = ANY(p_kategori)),
            p_keterangan, p_oleh, v_kode)
    RETURNING id INTO v_id;
    INSERT INTO pos.opname_detail (opname_id, barang_id, qty_sistem, cabang_asal)
    SELECT v_id, b.id, COALESCE(s.qty, 0), v_kode
      FROM pos.barang b LEFT JOIN pos.stok s ON s.barang_id = b.id AND s.gudang_id = p_gudang
     WHERE b.aktif AND b.dihapus_pada IS NULL
       AND (p_kategori IS NULL OR cardinality(p_kategori) = 0 OR b.kategori_id = ANY(p_kategori));
    RETURN v_id;
END $$;

CREATE OR REPLACE FUNCTION fn_proses_persetujuan() RETURNS int
LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE p record; v_n int := 0; v_server text := pos.fn_server_cabang();
BEGIN
    FOR p IN SELECT ps.*, o.status AS status_opname FROM pos.persetujuan ps
               JOIN pos.opname o ON o.id = ps.ref_id
               JOIN pos.gudang g ON g.id = o.gudang_id JOIN pos.cabang c ON c.id = g.cabang_id
              WHERE ps.jenis = 'OPNAME' AND ps.dihapus_pada IS NULL AND o.status = 'DIAJUKAN'
                AND (v_server IS NULL OR c.kode = v_server)
    LOOP
        IF p.keputusan = 'SETUJU' THEN
            PERFORM pos.fn_posting_opname(p.ref_id, p.oleh);
        ELSE
            UPDATE pos.opname SET status = 'HITUNG', keterangan = concat_ws(' · ', keterangan, 'Ditolak: ' || p.catatan)
             WHERE id = p.ref_id;
            -- persetujuan lama dihapus supaya toko bisa mengajukan ulang
            UPDATE pos.persetujuan SET dihapus_pada = now() WHERE id = p.id;
        END IF;
        UPDATE pos.persetujuan SET diproses_pada = now() WHERE id = p.id;
        v_n := v_n + 1;
    END LOOP;
    RETURN v_n;
END $$;

CREATE OR REPLACE FUNCTION fn_putuskan_opname(p_opname uuid, p_keputusan text, p_catatan text, p_oleh uuid)
RETURNS void LANGUAGE plpgsql SECURITY DEFINER SET search_path = pos, public AS $$
DECLARE o pos.opname%ROWTYPE; v_kode text;
BEGIN
    SELECT * INTO o FROM pos.opname WHERE id = p_opname;
    IF o.status <> 'DIAJUKAN' THEN RAISE EXCEPTION 'Opname % belum diajukan', o.no USING ERRCODE = 'P0001'; END IF;
    SELECT c.kode INTO v_kode FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id WHERE g.id = o.gudang_id;
    INSERT INTO pos.persetujuan (jenis, ref_id, ref_no, untuk_cabang, keputusan, catatan, oleh, cabang_asal)
    VALUES ('OPNAME', p_opname, o.no, v_kode, p_keputusan, p_catatan, p_oleh, 'PST')
    ON CONFLICT (jenis, ref_id) DO UPDATE SET keputusan = EXCLUDED.keputusan, catatan = EXCLUDED.catatan,
        oleh = EXCLUDED.oleh, dihapus_pada = NULL, diproses_pada = NULL;
    -- Jika database ini juga server toko-nya (mis. masa uji satu komputer), langsung diproses.
    PERFORM pos.fn_proses_persetujuan();
END $$;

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
