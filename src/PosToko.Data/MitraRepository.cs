using Dapper;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;

namespace PosToko.Data;

public sealed class BarisPelanggan
{
    public Guid Id { get; set; }
    public string Kode { get; set; } = "";
    public string Nama { get; set; } = "";
    public string? Alamat { get; set; }
    public string? Telp { get; set; }
    public string LevelKode { get; set; } = "ECER";
    public string LevelNama { get; set; } = "";
    public Guid? CabangId { get; set; }
    public string CabangKode { get; set; } = "Semua";
    public decimal LimitKredit { get; set; }
    public int TempoHari { get; set; }
    public Guid? SalesmanId { get; set; }
    public string? Salesman { get; set; }
    public string? Npwp { get; set; }
    public bool Aktif { get; set; } = true;
    public string CabangAsal { get; set; } = "";
    public decimal Piutang { get; set; }
    public decimal SisaLimit => Math.Max(0, LimitKredit - Piutang);
    public string PiutangTeks => Piutang == 0 ? "0" : Format.Angka(Piutang);
    public override string ToString() => $"{Nama} · {LevelNama}";
}

/// <summary>Pelanggan, piutang, kartu piutang.</summary>
public sealed class PelangganRepository(Db db)
{
    private const string Pilih = """
        SELECT p.id, p.kode, p.nama, p.alamat, p.telp, p.level_kode, l.nama AS level_nama, p.cabang_id,
               COALESCE(c.kode, 'Semua') AS cabang_kode, p.limit_kredit, p.tempo_hari, p.salesman_id, s.nama AS salesman,
               p.npwp, p.aktif, p.cabang_asal,
               COALESCE((SELECT sum(v.sisa) FROM v_piutang v WHERE v.pelanggan_id = p.id), 0) AS piutang
          FROM pelanggan p JOIN level_harga l ON l.kode = p.level_kode
          LEFT JOIN cabang c ON c.id = p.cabang_id LEFT JOIN salesman s ON s.id = p.salesman_id
         WHERE p.dihapus_pada IS NULL
        """;

    /// <summary>Cari pelanggan (nama/kode/telp). cabangId: pelanggan cabang itu + pelanggan umum semua cabang.</summary>
    public Task<List<BarisPelanggan>> CariAsync(string? teks, Guid? cabangId, bool hanyaAktif = true, int maks = 200, CancellationToken ct = default) =>
        db.DaftarAsync<BarisPelanggan>(Pilih + """
             AND (@c::uuid IS NULL OR p.cabang_id IS NULL OR p.cabang_id = @c)
             AND (NOT @aktif OR p.aktif)
             AND (@t::text IS NULL OR p.nama ILIKE '%' || @t || '%' OR p.kode ILIKE '%' || @t || '%' OR p.telp ILIKE '%' || @t || '%')
             ORDER BY p.nama LIMIT @maks
            """, new { c = cabangId, aktif = hanyaAktif, t = string.IsNullOrWhiteSpace(teks) ? null : teks.Trim(), maks }, ct);

    public Task<BarisPelanggan?> AmbilAsync(Guid id, CancellationToken ct = default) =>
        db.SatuAsync<BarisPelanggan>(Pilih + " AND p.id = @id", new { id }, ct);

