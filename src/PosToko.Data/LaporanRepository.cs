using Dapper;
using PosToko.Core;

namespace PosToko.Data;

/// <summary>
/// Laporan &amp; Beranda. Method yang namanya mengandung Laba / Hpp / Nilai HANYA boleh dipanggil BO Pusat
/// (user database app_bo_toko akan ditolak PostgreSQL bila mencoba).
/// </summary>
public sealed class LaporanRepository(Db db)
{
    // ------------------------------------------------------------------ Beranda
    public sealed class Ringkas
    {
        public decimal Omzet { get; set; }
        public int JumlahNota { get; set; }
        public decimal LabaKotor { get; set; }
        public decimal Piutang { get; set; }
        public int PiutangJatuhTempoMingguIni { get; set; }
        public decimal Hutang { get; set; }
        public int HutangJatuhTempoMingguIni { get; set; }
    }

    public async Task<Ringkas> RingkasHariIniAsync(Guid? cabangId, bool pusat, CancellationToken ct = default)
    {
        var r = await db.SatuAsync<Ringkas>("""
            SELECT COALESCE(sum(total), 0) AS omzet, count(*)::int AS jumlah_nota
              FROM penjualan WHERE status = 'SELESAI' AND tanggal::date = current_date AND (@c::uuid IS NULL OR cabang_id = @c)
            """, new { c = cabangId }, ct) ?? new Ringkas();
        var p = await db.SatuAsync<(decimal Sisa, int Jt)>("""
            SELECT COALESCE(sum(sisa), 0), count(*) FILTER (WHERE jatuh_tempo <= current_date + 7)::int
              FROM v_piutang WHERE sisa > 0 AND (@c::uuid IS NULL OR cabang_id = @c)
            """, new { c = cabangId }, ct);
        r.Piutang = p.Sisa; r.PiutangJatuhTempoMingguIni = p.Jt;
        if (pusat)
        {
            r.LabaKotor = await db.SatuAsync<decimal>("""
                SELECT COALESCE(sum(laba_kotor), 0) FROM v_penjualan_harian WHERE tanggal = current_date AND (@c::uuid IS NULL OR cabang_id = @c)
                """, new { c = cabangId }, ct);
            var h = await db.SatuAsync<(decimal Sisa, int Jt)>("""
                SELECT COALESCE(sum(sisa), 0), count(*) FILTER (WHERE jatuh_tempo <= current_date + 7)::int
                  FROM v_hutang WHERE sisa > 0 AND (@c::uuid IS NULL OR cabang_id = @c)
                """, new { c = cabangId }, ct);
            r.Hutang = h.Sisa; r.HutangJatuhTempoMingguIni = h.Jt;
        }
        return r;
    }

    public sealed class PerCabang
    {
        public string Cabang { get; set; } = "";
        public int Nota { get; set; }
        public decimal Omzet { get; set; }
        public DateTime? DataTerakhir { get; set; }
        public string OmzetTeks => Format.Angka(Omzet);
        public string DataTerakhirTeks => DataTerakhir is { } d ? d.ToString("dd-MM HH:mm") : "-";
    }

    /// <summary>Per cabang hari ini + kapan data terakhir masuk (di VPS = kapan cabang itu terakhir sinkron).</summary>
    public Task<List<PerCabang>> PerCabangHariIniAsync(CancellationToken ct = default) =>
        db.DaftarAsync<PerCabang>("""
            SELECT c.nama || ' (' || c.kode || ')' AS cabang,
                   (SELECT count(*) FROM penjualan p WHERE p.cabang_id = c.id AND p.status = 'SELESAI' AND p.tanggal::date = current_date)::int AS nota,
                   COALESCE((SELECT sum(total) FROM penjualan p WHERE p.cabang_id = c.id AND p.status = 'SELESAI' AND p.tanggal::date = current_date), 0) AS omzet,
                   (SELECT max(diubah_pada)::timestamp FROM log_aktivitas l WHERE l.cabang_asal = c.kode) AS data_terakhir
              FROM cabang c WHERE NOT c.is_pusat AND c.aktif ORDER BY c.kode
            """, null, ct);

