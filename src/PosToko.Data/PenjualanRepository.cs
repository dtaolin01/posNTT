using System.Text.Json;
using Dapper;
using Npgsql;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;

namespace PosToko.Data;

/// <summary>Data tambahan saat menyimpan nota (di luar isi keranjang).</summary>
public sealed record InfoSimpanNota(
    string Jenis,                 // "POS" (kasir) atau "FAKTUR" (grosir)
    string CaraBayar,             // "TUNAI" atau "KREDIT" (piutang)
    Guid? PenggunaId,
    Guid? ShiftId = null,
    Guid? SalesmanId = null,
    DateTime? JatuhTempo = null,
    string? Keterangan = null,
    Guid? PesananId = null);

/// <summary>Menyimpan &amp; membaca nota kasir dan faktur. Semua langkah simpan dalam SATU transaksi database.</summary>
public sealed class PenjualanRepository(Db db, KonteksToko toko)
{
    /// <summary>
    /// Simpan nota lalu selesaikan (stok berkurang). Jika ada aturan yang dilanggar
    /// (stok kurang, di bawah HPP, bayar kurang, limit kredit), SEMUA dibatalkan dan
    /// AturanBisnisException dilempar dengan pesan yang bisa ditampilkan ke kasir.
    /// </summary>
    /// <returns>id &amp; nomor nota, mis. KPG-T01-261127-0042</returns>
    public async Task<(Guid Id, string No)> SimpanAsync(Nota nota, IReadOnlyList<Pembayaran> bayar, InfoSimpanNota info, CancellationToken ct = default)
    {
        if (nota.Items.Count == 0) throw new AturanBisnisException("Nota masih kosong");
        var r = nota.Hitung();
        if (info.CaraBayar == "TUNAI") HitungBayar.Kembalian(r.Total, bayar);
        else
        {
            if (nota.PelangganId is null) throw new AturanBisnisException("Penjualan kredit wajib memilih pelanggan (F7)");
            HitungBayar.SisaPiutang(r.Total, bayar);
        }

        return await db.TransaksiAsync(info.PenggunaId, async (conn, tx) =>
        {
            var (kodeJenis, pola) = info.Jenis == "POS" ? (toko.TerminalKode, "YYMMDD") : ("FJ", "YYMM");
            var no = await conn.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@cabang, @jenis, @pola)",
                new { cabang = toko.CabangKode, jenis = kodeJenis, pola }, tx);

            var jatuhTempo = info.JatuhTempo;
            if (info.CaraBayar == "KREDIT" && jatuhTempo is null)
                jatuhTempo = await conn.ExecuteScalarAsync<DateTime>(
                    "SELECT current_date + tempo_hari FROM pelanggan WHERE id = @id", new { id = nota.PelangganId }, tx);

            var id = await conn.ExecuteScalarAsync<Guid>("""
                INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, terminal_id, shift_id, pelanggan_id, level_kode,
                       salesman_id, pesanan_id, cara_bayar, jatuh_tempo, subtotal, diskon_nota, dpp, ppn, total,
                       harga_termasuk_ppn, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, @Jenis, @CabangId, @GudangId, @TerminalId, @ShiftId, @PelangganId, @LevelKode,
                       @SalesmanId, @PesananId, @CaraBayar, @jatuhTempo::date, @Subtotal, @DiskonNota, @Dpp, @Ppn, @Total,
                       @HargaTermasukPpn, @Keterangan, @PenggunaId, @CabangKode)
                RETURNING id
                """, new
            {
                no, info.Jenis, toko.CabangId, toko.GudangId,
                TerminalId = info.Jenis == "POS" ? toko.TerminalId : null, info.ShiftId, nota.PelangganId, nota.LevelKode,
                info.SalesmanId, info.PesananId, info.CaraBayar, jatuhTempo,
                r.Subtotal, r.DiskonNota, r.Dpp, r.Ppn, r.Total, nota.HargaTermasukPpn, info.Keterangan,
                info.PenggunaId, toko.CabangKode,
            }, tx);

            var urut = 0;
            foreach (var i in nota.Items)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, diskon, diskon_teks, jumlah, cabang_asal)
                    VALUES (@id, @urut, @BarangId, @Satuan, @Isi, @Qty, @Harga, @Diskon, @DiskonTeks, @Jumlah, @CabangKode)
                    """, new { id, urut = ++urut, BarangId = i.Barang.Id, i.Satuan, i.Isi, i.Qty, i.Harga, i.Diskon, i.DiskonTeks, i.Jumlah, toko.CabangKode }, tx);
            }

            foreach (var b in bayar)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO penjualan_bayar (penjualan_id, metode, jumlah, referensi, cabang_asal)
                    VALUES (@id, @Metode, @Jumlah, @Referensi, @CabangKode)
                    """, new { id, b.Metode, b.Jumlah, b.Referensi, toko.CabangKode }, tx);
            }

            // Kurangi stok + semua pengecekan dilakukan di database (lihat 02_functions.sql)
            await conn.ExecuteAsync("SELECT fn_selesaikan_penjualan(@id)", new { id }, tx);
            await LogRepository.CatatAsync(conn, tx, info.PenggunaId, null, toko.CabangKode,
                info.Jenis == "POS" ? "NOTA_SIMPAN" : "FAKTUR_SIMPAN", no, new { r.Total, info.CaraBayar });
            return (id, no!);
        }, ct);
    }

    /// <summary>Baca nota/faktur lengkap (untuk cetak ulang, retur, tampilan).</summary>
    public async Task<DokumenJual?> AmbilAsync(Guid? id, string? no = null, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var h = await c.QueryFirstOrDefaultAsync<DokumenJual>("""
            SELECT p.id, p.no, p.jenis, p.status, p.tanggal::timestamp AS tanggal, cb.kode AS cabang_kode, p.cabang_id, p.gudang_id,
                   g.nama AS gudang, COALESCE(u.nama, '-') AS kasir, s.nama_shift AS shift, p.pelanggan_id,
                   COALESCE(pl.nama, 'Umum') AS pelanggan, pl.alamat AS pelanggan_alamat, p.level_kode, sl.nama AS salesman,
                   p.cara_bayar, p.jatuh_tempo::timestamp AS jatuh_tempo, p.subtotal, p.diskon_nota, p.dpp, p.ppn, p.total,
                   p.kembalian, p.harga_termasuk_ppn, p.no_seri_pajak, p.keterangan, p.dicetak_kali
              FROM penjualan p
              JOIN cabang cb ON cb.id = p.cabang_id JOIN gudang g ON g.id = p.gudang_id
              LEFT JOIN pengguna u ON u.id = p.dibuat_oleh LEFT JOIN shift_kasir s ON s.id = p.shift_id
              LEFT JOIN pelanggan pl ON pl.id = p.pelanggan_id LEFT JOIN salesman sl ON sl.id = p.salesman_id
             WHERE (@id::uuid IS NOT NULL AND p.id = @id) OR (@id::uuid IS NULL AND upper(p.no) = upper(@no))
            """, new { id, no = no?.Trim() });
        if (h is null) return null;
        h.Baris = (await c.QueryAsync<BarisDokumen>("""
            SELECT d.id, d.barang_id, b.kode, b.nama, d.qty, d.satuan, d.isi, b.satuan_dasar, d.harga, d.diskon, d.diskon_teks,
                   d.jumlah, b.kena_ppn,
                   COALESCE((SELECT sum(rd.qty * rd.isi) FROM retur_detail rd JOIN retur r ON r.id = rd.retur_id
                              WHERE r.status = 'SELESAI' AND rd.dihapus_pada IS NULL AND rd.penjualan_detail_id = d.id), 0) / d.isi
                     AS qty_sudah_retur
              FROM penjualan_detail d JOIN barang b ON b.id = d.barang_id
             WHERE d.penjualan_id = @id AND d.dihapus_pada IS NULL ORDER BY d.urut
            """, new { id = h.Id })).ToList();
        h.Bayar = (await c.QueryAsync<BayarDokumen>(
            "SELECT metode, jumlah, referensi FROM penjualan_bayar WHERE penjualan_id = @id AND dihapus_pada IS NULL ORDER BY dibuat_pada",
            new { id = h.Id })).ToList();
        return h;
    }

    public Task CatatCetakAsync(Guid id, CancellationToken ct = default) =>
        db.EksekusiAsync("UPDATE penjualan SET dicetak_kali = dicetak_kali + 1 WHERE id = @id", new { id }, ct);

    public sealed class BarisDaftar
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public string Jenis { get; set; } = "";
        public string Cabang { get; set; } = "";
        public string Pelanggan { get; set; } = "";
        public string CaraBayar { get; set; } = "";
        public decimal Total { get; set; }
        public string Status { get; set; } = "";
        public string Oleh { get; set; } = "";
        public string TanggalTeks => Tanggal.ToString("dd-MM-yy HH:mm");
        public string TotalTeks => Format.Angka(Total);
    }

    /// <summary>Daftar nota/faktur. cabangId null = semua cabang (Pusat).</summary>
    public Task<List<BarisDaftar>> DaftarAsync(Guid? cabangId, DateTime dari, DateTime sampai, string? jenis, string? cari,
                                               int maks = 500, CancellationToken ct = default) =>
        db.DaftarAsync<BarisDaftar>("""
            SELECT p.id, p.no, p.tanggal::timestamp AS tanggal, p.jenis, c.kode AS cabang, COALESCE(pl.nama, 'Umum') AS pelanggan,
                   p.cara_bayar, p.total, p.status, COALESCE(u.nama, '-') AS oleh
              FROM penjualan p JOIN cabang c ON c.id = p.cabang_id
              LEFT JOIN pelanggan pl ON pl.id = p.pelanggan_id LEFT JOIN pengguna u ON u.id = p.dibuat_oleh
             WHERE p.dihapus_pada IS NULL AND p.status IN ('SELESAI','BATAL')
               AND (@cabangId::uuid IS NULL OR p.cabang_id = @cabangId)
               AND p.tanggal::date BETWEEN @dari::date AND @sampai::date
               AND (@jenis::text IS NULL OR p.jenis = @jenis)
               AND (@cari::text IS NULL OR p.no ILIKE '%' || @cari || '%' OR pl.nama ILIKE '%' || @cari || '%')
             ORDER BY p.tanggal DESC LIMIT @maks
            """, new { cabangId, dari, sampai, jenis, cari = string.IsNullOrWhiteSpace(cari) ? null : cari.Trim(), maks }, ct);

    /// <summary>Batal nota/faktur (stok dikembalikan). Butuh izin KASIR_HAPUS_ITEM (dicek aplikasi).</summary>
    public Task BatalAsync(Guid id, Guid olehId, Guid? spvId, string alasan, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var no = await c.ExecuteScalarAsync<string>("SELECT no FROM penjualan WHERE id = @id", new { id }, t);
            await c.ExecuteAsync("SELECT fn_batal_penjualan(@id, @oleh)", new { id, oleh = spvId ?? olehId }, t);
            await LogRepository.CatatAsync(c, t, olehId, spvId, toko.CabangKode, "BATAL_NOTA", no, new { alasan });
        }, ct);
}