    /// <summary>
    /// Simpan pelanggan.
    ///  - Mode TOKO: hanya pelanggan milik cabang ini yang bisa diubah. Limit kredit &amp; tempo TIDAK bisa diatur toko
    ///    (pelanggan baru = limit 0). Owner yang mengatur limit dari BO Pusat.
    ///  - Mode PUSAT: boleh ubah semua; pelanggan yang diubah Pusat menjadi milik PST (turun ke semua toko lewat sinkron).
    /// </summary>
    public Task<Guid> SimpanAsync(BarisPelanggan p, bool modePusat, string cabangKode, Guid olehId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(p.Nama)) throw new AturanBisnisException("Nama pelanggan wajib diisi");
        if (p.LimitKredit < 0 || p.TempoHari < 0) throw new AturanBisnisException("Limit & tempo tidak boleh minus");
        var pemilik = modePusat ? "PST" : cabangKode;
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            if (p.Id == Guid.Empty)
            {
                var kode = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@k, 'PLG', '')", new { k = cabangKode }, t);
                var id = await c.ExecuteScalarAsync<Guid>("""
                    INSERT INTO pelanggan (kode, nama, alamat, telp, level_kode, cabang_id, limit_kredit, tempo_hari, salesman_id, npwp, aktif, cabang_asal)
                    VALUES (@kode, @Nama, @Alamat, @Telp, @LevelKode, @CabangId, @limit, @tempo, @SalesmanId, @Npwp, @Aktif, @pemilik)
                    RETURNING id
                    """, new { kode, p.Nama, p.Alamat, p.Telp, p.LevelKode, p.CabangId, limit = modePusat ? p.LimitKredit : 0,
                              tempo = modePusat ? p.TempoHari : 0, p.SalesmanId, p.Npwp, p.Aktif, pemilik }, t);
                await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "PELANGGAN_TAMBAH", kode);
                return id;
            }
            var asal = await c.ExecuteScalarAsync<string>("SELECT cabang_asal FROM pelanggan WHERE id = @Id", new { p.Id }, t);
            if (!modePusat && asal != cabangKode)
                throw new AturanBisnisException("Pelanggan ini dikelola Pusat. Minta Owner mengubahnya dari BO Surabaya.");
            await c.ExecuteAsync($"""
                UPDATE pelanggan SET nama = @Nama, alamat = @Alamat, telp = @Telp, level_kode = @LevelKode, cabang_id = @CabangId,
                       salesman_id = @SalesmanId, npwp = @Npwp, aktif = @Aktif, cabang_asal = @pemilik
                       {(modePusat ? ", limit_kredit = @LimitKredit, tempo_hari = @TempoHari" : "")}
                 WHERE id = @Id
                """, new { p.Id, p.Nama, p.Alamat, p.Telp, p.LevelKode, p.CabangId, p.SalesmanId, p.Npwp, p.Aktif, pemilik, p.LimitKredit, p.TempoHari }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "PELANGGAN_UBAH", p.Nama);
            return p.Id;
        }, ct);
    }

    public Task<List<Pilihan>> LevelAsync(CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT gen_random_uuid() AS id, kode, nama FROM level_harga ORDER BY urutan", null, ct);

    public Task<List<Pilihan>> SalesmanAsync(Guid? cabangId, CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("""
            SELECT id, '' AS kode, nama FROM salesman WHERE aktif AND dihapus_pada IS NULL
               AND (@c::uuid IS NULL OR cabang_id IS NULL OR cabang_id = @c) ORDER BY nama
            """, new { c = cabangId }, ct);

    public sealed class BarisPiutang
    {
        public Guid PenjualanId { get; set; }
        public string No { get; set; } = "";
        public string Cabang { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public DateTime? JatuhTempo { get; set; }
        public decimal Total { get; set; }
        public decimal Retur { get; set; }
        public decimal Dibayar { get; set; }
        public decimal Sisa { get; set; }
        public int HariLewat { get; set; }
        public string Pelanggan { get; set; } = "";
        public string JatuhTempoTeks => JatuhTempo?.ToString("dd-MM-yyyy") ?? "-";
    }

    /// <summary>Faktur yang belum lunas. pelangganId null = semua pelanggan.</summary>
    public Task<List<BarisPiutang>> PiutangAsync(Guid? pelangganId, Guid? cabangId, CancellationToken ct = default) =>
        db.DaftarAsync<BarisPiutang>("""
            SELECT v.penjualan_id, v.no, c.kode AS cabang, v.tanggal::timestamp AS tanggal, v.jatuh_tempo::timestamp AS jatuh_tempo,
                   v.total, v.retur, v.dibayar, v.sisa, v.hari_lewat::int AS hari_lewat, pl.nama AS pelanggan
              FROM v_piutang v JOIN cabang c ON c.id = v.cabang_id JOIN pelanggan pl ON pl.id = v.pelanggan_id
             WHERE v.sisa > 0 AND (@p::uuid IS NULL OR v.pelanggan_id = @p) AND (@c::uuid IS NULL OR v.cabang_id = @c)
             ORDER BY v.jatuh_tempo NULLS LAST, v.tanggal
            """, new { p = pelangganId, c = cabangId }, ct);

    public sealed record UmurPiutang(decimal BelumJatuhTempo, decimal Hari1_30, decimal Hari31_60, decimal Lebih60);

    public async Task<UmurPiutang> UmurAsync(Guid? pelangganId, Guid? cabangId, CancellationToken ct = default)
    {
        var d = await PiutangAsync(pelangganId, cabangId, ct);
        return new UmurPiutang(d.Where(x => x.HariLewat == 0).Sum(x => x.Sisa),
                               d.Where(x => x.HariLewat is >= 1 and <= 30).Sum(x => x.Sisa),
                               d.Where(x => x.HariLewat is >= 31 and <= 60).Sum(x => x.Sisa),
                               d.Where(x => x.HariLewat > 60).Sum(x => x.Sisa));
    }

    public sealed class BarisKartu
    {
        public DateTime Tanggal { get; set; }
        public string NoBukti { get; set; } = "";
        public string Keterangan { get; set; } = "";
        public decimal Tagihan { get; set; }
        public decimal Bayar { get; set; }
        public decimal Saldo { get; set; }
        public string TanggalTeks => Tanggal.ToString("dd-MM-yyyy");
        public string TagihanTeks => Tagihan == 0 ? "" : Format.Angka(Tagihan);
        public string BayarTeks => Bayar == 0 ? "" : Format.Angka(Bayar);
        public string SaldoTeks => Format.Angka(Saldo);
    }

    /// <summary>Kartu piutang: faktur (tagihan), uang muka, retur potong piutang, pembayaran. Saldo berjalan.</summary>
    public async Task<List<BarisKartu>> KartuAsync(Guid pelangganId, DateTime dari, DateTime sampai, CancellationToken ct = default)
    {
        var rows = await db.DaftarAsync<BarisKartu>("""
            SELECT * FROM (
              SELECT p.tanggal::timestamp AS tanggal, p.no AS no_bukti,
                     'Faktur penjualan' || COALESCE(', jt ' || to_char(p.jatuh_tempo, 'DD-MM'), '') AS keterangan,
                     p.total AS tagihan, 0::numeric AS bayar
                FROM penjualan p WHERE p.pelanggan_id = @p AND p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI'
              UNION ALL
              SELECT p.tanggal::timestamp, p.no, 'Uang muka ' || string_agg(pb.metode, '+'), 0, sum(pb.jumlah)
                FROM penjualan p JOIN penjualan_bayar pb ON pb.penjualan_id = p.id AND pb.dihapus_pada IS NULL
               WHERE p.pelanggan_id = @p AND p.cara_bayar = 'KREDIT' AND p.status = 'SELESAI'
               GROUP BY p.id
              UNION ALL
              SELECT r.dibuat_pada::timestamp, r.no, 'Retur: ' || COALESCE((SELECT string_agg(DISTINCT rd.alasan, ', ') FROM retur_detail rd WHERE rd.retur_id = r.id), ''),
                     0, r.total
                FROM retur r JOIN penjualan p ON p.id = r.penjualan_id
               WHERE p.pelanggan_id = @p AND r.status = 'SELESAI' AND r.penyelesaian = 'POTONG_TAGIHAN'
              UNION ALL
              SELECT b.dibuat_pada::timestamp, b.no, initcap(b.metode) || COALESCE(' ' || b.referensi, ''), 0, b.jumlah
                FROM pembayaran b WHERE b.pelanggan_id = @p AND b.jenis = 'PIUTANG' AND b.dihapus_pada IS NULL
            ) x ORDER BY tanggal, tagihan DESC
            """, new { p = pelangganId }, ct);
        decimal saldo = 0;
        foreach (var r in rows) { saldo += r.Tagihan - r.Bayar; r.Saldo = saldo; }
        return rows.Where(r => r.Tanggal.Date >= dari.Date && r.Tanggal.Date <= sampai.Date).ToList();
    }
}

/// <summary>Pembayaran piutang (kwitansi) &amp; pembayaran hutang ke supplier.</summary>
public sealed class PembayaranRepository(Db db)
{
    public sealed record Alokasi(Guid FakturId, decimal Jumlah);

    /// <summary>
    /// Terima pembayaran piutang. Alokasi kosong = otomatis ke faktur paling lama jatuh tempo dulu (FIFO).
    /// Hanya faktur milik cabang ini yang bisa dilunasi dari cabang ini.
    /// </summary>
    public Task<(Guid Id, string No)> TerimaPiutangAsync(KonteksToko toko, Guid pelangganId, decimal jumlah, string metode,
        string? referensi, string? keterangan, IReadOnlyList<Alokasi>? alokasi, Guid olehId, string? pemilik = null, CancellationToken ct = default)
    {
        if (jumlah <= 0) throw new AturanBisnisException("Jumlah pembayaran harus lebih dari 0");
        // pemilik "PST" = dicatat BO Pusat untuk faktur cabang (mis. transfer ke rekening Surabaya); turun ke toko lewat sinkron
        var k = pemilik ?? toko.CabangKode;
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            var terbuka = (await c.QueryAsync<(Guid Id, string No, decimal Sisa)>("""
                SELECT v.penjualan_id, v.no, v.sisa FROM v_piutang v
                 WHERE v.pelanggan_id = @pelangganId AND v.cabang_id = @cab AND v.sisa > 0
                 ORDER BY v.jatuh_tempo NULLS LAST, v.tanggal
                """, new { pelangganId, cab = toko.CabangId }, t)).ToList();
            if (terbuka.Count > 0)
                await c.ExecuteAsync("SELECT 1 FROM penjualan WHERE id = ANY(@ids) FOR UPDATE", new { ids = terbuka.Select(x => x.Id).ToArray() }, t);

            var rencana = alokasi is { Count: > 0 } ? alokasi.ToList() : BagiFifo(terbuka.Select(x => (x.Id, x.Sisa)), jumlah);
            if (rencana.Sum(a => a.Jumlah) != jumlah)
                throw new AturanBisnisException($"Pembayaran {Format.Rupiah(jumlah)} melebihi sisa piutang cabang ini ({Format.Rupiah(terbuka.Sum(x => x.Sisa))})");
            foreach (var a in rencana)
            {
                var f = terbuka.FirstOrDefault(x => x.Id == a.FakturId);
                if (f.Id == Guid.Empty) throw new AturanBisnisException("Faktur sudah lunas / bukan milik cabang ini");
                if (a.Jumlah > f.Sisa) throw new AturanBisnisException($"Bayar faktur {f.No} melebihi sisanya ({Format.Rupiah(f.Sisa)})");
            }

            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@k, 'KW', 'YYMM')", new { k }, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO pembayaran (no, jenis, cabang_id, pelanggan_id, metode, jumlah, referensi, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, 'PIUTANG', @cab, @pelangganId, @metode, @jumlah, @referensi, @keterangan, @olehId, @k) RETURNING id
                """, new { no, cab = toko.CabangId, pelangganId, metode, jumlah, referensi, keterangan, olehId, k }, t);
            foreach (var a in rencana.Where(a => a.Jumlah > 0))
                await c.ExecuteAsync("""
                    INSERT INTO pembayaran_alokasi (pembayaran_id, penjualan_id, jumlah, cabang_asal) VALUES (@id, @FakturId, @Jumlah, @k)
                    """, new { id, a.FakturId, a.Jumlah, k }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, k, "TERIMA_PIUTANG", no, new { jumlah, metode, cabang = toko.CabangKode });
            return (id, no!);
        }, ct);
    }

    /// <summary>Bagi uang ke tagihan paling lama dulu.</summary>
    public static List<Alokasi> BagiFifo(IEnumerable<(Guid Id, decimal Sisa)> tagihan, decimal uang)
    {
        var hasil = new List<Alokasi>();
        foreach (var (id, sisa) in tagihan)
        {
            if (uang <= 0) break;
            var ambil = Math.Min(sisa, uang);
            hasil.Add(new Alokasi(id, ambil));
            uang -= ambil;
        }
        return hasil;
    }

    public async Task<DokumenKwitansi> KwitansiAsync(Guid id, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var k = await c.QueryFirstAsync<DokumenKwitansi>("""
            SELECT b.no, b.dibuat_pada::timestamp AS tanggal, COALESCE(pl.nama, s.nama) AS dari, b.metode, b.referensi, b.jumlah,
                   COALESCE((SELECT sum(v.sisa) FROM v_piutang v WHERE v.pelanggan_id = b.pelanggan_id), 0) AS sisa_piutang
              FROM pembayaran b LEFT JOIN pelanggan pl ON pl.id = b.pelanggan_id LEFT JOIN supplier s ON s.id = b.supplier_id
             WHERE b.id = @id
            """, new { id });
        var rincian = await c.QueryAsync<(string No, decimal Jumlah)>("""
            SELECT COALESCE(p.no, pb.no), a.jumlah
              FROM pembayaran_alokasi a LEFT JOIN penjualan p ON p.id = a.penjualan_id LEFT JOIN pembelian pb ON pb.id = a.pembelian_id
             WHERE a.pembayaran_id = @id AND a.dihapus_pada IS NULL
            """, new { id });
        k.Untuk = string.Join(", ", rincian.Select(r => $"Faktur {r.No} ({Format.Angka(r.Jumlah)})"));
        return k;
    }

    /// <summary>Bayar hutang supplier (BO Pusat). FIFO ke penerimaan kredit paling lama.</summary>
    public Task<(Guid Id, string No)> BayarHutangAsync(Guid supplierId, decimal jumlah, string metode, string? referensi,
        string? keterangan, Guid olehId, CancellationToken ct = default)
    {
        if (jumlah <= 0) throw new AturanBisnisException("Jumlah pembayaran harus lebih dari 0");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            var pusat = await c.ExecuteScalarAsync<Guid>("SELECT id FROM cabang WHERE kode = 'PST'", null, t);
            var terbuka = (await c.QueryAsync<(Guid Id, decimal Sisa)>("""
                SELECT pembelian_id, sisa FROM v_hutang WHERE supplier_id = @supplierId AND sisa > 0 ORDER BY jatuh_tempo NULLS LAST, tanggal
                """, new { supplierId }, t)).ToList();
            var rencana = BagiFifo(terbuka, jumlah);
            if (rencana.Sum(a => a.Jumlah) != jumlah)
                throw new AturanBisnisException($"Pembayaran melebihi sisa hutang ({Format.Rupiah(terbuka.Sum(x => x.Sisa))})");
            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis('PST', 'BH', 'YYMM')", null, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO pembayaran (no, jenis, cabang_id, supplier_id, metode, jumlah, referensi, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, 'HUTANG', @pusat, @supplierId, @metode, @jumlah, @referensi, @keterangan, @olehId, 'PST') RETURNING id
                """, new { no, pusat, supplierId, metode, jumlah, referensi, keterangan, olehId }, t);
            foreach (var a in rencana)
                await c.ExecuteAsync("INSERT INTO pembayaran_alokasi (pembayaran_id, pembelian_id, jumlah, cabang_asal) VALUES (@id, @FakturId, @Jumlah, 'PST')",
                    new { id, a.FakturId, a.Jumlah }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", "BAYAR_HUTANG", no, new { jumlah, metode });
            return (id, no!);
        }, ct);
    }
}

