using Dapper;
using PosToko.Core;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>Mutasi antar cabang: dibuat &amp; dikirim cabang PENGIRIM, diterima cabang PENERIMA.</summary>
public sealed class MutasiRepository(Db db)
{
    public sealed record BarisKirim(Guid BarangId, string Satuan, decimal Isi, decimal Qty, string? Keterangan);
    public sealed record BarisTerima(Guid MutasiDetailId, decimal QtyTerima, string? Keterangan);

    /// <summary>Simpan mutasi (DRAFT) lalu langsung kirim jika kirimSekarang = true (stok asal berkurang).</summary>
    public Task<(Guid Id, string No)> BuatAsync(KonteksToko toko, Guid keGudangId, string? kendaraan, string? sopir, string? keterangan,
        IReadOnlyList<BarisKirim> baris, bool kirimSekarang, Guid olehId, CancellationToken ct = default)
    {
        var isi = baris.Where(b => b.Qty > 0).ToList();
        if (isi.Count == 0) throw new AturanBisnisException("Mutasi belum ada barangnya");
        if (keGudangId == toko.GudangId) throw new AturanBisnisException("Gudang tujuan sama dengan gudang asal");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@k, 'MT', 'YYMM')", new { k = toko.CabangKode }, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO mutasi (no, dari_gudang_id, ke_gudang_id, kendaraan, sopir, keterangan, cabang_asal)
                VALUES (@no, @dari, @keGudangId, @kendaraan, @sopir, @keterangan, @k) RETURNING id
                """, new { no, dari = toko.GudangId, keGudangId, kendaraan, sopir, keterangan, k = toko.CabangKode }, t);
            foreach (var b in isi)
                await c.ExecuteAsync("""
                    INSERT INTO mutasi_detail (mutasi_id, barang_id, satuan, isi, qty_kirim, keterangan, cabang_asal)
                    VALUES (@id, @BarangId, @Satuan, @Isi, @Qty, @Keterangan, @k)
                    """, new { id, b.BarangId, b.Satuan, b.Isi, b.Qty, b.Keterangan, k = toko.CabangKode }, t);
            if (kirimSekarang) await c.ExecuteAsync("SELECT fn_kirim_mutasi(@id, @olehId)", new { id, olehId }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, toko.CabangKode, kirimSekarang ? "MUTASI_KIRIM" : "MUTASI_DRAFT", no);
            return (id, no!);
        }, ct);
    }

    public Task KirimAsync(Guid id, Guid olehId, string cabangKode, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            await c.ExecuteAsync("SELECT fn_kirim_mutasi(@id, @olehId)", new { id, olehId }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "MUTASI_KIRIM", null);
        }, ct);

    /// <summary>Konfirmasi terima di cabang PENERIMA. Selisih (pecah/hilang) dicatat per baris.</summary>
    public Task TerimaAsync(KonteksToko toko, Guid mutasiId, IReadOnlyList<BarisTerima> baris, string? keterangan, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var ke = await c.ExecuteScalarAsync<Guid>("SELECT ke_gudang_id FROM mutasi WHERE id = @mutasiId", new { mutasiId }, t);
            if (ke != toko.GudangId) throw new AturanBisnisException("Mutasi ini bukan untuk gudang cabang ini");
            if (baris.Any(b => b.QtyTerima < 0)) throw new AturanBisnisException("Jumlah diterima tidak boleh minus");
            var tid = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO mutasi_terima (mutasi_id, diterima_oleh, keterangan, cabang_asal) VALUES (@mutasiId, @olehId, @keterangan, @k)
                RETURNING id
                """, new { mutasiId, olehId, keterangan, k = toko.CabangKode }, t);
            foreach (var b in baris)
                await c.ExecuteAsync("""
                    INSERT INTO mutasi_terima_detail (mutasi_terima_id, mutasi_detail_id, qty_terima, keterangan, cabang_asal)
                    VALUES (@tid, @MutasiDetailId, @QtyTerima, @Keterangan, @k)
                    """, new { tid, b.MutasiDetailId, b.QtyTerima, b.Keterangan, k = toko.CabangKode }, t);
            await c.ExecuteAsync("SELECT fn_terima_mutasi(@tid)", new { tid }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, toko.CabangKode, "MUTASI_TERIMA", null);
        }, ct);

    public sealed class BarisDaftar
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public string DariKode { get; set; } = "";
        public string KeKode { get; set; } = "";
        public Guid DariGudangId { get; set; }
        public Guid KeGudangId { get; set; }
        public string Status { get; set; } = "";
        public bool AdaSelisih { get; set; }
        public DateTime Dibuat { get; set; }
        public string Arah => $"{DariKode} → {KeKode}";
        public string StatusTeks => Status switch
        {
            "SELESAI" when AdaSelisih => "Selisih", "SELESAI" => "Selesai", "DIKIRIM" => "Dikirim", "DRAFT" => "Draft", "BATAL" => "Batal", _ => Status,
        };
    }

    public Task<List<BarisDaftar>> DaftarAsync(Guid? gudangId, CancellationToken ct = default) =>
        db.DaftarAsync<BarisDaftar>("""
            SELECT m.id, m.no, cd.kode AS dari_kode, ck.kode AS ke_kode, m.dari_gudang_id, m.ke_gudang_id, m.status_gabungan AS status,
                   EXISTS (SELECT 1 FROM v_mutasi_detail d WHERE d.mutasi_id = m.id AND d.selisih <> 0) AS ada_selisih,
                   m.dibuat_pada::timestamp AS dibuat
              FROM v_mutasi m
              JOIN gudang gd ON gd.id = m.dari_gudang_id JOIN cabang cd ON cd.id = gd.cabang_id
              JOIN gudang gk ON gk.id = m.ke_gudang_id   JOIN cabang ck ON ck.id = gk.cabang_id
             WHERE m.dihapus_pada IS NULL AND (@g::uuid IS NULL OR m.dari_gudang_id = @g OR m.ke_gudang_id = @g)
             ORDER BY m.dibuat_pada DESC LIMIT 200
            """, new { g = gudangId }, ct);

    public async Task<DokumenMutasi?> AmbilAsync(Guid id, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var h = await c.QueryFirstOrDefaultAsync<DokumenMutasi>("""
            SELECT m.id, m.no, gd.nama AS dari, gk.nama AS ke, cd.kode AS dari_kode, ck.kode AS ke_kode, m.status_gabungan AS status,
                   m.tgl_kirim::timestamp AS tgl_kirim, m.tgl_terima::timestamp AS tgl_terima, m.kendaraan, m.sopir, m.keterangan
              FROM v_mutasi m
              JOIN gudang gd ON gd.id = m.dari_gudang_id JOIN cabang cd ON cd.id = gd.cabang_id
              JOIN gudang gk ON gk.id = m.ke_gudang_id   JOIN cabang ck ON ck.id = gk.cabang_id
             WHERE m.id = @id
            """, new { id });
        if (h is null) return null;
        h.Baris = (await c.QueryAsync<BarisMutasi>("""
            SELECT mutasi_detail_id, barang_id, kode, nama, satuan, isi, qty_kirim, qty_terima, keterangan_terima
              FROM v_mutasi_detail WHERE mutasi_id = @id ORDER BY nama
            """, new { id })).ToList();
        return h;
    }
}