/// <summary>Buka &amp; tutup shift kasir.</summary>
public sealed class ShiftRepository(Db db, KonteksToko toko)
{
    /// <summary>Shift yang masih BUKA di terminal ini (misal aplikasi tertutup tiba-tiba / listrik mati).</summary>
    public Task<(Guid Id, Guid PenggunaId, string NamaShift)> ShiftBukaAsync(CancellationToken ct = default) =>
        db.SatuAsync<(Guid, Guid, string)>(
            "SELECT id, pengguna_id, COALESCE(nama_shift, '') FROM shift_kasir WHERE terminal_id = @t AND status = 'BUKA'",
            new { t = toko.TerminalId }, ct);

    public async Task<Guid> BukaAsync(Guid penggunaId, string namaShift, decimal modalAwal, CancellationToken ct = default)
    {
        if (modalAwal < 0) throw new AturanBisnisException("Modal awal tidak boleh minus");
        try
        {
            return await db.TransaksiAsync(penggunaId, async (c, t) =>
            {
                var id = await c.ExecuteScalarAsync<Guid>("""
                    INSERT INTO shift_kasir (terminal_id, pengguna_id, nama_shift, modal_awal, cabang_asal)
                    VALUES (@TerminalId, @penggunaId, @namaShift, @modalAwal, @CabangKode) RETURNING id
                    """, new { toko.TerminalId, penggunaId, namaShift, modalAwal, toko.CabangKode }, t);
                await LogRepository.CatatAsync(c, t, penggunaId, null, toko.CabangKode, "SHIFT_BUKA", namaShift, new { modalAwal });
                return id;
            }, ct);
        }
        catch (AturanBisnisException ex) when (ex.Message.Contains("sudah ada"))
        {
            throw new AturanBisnisException("Terminal ini masih punya shift yang belum ditutup");
        }
    }