/// <summary>Supplier &amp; hutang (BO Pusat).</summary>
public sealed class SupplierRepository(Db db)
{
    public sealed class BarisSupplier
    {
        public Guid Id { get; set; }
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string? Alamat { get; set; }
        public string? Telp { get; set; }
        public int TempoHari { get; set; }
        public bool Aktif { get; set; } = true;
        public decimal Hutang { get; set; }
        public string HutangTeks => Format.Angka(Hutang);
        public override string ToString() => $"{Kode} · {Nama}";
    }

    /// <summary>denganHutang = false untuk toko (app_bo_toko tidak boleh membaca total pembelian).</summary>
    public Task<List<BarisSupplier>> DaftarAsync(string? cari, bool denganHutang, CancellationToken ct = default) =>
        db.DaftarAsync<BarisSupplier>($"""
            SELECT s.id, s.kode, s.nama, s.alamat, s.telp, s.tempo_hari, s.aktif,
                   {(denganHutang ? "COALESCE((SELECT sum(sisa) FROM v_hutang h WHERE h.supplier_id = s.id), 0)" : "0")} AS hutang
              FROM supplier s WHERE s.dihapus_pada IS NULL
               AND (@t::text IS NULL OR s.nama ILIKE '%' || @t || '%' OR s.kode ILIKE '%' || @t || '%')
             ORDER BY s.nama
            """, new { t = string.IsNullOrWhiteSpace(cari) ? null : cari.Trim() }, ct);