/// <summary>Stok opname: toko menghitung &amp; mengajukan, Owner menyetujui, server toko memposting.</summary>
public sealed class OpnameRepository(Db db)
{
    public sealed class BarisOpname
    {
        public Guid Id { get; set; }
        public Guid BarangId { get; set; }
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string SatuanDasar { get; set; } = "";
        public decimal QtySistem { get; set; }
        public decimal? QtyFisik { get; set; }
        public string? FisikTeks { get; set; }
        public string? Keterangan { get; set; }
        public string StokSistemTeks { get; set; } = "";
        public decimal NilaiSelisih { get; set; }       // hanya terisi untuk Pusat
        public decimal? Selisih => QtyFisik is null ? null : QtyFisik - QtySistem;
        public string SelisihTeks => Selisih is { } s ? (s == 0 ? "0" : (s > 0 ? "+" : "−") + Format.Angka(Math.Abs(s)) + " " + SatuanDasar) : "belum";
    }

    public sealed class HeaderOpname
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public Guid GudangId { get; set; }
        public string CabangKode { get; set; } = "";
        public string Gudang { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public string Status { get; set; } = "";
        public string? Kategori { get; set; }
        public string? Keterangan { get; set; }
        public int JumlahBarang { get; set; }
        public int SudahDihitung { get; set; }
        public int JumlahSelisih { get; set; }
        public string? Keputusan { get; set; }
        public string Ringkasan => $"{SudahDihitung} dari {JumlahBarang} dihitung · {JumlahSelisih} selisih";
        public override string ToString() => $"{No} · {CabangKode} · {Status}";
    }

    public Task<Guid> MulaiAsync(Guid gudangId, Guid[]? kategori, string? keterangan, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, (c, t) => c.ExecuteScalarAsync<Guid>("SELECT fn_mulai_opname(@gudangId, @kategori, @keterangan, @olehId)",
            new { gudangId, kategori = kategori ?? [], keterangan, olehId }, t), ct);