    public sealed class StokMenipis
    {
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string Cabang { get; set; } = "";
        public string Sisa { get; set; } = "";
    }

    public Task<List<StokMenipis>> StokMenipisAsync(Guid? cabangId, int maks = 20, CancellationToken ct = default) =>
        db.DaftarAsync<StokMenipis>("""
            SELECT kode, nama, cabang_kode AS cabang, stok_teks AS sisa FROM v_stok_toko
             WHERE menipis AND (@c::uuid IS NULL OR cabang_id = @c) ORDER BY qty LIMIT @maks
            """, new { c = cabangId, maks }, ct);

    public sealed class JatuhTempo
    {
        public string Nama { get; set; } = "";
        public string Jenis { get; set; } = "";
        public string No { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public decimal Sisa { get; set; }
        public string Tgl => Tanggal.ToString("dd MMM", Format.Indonesia);
        public string SisaTeks => Format.Angka(Sisa);
    }

    public Task<List<JatuhTempo>> JatuhTempoMingguIniAsync(Guid? cabangId, bool denganHutang, CancellationToken ct = default) =>
        db.DaftarAsync<JatuhTempo>($"""
            SELECT * FROM (
              SELECT pl.nama, 'Piutang' AS jenis, v.no, v.jatuh_tempo::timestamp AS tanggal, v.sisa
                FROM v_piutang v JOIN pelanggan pl ON pl.id = v.pelanggan_id
               WHERE v.sisa > 0 AND v.jatuh_tempo <= current_date + 7 AND (@c::uuid IS NULL OR v.cabang_id = @c)
              {(denganHutang ? """
              UNION ALL
              SELECT s.nama, 'Hutang', h.no, h.jatuh_tempo::timestamp, h.sisa
                FROM v_hutang h JOIN supplier s ON s.id = h.supplier_id
               WHERE h.sisa > 0 AND h.jatuh_tempo <= current_date + 7
              """ : "")}
            ) x ORDER BY tanggal LIMIT 30
            """, new { c = cabangId }, ct);

    // ------------------------------------------------------------------ Laporan harian toko (tanpa laba)
    public sealed class Harian
    {
        public DateTime Tanggal { get; set; }
        public int NotaKasir { get; set; }
        public decimal OmzetKasir { get; set; }
        public int Faktur { get; set; }
        public decimal OmzetFaktur { get; set; }
        public int Batal { get; set; }
        public decimal Retur { get; set; }
        public decimal PiutangBaru { get; set; }
        public decimal TerimaPiutang { get; set; }
        public decimal KasMasuk { get; set; }
        public decimal KasKeluar { get; set; }
        public List<(string Metode, decimal Jumlah)> PerMetode { get; set; } = new();
        public decimal Omzet => OmzetKasir + OmzetFaktur;
    }