    public Task<Guid> SimpanAsync(BarisSupplier s, Guid olehId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(s.Nama)) throw new AturanBisnisException("Nama supplier wajib diisi");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            if (s.Id == Guid.Empty)
            {
                var kode = string.IsNullOrWhiteSpace(s.Kode)
                    ? await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis('PST', 'SUP', '')", null, t) : s.Kode.Trim().ToUpperInvariant();
                return await c.ExecuteScalarAsync<Guid>("""
                    INSERT INTO supplier (kode, nama, alamat, telp, tempo_hari, aktif) VALUES (@kode, @Nama, @Alamat, @Telp, @TempoHari, @Aktif) RETURNING id
                    """, new { kode, s.Nama, s.Alamat, s.Telp, s.TempoHari, s.Aktif }, t);
            }
            await c.ExecuteAsync("UPDATE supplier SET nama = @Nama, alamat = @Alamat, telp = @Telp, tempo_hari = @TempoHari, aktif = @Aktif WHERE id = @Id", s, t);
            return s.Id;
        }, ct);
    }

    public sealed class BarisHutang
    {
        public Guid PembelianId { get; set; }
        public string No { get; set; } = "";
        public string Cabang { get; set; } = "";
        public string? NoFakturSupplier { get; set; }
        public DateTime Tanggal { get; set; }
        public DateTime? JatuhTempo { get; set; }
        public decimal Total { get; set; }
        public decimal Dibayar { get; set; }
        public decimal Sisa { get; set; }
        public int HariLewat { get; set; }
        public string Supplier { get; set; } = "";
    }

    public Task<List<BarisHutang>> HutangAsync(Guid? supplierId, CancellationToken ct = default) =>
        db.DaftarAsync<BarisHutang>("""
            SELECT h.pembelian_id, h.no, c.kode AS cabang, h.no_faktur_supplier, h.tanggal::timestamp AS tanggal,
                   h.jatuh_tempo::timestamp AS jatuh_tempo, h.total, h.dibayar, h.sisa, h.hari_lewat::int AS hari_lewat, s.nama AS supplier
              FROM v_hutang h JOIN cabang c ON c.id = h.cabang_id JOIN supplier s ON s.id = h.supplier_id
             WHERE h.sisa > 0 AND (@s::uuid IS NULL OR h.supplier_id = @s)
             ORDER BY h.jatuh_tempo NULLS LAST
            """, new { s = supplierId }, ct);
}