    /// <summary>Ringkasan untuk layar &amp; laporan Tutup Shift.</summary>
    public async Task<RingkasanShift> RingkasanAsync(Guid shiftId, CancellationToken ct = default) =>
        await db.SatuAsync<RingkasanShift>("""
            WITH n AS (SELECT * FROM penjualan WHERE shift_id = @shiftId AND dihapus_pada IS NULL),
                 b AS (SELECT pb.* FROM penjualan_bayar pb JOIN n ON n.id = pb.penjualan_id
                        WHERE n.status = 'SELESAI' AND pb.dihapus_pada IS NULL)
            SELECT s.id AS shift_id, u.nama AS nama_kasir, COALESCE(s.nama_shift, '') AS nama_shift,
                   s.buka_pada::timestamp AS buka_pada, s.tutup_pada::timestamp AS tutup_pada,
                   (SELECT count(*) FROM n WHERE status = 'SELESAI')::int AS jumlah_nota,
                   (SELECT count(*) FROM n WHERE status = 'BATAL')::int AS jumlah_batal,
                   COALESCE((SELECT sum(total) FROM n WHERE status = 'SELESAI'), 0) AS penjualan_bersih,
                   COALESCE((SELECT sum(jumlah) FROM b WHERE metode = 'TUNAI'), 0) AS tunai,
                   COALESCE((SELECT sum(kembalian) FROM n WHERE status = 'SELESAI'), 0) AS kembalian,
                   COALESCE((SELECT sum(jumlah) FROM b WHERE metode IN ('DEBIT','KREDIT')), 0) AS kartu,
                   COALESCE((SELECT sum(jumlah) FROM b WHERE metode IN ('QRIS','TRANSFER')), 0) AS qris_transfer,
                   COALESCE((SELECT sum(jumlah) FROM b WHERE metode = 'VOUCHER'), 0) AS lainnya,
                   COALESCE((SELECT sum(n.total - COALESCE((SELECT sum(jumlah) FROM b WHERE b.penjualan_id = n.id), 0))
                               FROM n WHERE status = 'SELESAI' AND cara_bayar = 'KREDIT'), 0) AS piutang,
                   s.modal_awal,
                   COALESCE((SELECT sum(jumlah) FROM kas WHERE shift_id = s.id AND jenis = 'MASUK' AND dihapus_pada IS NULL), 0) AS kas_masuk,
                   COALESCE((SELECT sum(jumlah) FROM kas WHERE shift_id = s.id AND jenis = 'KELUAR' AND dihapus_pada IS NULL), 0) AS kas_keluar,
                   COALESCE((SELECT sum(total) FROM retur WHERE shift_id = s.id AND status = 'SELESAI'
                              AND penyelesaian = 'UANG_KEMBALI'), 0) AS retur_tunai,
                   s.uang_fisik
              FROM shift_kasir s JOIN pengguna u ON u.id = s.pengguna_id
             WHERE s.id = @shiftId
            """, new { shiftId }, ct) ?? throw new AturanBisnisException("Shift tidak ditemukan");