    private const string PilihHeader = """
        SELECT o.id, o.no, o.gudang_id, c.kode AS cabang_kode, g.nama AS gudang, o.tanggal::timestamp AS tanggal, o.status, o.kategori, o.keterangan,
               (SELECT count(*) FROM opname_detail d WHERE d.opname_id = o.id)::int AS jumlah_barang,
               (SELECT count(*) FROM opname_detail d WHERE d.opname_id = o.id AND d.qty_fisik IS NOT NULL)::int AS sudah_dihitung,
               (SELECT count(*) FROM opname_detail d WHERE d.opname_id = o.id AND d.qty_fisik <> d.qty_sistem)::int AS jumlah_selisih,
               (SELECT keputusan FROM persetujuan p WHERE p.ref_id = o.id AND p.dihapus_pada IS NULL) AS keputusan
          FROM opname o JOIN gudang g ON g.id = o.gudang_id JOIN cabang c ON c.id = g.cabang_id
        """;

    public Task<List<HeaderOpname>> DaftarAsync(Guid? gudangId, string? status, CancellationToken ct = default) =>
        db.DaftarAsync<HeaderOpname>(PilihHeader + """
             WHERE o.dihapus_pada IS NULL AND (@g::uuid IS NULL OR o.gudang_id = @g) AND (@s::text IS NULL OR o.status = @s)
             ORDER BY o.dibuat_pada DESC LIMIT 100
            """, new { g = gudangId, s = status }, ct);

    public Task<HeaderOpname?> HeaderAsync(Guid id, CancellationToken ct = default) =>
        db.SatuAsync<HeaderOpname>(PilihHeader + " WHERE o.id = @id", new { id }, ct);

    /// <summary>Baris opname. denganNilai = true hanya untuk Pusat (membaca HPP).</summary>
    public Task<List<BarisOpname>> BarisAsync(Guid id, bool denganNilai, CancellationToken ct = default) =>
        db.DaftarAsync<BarisOpname>($"""
            SELECT d.id, d.barang_id, b.kode, b.nama, b.satuan_dasar, d.qty_sistem, d.qty_fisik, d.fisik_teks, d.keterangan,
                   fn_stok_teks(d.barang_id, d.qty_sistem) AS stok_sistem_teks,
                   {(denganNilai ? "round(COALESCE(d.qty_fisik - d.qty_sistem, 0) * COALESCE(s.hpp, 0), 0)" : "0::numeric")} AS nilai_selisih
              FROM opname_detail d JOIN opname o ON o.id = d.opname_id JOIN barang b ON b.id = d.barang_id
              {(denganNilai ? "LEFT JOIN stok s ON s.gudang_id = o.gudang_id AND s.barang_id = d.barang_id" : "")}
             WHERE d.opname_id = @id AND d.dihapus_pada IS NULL ORDER BY b.nama
            """, new { id }, ct);

    public sealed record IsiHitung(Guid DetailId, decimal? QtyFisik, string? FisikTeks, string? Keterangan);

    public Task SimpanHitungAsync(Guid opnameId, IReadOnlyList<IsiHitung> isi, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var status = await c.ExecuteScalarAsync<string>("SELECT status FROM opname WHERE id = @opnameId FOR UPDATE", new { opnameId }, t);
            if (status != "HITUNG") throw new AturanBisnisException("Opname sudah diajukan / diposting, tidak bisa diubah");
            foreach (var i in isi)
            {
                if (i.QtyFisik < 0) throw new AturanBisnisException("Hitung fisik tidak boleh minus");
                await c.ExecuteAsync("""
                    UPDATE opname_detail SET qty_fisik = @QtyFisik, fisik_teks = @FisikTeks, keterangan = @Keterangan
                     WHERE id = @DetailId AND opname_id = @opnameId
                    """, new { i.QtyFisik, i.FisikTeks, i.Keterangan, i.DetailId, opnameId }, t);
            }
        }, ct);

    public Task AjukanAsync(Guid opnameId, Guid olehId, string cabangKode, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var dihitung = await c.ExecuteScalarAsync<int>("SELECT count(*) FROM opname_detail WHERE opname_id = @opnameId AND qty_fisik IS NOT NULL", new { opnameId }, t);
            if (dihitung == 0) throw new AturanBisnisException("Belum ada barang yang dihitung");
            var n = await c.ExecuteAsync("UPDATE opname SET status = 'DIAJUKAN', diajukan_pada = now() WHERE id = @opnameId AND status = 'HITUNG'", new { opnameId }, t);
            if (n == 0) throw new AturanBisnisException("Opname tidak berstatus HITUNG");
            await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "OPNAME_AJUKAN", null);
        }, ct);

    /// <summary>Owner (BO Pusat) setujui / tolak. Posting stok terjadi di server toko (otomatis lewat sinkron).</summary>
    public Task PutuskanAsync(Guid opnameId, bool setuju, string? catatan, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            await c.ExecuteAsync("SELECT fn_putuskan_opname(@opnameId, @k, @catatan, @olehId)",
                new { opnameId, k = setuju ? "SETUJU" : "TOLAK", catatan, olehId }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", setuju ? "OPNAME_SETUJU" : "OPNAME_TOLAK", null, new { catatan });
        }, ct);

    /// <summary>Jalankan persetujuan Owner yang sudah turun (dipanggil Sync &amp; tombol di BO toko).</summary>
    public Task<int> ProsesPersetujuanAsync(CancellationToken ct = default) =>
        db.SatuAsync<int>("SELECT fn_proses_persetujuan()", null, ct);
}