    public async Task<Harian> HarianAsync(Guid cabangId, DateTime tanggal, CancellationToken ct = default)
    {
        var h = await db.SatuAsync<Harian>("""
            WITH p AS (SELECT * FROM penjualan WHERE cabang_id = @c AND tanggal::date = @t::date AND dihapus_pada IS NULL)
            SELECT @t::timestamp AS tanggal,
                   (SELECT count(*) FROM p WHERE jenis = 'POS' AND status = 'SELESAI')::int AS nota_kasir,
                   COALESCE((SELECT sum(total) FROM p WHERE jenis = 'POS' AND status = 'SELESAI'), 0) AS omzet_kasir,
                   (SELECT count(*) FROM p WHERE jenis = 'FAKTUR' AND status = 'SELESAI')::int AS faktur,
                   COALESCE((SELECT sum(total) FROM p WHERE jenis = 'FAKTUR' AND status = 'SELESAI'), 0) AS omzet_faktur,
                   (SELECT count(*) FROM p WHERE status = 'BATAL')::int AS batal,
                   COALESCE((SELECT sum(total) FROM retur WHERE cabang_id = @c AND jenis = 'JUAL' AND status = 'SELESAI' AND dibuat_pada::date = @t::date), 0) AS retur,
                   COALESCE((SELECT sum(p.total - COALESCE((SELECT sum(pb.jumlah) FROM penjualan_bayar pb
                                                             WHERE pb.penjualan_id = p.id AND pb.dihapus_pada IS NULL), 0))
                               FROM p WHERE p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI'), 0) AS piutang_baru,
                   COALESCE((SELECT sum(jumlah) FROM pembayaran WHERE cabang_id = @c AND jenis = 'PIUTANG' AND tanggal = @t::date AND dihapus_pada IS NULL), 0) AS terima_piutang,
                   COALESCE((SELECT sum(jumlah) FROM kas WHERE cabang_id = @c AND jenis = 'MASUK' AND tanggal = @t::date AND dihapus_pada IS NULL), 0) AS kas_masuk,
                   COALESCE((SELECT sum(jumlah) FROM kas WHERE cabang_id = @c AND jenis = 'KELUAR' AND tanggal = @t::date AND dihapus_pada IS NULL), 0) AS kas_keluar
            """, new { c = cabangId, t = tanggal.Date }, ct) ?? new Harian();
        h.PerMetode = await db.DaftarAsync<(string, decimal)>("""
            SELECT pb.metode, sum(pb.jumlah)
              FROM penjualan p JOIN penjualan_bayar pb ON pb.penjualan_id = p.id
             WHERE p.cabang_id = @c AND p.tanggal::date = @t::date AND p.status = 'SELESAI' AND pb.dihapus_pada IS NULL
             GROUP BY pb.metode ORDER BY 2 DESC
            """, new { c = cabangId, t = tanggal.Date }, ct);
        var kembalian = await db.SatuAsync<decimal>(
            "SELECT COALESCE(sum(kembalian), 0) FROM penjualan WHERE cabang_id = @c AND tanggal::date = @t::date AND status = 'SELESAI'",
            new { c = cabangId, t = tanggal.Date }, ct);
        h.PerMetode = h.PerMetode.Select(m => m.Metode == "TUNAI" ? (m.Metode, m.Jumlah - kembalian) : m).ToList();
        return h;
    }

    // ------------------------------------------------------------------ Penjualan per barang
    public sealed class PerBarang
    {
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string SatuanDasar { get; set; } = "";
        public decimal Qty { get; set; }
        public decimal OmzetBtn { get; set; }
        public decimal OmzetKpg { get; set; }
        public decimal Omzet { get; set; }
        public decimal Laba { get; set; }
        public string QtyTeks => Format.Angka(Qty) + " " + SatuanDasar;
    }

    /// <summary>Omzet = jumlah baris (setelah diskon baris). Laba hanya dihitung jika denganLaba (Pusat).</summary>
    public Task<List<PerBarang>> PenjualanPerBarangAsync(DateTime dari, DateTime sampai, Guid? cabangId, bool denganLaba, CancellationToken ct = default) =>
        db.DaftarAsync<PerBarang>($"""
            SELECT b.kode, b.nama, b.satuan_dasar, sum(d.qty_dasar) AS qty,
                   COALESCE(sum(d.jumlah) FILTER (WHERE c.kode = 'BTN'), 0) AS omzet_btn,
                   COALESCE(sum(d.jumlah) FILTER (WHERE c.kode = 'KPG'), 0) AS omzet_kpg,
                   sum(d.jumlah) AS omzet,
                   {(denganLaba ? """
                   round(sum(d.jumlah * CASE WHEN p.subtotal > 0 THEN (p.subtotal - p.diskon_nota) / p.subtotal ELSE 1 END
                                      * CASE WHEN p.harga_termasuk_ppn AND p.total > 0 THEN p.dpp / p.total ELSE 1 END
                             - d.qty_dasar * d.hpp), 0)
                   """ : "0::numeric")} AS laba
              FROM penjualan_detail d JOIN penjualan p ON p.id = d.penjualan_id JOIN barang b ON b.id = d.barang_id
              JOIN cabang c ON c.id = p.cabang_id
             WHERE p.status = 'SELESAI' AND d.dihapus_pada IS NULL AND p.tanggal::date BETWEEN @dari::date AND @sampai::date
               AND (@cab::uuid IS NULL OR p.cabang_id = @cab)
             GROUP BY b.id ORDER BY omzet DESC
            """, new { dari, sampai, cab = cabangId }, ct);