    public Task TutupAsync(Guid shiftId, decimal uangFisik, IReadOnlyDictionary<int, int> rincianPecahan, decimal koin,
                           Guid penggunaId, CancellationToken ct = default) =>
        db.TransaksiAsync(penggunaId, async (c, t) =>
        {
            var tunda = await c.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM nota_tunda WHERE terminal_id = @t AND dipanggil_pada IS NULL", new { t = toko.TerminalId }, t);
            var rincian = rincianPecahan.ToDictionary(p => p.Key.ToString(), p => (decimal)p.Value);
            rincian["koin"] = koin;
            var n = await c.ExecuteAsync("""
                UPDATE shift_kasir SET status = 'TUTUP', tutup_pada = now(), uang_fisik = @uangFisik,
                       rincian_uang = @rincian::jsonb
                 WHERE id = @shiftId AND status = 'BUKA'
                """, new { shiftId, uangFisik, rincian = JsonSerializer.Serialize(rincian) }, t);
            if (n == 0) throw new AturanBisnisException("Shift sudah ditutup");
            await LogRepository.CatatAsync(c, t, penggunaId, null, toko.CabangKode, "SHIFT_TUTUP", null, new { uangFisik, nota_tunda = tunda });
        }, ct);

    public sealed class BarisShift
    {
        public Guid Id { get; set; }
        public string Kasir { get; set; } = "";
        public string Terminal { get; set; } = "";
        public string NamaShift { get; set; } = "";
        public DateTime BukaPada { get; set; }
        public DateTime? TutupPada { get; set; }
        public string Status { get; set; } = "";
        public string Jam => BukaPada.ToString("HH:mm") + " – " + (TutupPada?.ToString("HH:mm") ?? "buka");
    }