/// <summary>Kas masuk / keluar (biaya toko, setoran).</summary>
public sealed class KasRepository(Db db)
{
    public static readonly string[] KategoriKeluar =
        ["Bensin / Transport", "Makan & Minum", "Listrik / Air / Internet", "Upah Harian", "Bongkar Muat", "ATK & Plastik",
         "Perbaikan", "Setoran ke Bank / Pusat", "Lain-lain"];
    public static readonly string[] KategoriMasuk = ["Tambah Modal Laci", "Pendapatan Lain", "Lain-lain"];

    /// <summary>Kategori yang BUKAN biaya (tidak masuk laba rugi).</summary>
    public static readonly string[] BukanBiaya = ["Setoran ke Bank / Pusat", "Tambah Modal Laci"];

    public Task<(Guid Id, string No)> SimpanAsync(KonteksToko toko, string jenis, string kategori, decimal jumlah, string? keterangan,
        Guid? shiftId, Guid olehId, DateTime? tanggal = null, CancellationToken ct = default)
    {
        if (jumlah <= 0) throw new AturanBisnisException("Jumlah harus lebih dari 0");
        if (jenis is not ("MASUK" or "KELUAR")) throw new AturanBisnisException("Jenis kas tidak dikenal");
        if (string.IsNullOrWhiteSpace(kategori)) throw new AturanBisnisException("Pilih kategori");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis(@k, @j, 'YYMM')",
                new { k = toko.CabangKode, j = jenis == "MASUK" ? "KM" : "KK" }, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO kas (no, cabang_id, shift_id, tanggal, jenis, kategori, jumlah, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, @CabangId, @shiftId, COALESCE(@tanggal::date, current_date), @jenis, @kategori, @jumlah, @keterangan, @olehId, @CabangKode)
                RETURNING id
                """, new { no, toko.CabangId, shiftId, tanggal, jenis, kategori, jumlah, keterangan, olehId, toko.CabangKode }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, toko.CabangKode, "KAS_" + jenis, no, new { kategori, jumlah });
            return (id, no!);
        }, ct);
    }

    public Task BatalAsync(Guid id, Guid olehId, string cabangKode, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var no = await c.ExecuteScalarAsync<string>("UPDATE kas SET dihapus_pada = now() WHERE id = @id AND cabang_asal = @cabangKode RETURNING no",
                new { id, cabangKode }, t) ?? throw new AturanBisnisException("Kas tidak ditemukan / milik cabang lain");
            await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "KAS_BATAL", no);
        }, ct);

    public sealed class BarisKas
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public string Cabang { get; set; } = "";
        public string Jenis { get; set; } = "";
        public string Kategori { get; set; } = "";
        public decimal Jumlah { get; set; }
        public string? Keterangan { get; set; }
        public string Oleh { get; set; } = "";
        public string? Shift { get; set; }
        public string TanggalTeks => Tanggal.ToString("dd-MM-yyyy");
        public string JumlahTeks => (Jenis == "KELUAR" ? "−" : "+") + Format.Angka(Jumlah);
    }

    public Task<List<BarisKas>> DaftarAsync(Guid? cabangId, DateTime dari, DateTime sampai, CancellationToken ct = default) =>
        db.DaftarAsync<BarisKas>("""
            SELECT k.id, k.no, k.tanggal::timestamp AS tanggal, c.kode AS cabang, k.jenis, k.kategori, k.jumlah, k.keterangan,
                   COALESCE(u.nama, '-') AS oleh, s.nama_shift AS shift
              FROM kas k JOIN cabang c ON c.id = k.cabang_id LEFT JOIN pengguna u ON u.id = k.dibuat_oleh
              LEFT JOIN shift_kasir s ON s.id = k.shift_id
             WHERE k.dihapus_pada IS NULL AND (@cab::uuid IS NULL OR k.cabang_id = @cab) AND k.tanggal BETWEEN @dari::date AND @sampai::date
             ORDER BY k.tanggal DESC, k.dibuat_pada DESC
            """, new { cab = cabangId, dari, sampai }, ct);
}