    // ------------------------------------------------------------------ Laba rugi (HANYA Pusat)
    public sealed class LabaRugi
    {
        public decimal PenjualanKotor { get; set; }   // tanpa PPN
        public decimal Retur { get; set; }            // tanpa PPN
        public decimal Hpp { get; set; }
        public decimal HppRetur { get; set; }
        public decimal SelisihStok { get; set; }      // opname (+/-) dinilai HPP
        public decimal SelisihMutasi { get; set; }    // barang hilang/rusak di perjalanan (negatif)
        public List<(string Kategori, decimal Jumlah)> Biaya { get; set; } = new();
        public decimal PenjualanBersih => PenjualanKotor - Retur;
        public decimal HppBersih => Hpp - HppRetur;
        public decimal LabaKotor => PenjualanBersih - HppBersih;
        public decimal TotalBiaya => Biaya.Sum(b => b.Jumlah);
        public decimal LabaBersih => LabaKotor + SelisihStok + SelisihMutasi - TotalBiaya;
        public decimal MarginKotorPersen => PenjualanBersih == 0 ? 0 : Math.Round(LabaKotor / PenjualanBersih * 100, 1);
    }

    public async Task<LabaRugi> LabaRugiAsync(DateTime dari, DateTime sampai, Guid? cabangId, CancellationToken ct = default)
    {
        var p = new { dari = dari.Date, sampai = sampai.Date, cab = cabangId };
        var lr = await db.SatuAsync<LabaRugi>("""
            SELECT
              COALESCE((SELECT sum(p.total - p.ppn) FROM penjualan p WHERE p.status = 'SELESAI'
                         AND p.tanggal::date BETWEEN @dari AND @sampai AND (@cab::uuid IS NULL OR p.cabang_id = @cab)), 0) AS penjualan_kotor,
              COALESCE((SELECT sum(d.qty_dasar * d.hpp) FROM penjualan_detail d JOIN penjualan p ON p.id = d.penjualan_id
                         WHERE p.status = 'SELESAI' AND d.dihapus_pada IS NULL
                         AND p.tanggal::date BETWEEN @dari AND @sampai AND (@cab::uuid IS NULL OR p.cabang_id = @cab)), 0) AS hpp,
              COALESCE((SELECT sum(r.total - r.ppn) FROM retur r WHERE r.jenis = 'JUAL' AND r.status = 'SELESAI'
                         AND r.dibuat_pada::date BETWEEN @dari AND @sampai AND (@cab::uuid IS NULL OR r.cabang_id = @cab)), 0) AS retur,
              COALESCE((SELECT sum(rd.qty * rd.isi * COALESCE(pd.hpp, 0)) FROM retur_detail rd JOIN retur r ON r.id = rd.retur_id
                          LEFT JOIN penjualan_detail pd ON pd.id = rd.penjualan_detail_id
                         WHERE r.jenis = 'JUAL' AND r.status = 'SELESAI' AND rd.kembali_ke_stok
                         AND r.dibuat_pada::date BETWEEN @dari AND @sampai AND (@cab::uuid IS NULL OR r.cabang_id = @cab)), 0) AS hpp_retur,
              COALESCE((SELECT sum((k.qty_masuk - k.qty_keluar) * COALESCE(k.hpp, 0)) FROM stok_kartu k JOIN gudang g ON g.id = k.gudang_id
                         WHERE k.jenis = 'OPNAME' AND k.waktu::date BETWEEN @dari AND @sampai
                         AND (@cab::uuid IS NULL OR g.cabang_id = @cab)), 0) AS selisih_stok,
              COALESCE((SELECT sum(d.selisih * d.isi * COALESCE(md.hpp, 0)) FROM v_mutasi_detail d JOIN mutasi_detail md ON md.id = d.mutasi_detail_id
                          JOIN v_mutasi m ON m.id = d.mutasi_id JOIN gudang g ON g.id = m.ke_gudang_id
                         WHERE m.status_gabungan = 'SELESAI' AND m.tgl_terima::date BETWEEN @dari AND @sampai
                         AND (@cab::uuid IS NULL OR g.cabang_id = @cab)), 0) AS selisih_mutasi
            """, p, ct) ?? new LabaRugi();
        lr.Biaya = await db.DaftarAsync<(string, decimal)>("""
            SELECT kategori, sum(jumlah) FROM kas
             WHERE jenis = 'KELUAR' AND dihapus_pada IS NULL AND NOT (kategori = ANY(@bukan))
               AND tanggal BETWEEN @dari AND @sampai AND (@cab::uuid IS NULL OR cabang_id = @cab)
             GROUP BY kategori ORDER BY 2 DESC
            """, new { p.dari, p.sampai, p.cab, bukan = KasRepository.BukanBiaya }, ct);
        return lr;
    }