    public Task<List<BarisShift>> DaftarAsync(Guid cabangId, DateTime tanggal, CancellationToken ct = default) =>
        db.DaftarAsync<BarisShift>("""
            SELECT s.id, u.nama AS kasir, t.kode AS terminal, COALESCE(s.nama_shift, '') AS nama_shift,
                   s.buka_pada::timestamp AS buka_pada, s.tutup_pada::timestamp AS tutup_pada, s.status
              FROM shift_kasir s JOIN terminal t ON t.id = s.terminal_id JOIN pengguna u ON u.id = s.pengguna_id
             WHERE t.cabang_id = @cabangId AND s.buka_pada::date = @tanggal::date ORDER BY s.buka_pada
            """, new { cabangId, tanggal }, ct);
}

/// <summary>Tunda nota (F5) &amp; panggil kembali (F6).</summary>
public sealed class TundaRepository(Db db, KonteksToko toko)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public sealed class BarisTunda
    {
        public Guid Id { get; set; }
        public string? Label { get; set; }
        public string Kasir { get; set; } = "";
        public string Pelanggan { get; set; } = "Umum";
        public Guid? PelangganId { get; set; }
        public string LevelKode { get; set; } = "ECER";
        public decimal Total { get; set; }
        public int JumlahBaris { get; set; }
        public DateTime DibuatPada { get; set; }
        public string Isi { get; set; } = "[]";
        public string Jam => DibuatPada.ToString("HH:mm");
        public string TotalTeks => Format.Rupiah(Total);
    }

    public Task<Guid> SimpanAsync(Nota nota, string? label, Guid penggunaId, CancellationToken ct = default)
    {
        if (nota.Items.Count == 0) throw new AturanBisnisException("Nota kosong tidak perlu ditunda");
        return db.SatuAsync<Guid>("""
            INSERT INTO nota_tunda (terminal_id, pengguna_id, pelanggan_id, level_kode, label, isi, total)
            VALUES (@t, @penggunaId, @PelangganId, @LevelKode, @label, @isi::jsonb, @total) RETURNING id
            """, new
        {
            t = toko.TerminalId, penggunaId, nota.PelangganId, nota.LevelKode, label,
            isi = JsonSerializer.Serialize(nota.Snapshot(), Json), total = nota.Hitung().Total,
        }, ct);
    }

    public Task<List<BarisTunda>> DaftarAsync(CancellationToken ct = default) =>
        db.DaftarAsync<BarisTunda>("""
            SELECT n.id, n.label, COALESCE(u.nama, '-') AS kasir, COALESCE(p.nama, 'Umum') AS pelanggan, n.pelanggan_id,
                   n.level_kode, n.total, jsonb_array_length(n.isi) AS jumlah_baris, n.dibuat_pada::timestamp AS dibuat_pada,
                   n.isi::text AS isi
              FROM nota_tunda n LEFT JOIN pengguna u ON u.id = n.pengguna_id LEFT JOIN pelanggan p ON p.id = n.pelanggan_id
             WHERE n.terminal_id = @t AND n.dipanggil_pada IS NULL ORDER BY n.dibuat_pada
            """, new { t = toko.TerminalId }, ct);

    /// <summary>Ambil nota tunda (sekali pakai: setelah dipanggil hilang dari daftar).</summary>
    public async Task<(BarisTunda Info, List<ItemTunda> Isi)> PanggilAsync(Guid id, CancellationToken ct = default)
    {
        var semua = await DaftarAsync(ct);
        var b = semua.FirstOrDefault(x => x.Id == id) ?? throw new AturanBisnisException("Nota tunda sudah dipanggil / tidak ada");
        var n = await db.EksekusiAsync("UPDATE nota_tunda SET dipanggil_pada = now() WHERE id = @id AND dipanggil_pada IS NULL", new { id }, ct);
        if (n == 0) throw new AturanBisnisException("Nota tunda sudah dipanggil di tempat lain");
        return (b, JsonSerializer.Deserialize<List<ItemTunda>>(b.Isi, Json) ?? []);
    }
}

/// <summary>Retur penjualan: dari kasir (uang kembali) atau back office (potong piutang).</summary>
public sealed class ReturRepository(Db db, KonteksToko toko)
{
    private sealed class HeaderAsal
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public Guid CabangId { get; set; }
        public Guid GudangId { get; set; }
        public Guid? PelangganId { get; set; }
        public string Status { get; set; } = "";
        public string CaraBayar { get; set; } = "";
        public bool Termasuk { get; set; }
        public decimal Subtotal { get; set; }
        public decimal DiskonNota { get; set; }
    }

    public sealed record BarisRetur(Guid PenjualanDetailId, decimal Qty, string? Alasan, bool KembaliKeStok = true);

    public async Task<(Guid Id, string No)> SimpanJualAsync(Guid penjualanId, IReadOnlyList<BarisRetur> baris, string penyelesaian,
                                                            Guid penggunaId, Guid? shiftId, Guid? spvId, string? keterangan,
                                                            decimal ppnPersen = 11, CancellationToken ct = default)
    {
        var isi = baris.Where(b => b.Qty > 0).ToList();
        if (isi.Count == 0) throw new AturanBisnisException("Isi jumlah barang yang diretur");
        return await db.TransaksiAsync(penggunaId, async (c, t) =>
        {
            var p = await c.QueryFirstOrDefaultAsync<HeaderAsal>("""
                SELECT id, no, cabang_id, gudang_id, pelanggan_id, status, cara_bayar, harga_termasuk_ppn AS termasuk, subtotal, diskon_nota
                  FROM penjualan WHERE id = @penjualanId
                """, new { penjualanId }, t);
            if (p is null || p.Status != "SELESAI") throw new AturanBisnisException("Nota tidak ditemukan / belum selesai");
            if (p.CabangId != toko.CabangId) throw new AturanBisnisException("Retur harus dilakukan di cabang yang menjual");
            if (penyelesaian == "POTONG_TAGIHAN" && p.CaraBayar != "KREDIT")
                throw new AturanBisnisException("Potong piutang hanya untuk faktur kredit");
            var faktor = p.Subtotal == 0 ? 1 : (p.Subtotal - p.DiskonNota) / p.Subtotal;

            var detail = (await c.QueryAsync<(Guid Id, Guid BarangId, string Satuan, decimal Isi, decimal Qty, decimal Jumlah, bool KenaPpn)>("""
                SELECT d.id, d.barang_id, d.satuan, d.isi, d.qty, d.jumlah, b.kena_ppn
                  FROM penjualan_detail d JOIN barang b ON b.id = d.barang_id WHERE d.penjualan_id = @penjualanId
                """, new { penjualanId }, t)).ToDictionary(d => d.Id);

            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@k, 'RJ', 'YYMM')", new { k = toko.CabangKode }, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO retur (no, jenis, cabang_id, gudang_id, penjualan_id, penyelesaian, shift_id, pelanggan_id,
                                   disetujui_spv, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, 'JUAL', @CabangId, @GudangId, @penjualanId, @penyelesaian, @shiftId, @PelangganId,
                        @spvId, @keterangan, @penggunaId, @k) RETURNING id
                """, new { no, p.CabangId, p.GudangId, penjualanId, penyelesaian, shiftId, p.PelangganId, spvId, keterangan, penggunaId, k = toko.CabangKode }, t);

            decimal total = 0, kenaPpn = 0;
            foreach (var b in isi)
            {
                if (!detail.TryGetValue(b.PenjualanDetailId, out var d)) throw new AturanBisnisException("Baris nota tidak cocok");
                var hargaBersih = d.Jumlah / d.Qty * faktor;                 // per satuan, setelah diskon baris & nota
                var jumlah = Format.BulatRupiah(b.Qty * hargaBersih);
                total += jumlah; if (d.KenaPpn) kenaPpn += jumlah;
                await c.ExecuteAsync("""
                    INSERT INTO retur_detail (retur_id, penjualan_detail_id, barang_id, satuan, isi, qty, harga, jumlah, alasan,
                                              kembali_ke_stok, cabang_asal)
                    VALUES (@id, @detailId, @BarangId, @Satuan, @Isi, @qty, @harga, @jumlah, @Alasan, @KembaliKeStok, @k)
                    """, new { id, detailId = d.Id, d.BarangId, d.Satuan, d.Isi, qty = b.Qty, harga = Math.Round(hargaBersih, 2),
                              jumlah, b.Alasan, b.KembaliKeStok, k = toko.CabangKode }, t);
            }
            decimal ppn, subtotal, grand;
            if (p.Termasuk) { grand = total; ppn = Format.BulatRupiah(kenaPpn * ppnPersen / (100 + ppnPersen)); subtotal = total; }
            else { subtotal = total; ppn = Format.BulatRupiah(kenaPpn * ppnPersen / 100); grand = total + ppn; }
            await c.ExecuteAsync("UPDATE retur SET subtotal = @subtotal, ppn = @ppn, total = @grand WHERE id = @id",
                new { subtotal, ppn, grand, id }, t);
            await c.ExecuteAsync("SELECT fn_selesaikan_retur(@id)", new { id }, t);
            await LogRepository.CatatAsync(c, t, penggunaId, spvId, toko.CabangKode, "RETUR_JUAL", no, new { ref_no = p.No, total = grand });
            return (id, no!);
        }, ct);
    }

    public async Task<DokumenRetur?> AmbilAsync(Guid id, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var h = await c.QueryFirstOrDefaultAsync<DokumenRetur>("""
            SELECT r.id, r.no, r.dibuat_pada::timestamp AS tanggal, p.no AS ref_no, COALESCE(pl.nama, 'Umum') AS pelanggan,
                   pl.alamat AS pelanggan_alamat, r.penyelesaian, g.nama AS gudang, p.harga_termasuk_ppn, r.subtotal, r.ppn, r.total
              FROM retur r JOIN penjualan p ON p.id = r.penjualan_id JOIN gudang g ON g.id = r.gudang_id
              LEFT JOIN pelanggan pl ON pl.id = r.pelanggan_id
             WHERE r.id = @id
            """, new { id });
        if (h is null) return null;
        h.Baris = (await c.QueryAsync<BarisDokumen>("""
            SELECT rd.id, rd.barang_id, b.kode, b.nama, rd.qty, rd.satuan, rd.isi, b.satuan_dasar, rd.harga, rd.jumlah,
                   b.kena_ppn, rd.alasan AS keterangan
              FROM retur_detail rd JOIN barang b ON b.id = rd.barang_id WHERE rd.retur_id = @id ORDER BY rd.dibuat_pada
            """, new { id })).ToList();
        return h;
    }
}