    public sealed class NilaiPersediaan
    {
        public string Cabang { get; set; } = "";
        public int JumlahBarang { get; set; }
        public decimal Nilai { get; set; }
    }

    public Task<List<NilaiPersediaan>> NilaiPersediaanAsync(CancellationToken ct = default) =>
        db.DaftarAsync<NilaiPersediaan>("""
            SELECT cabang_kode AS cabang, count(*) FILTER (WHERE qty <> 0)::int AS jumlah_barang, COALESCE(sum(nilai), 0) AS nilai
              FROM v_stok GROUP BY cabang_kode ORDER BY cabang_kode
            """, null, ct);

    // ------------------------------------------------------------------ Stok & kartu stok (aman untuk toko)
    public sealed class BarisStok
    {
        public Guid BarangId { get; set; }
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string Cabang { get; set; } = "";
        public decimal Qty { get; set; }
        public string StokTeks { get; set; } = "";
        public bool Menipis { get; set; }
    }

    public Task<List<BarisStok>> StokAsync(Guid? cabangId, string? cari, bool hanyaMenipis, CancellationToken ct = default) =>
        db.DaftarAsync<BarisStok>("""
            SELECT barang_id, kode, nama, cabang_kode AS cabang, qty, stok_teks, menipis FROM v_stok_toko
             WHERE (@c::uuid IS NULL OR cabang_id = @c) AND (NOT @m OR menipis)
               AND (@t::text IS NULL OR nama ILIKE '%' || @t || '%' OR kode ILIKE '%' || @t || '%')
             ORDER BY nama, cabang_kode
            """, new { c = cabangId, m = hanyaMenipis, t = string.IsNullOrWhiteSpace(cari) ? null : cari.Trim() }, ct);

    public sealed class BarisKartuStok
    {
        public DateTime Waktu { get; set; }
        public string Jenis { get; set; } = "";
        public decimal Masuk { get; set; }
        public decimal Keluar { get; set; }
        public decimal Saldo { get; set; }
        public string RefNo { get; set; } = "";
        public string WaktuTeks => Waktu.ToString("dd-MM-yy HH:mm");
    }

    public Task<List<BarisKartuStok>> KartuStokAsync(Guid barangId, Guid gudangId, DateTime dari, DateTime sampai, CancellationToken ct = default) =>
        db.DaftarAsync<BarisKartuStok>("""
            SELECT waktu::timestamp AS waktu, jenis, qty_masuk AS masuk, qty_keluar AS keluar, saldo, ref_no
              FROM stok_kartu WHERE barang_id = @barangId AND gudang_id = @gudangId AND waktu::date BETWEEN @dari::date AND @sampai::date
             ORDER BY waktu, dibuat_pada
            """, new { barangId, gudangId, dari, sampai }, ct);
}
