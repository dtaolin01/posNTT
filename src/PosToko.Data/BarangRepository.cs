using Dapper;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>Membaca barang lengkap dengan satuan & harga.</summary>
public sealed class BarangRepository(Db db)
{
    // Kelas baris untuk Dapper. Kolom satuan_dasar otomatis masuk ke SatuanDasar (lihat Db.cs)
    private sealed class BarisBarang
    {
        public Guid Id { get; set; }
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public string SatuanDasar { get; set; } = "";
        public bool KenaPpn { get; set; }
        public decimal StokMinimum { get; set; }
        public bool Aktif { get; set; }
        public string? Kategori { get; set; }
    }
    private sealed class BarisSatuan
    {
        public Guid BarangId { get; set; }
        public string Satuan { get; set; } = "";
        public decimal Isi { get; set; }
        public string? Barcode { get; set; }
        public bool BisaJual { get; set; }
    }
    private sealed class BarisHarga
    {
        public Guid BarangId { get; set; }
        public string Satuan { get; set; } = "";
        public string LevelKode { get; set; } = "";
        public Guid? CabangId { get; set; }
        public decimal Harga { get; set; }
        public decimal MinQty { get; set; }
    }

    /// <summary>
    /// Muat SEMUA barang aktif beserta harganya untuk satu cabang.
    /// Kasir memanggil ini saat buka aplikasi, lalu menyimpannya di memori (scan jadi instan).
    /// </summary>
    public Task<List<Barang>> MuatSemuaAsync(Guid cabangId, CancellationToken ct = default) =>
        MuatAsync("b.aktif AND b.dihapus_pada IS NULL", new { cabangId }, cabangId, ct);

    /// <summary>Muat ulang satu barang (dipanggil saat ada notifikasi harga_berubah).</summary>
    public async Task<Barang?> MuatSatuAsync(Guid barangId, Guid cabangId, CancellationToken ct = default) =>
        (await MuatAsync("b.id = @barangId", new { barangId, cabangId }, cabangId, ct)).FirstOrDefault();

    /// <summary>Cari untuk layar F2 / daftar barang: kode, nama, atau barcode.</summary>
    public Task<List<Barang>> CariAsync(string teks, Guid cabangId, int maks = 50, CancellationToken ct = default) =>
        MuatAsync("""
            b.aktif AND b.dihapus_pada IS NULL AND (
                b.kode ILIKE @pola OR b.nama ILIKE @pola
                OR EXISTS (SELECT 1 FROM barang_satuan s WHERE s.barang_id = b.id AND s.barcode = @teks))
            """, new { pola = "%" + teks.Trim() + "%", teks = teks.Trim(), cabangId, maks }, cabangId, ct, "LIMIT @maks");

    /// <summary>Daftar barang untuk BO (filter kategori, termasuk nonaktif).</summary>
    public Task<List<Barang>> DaftarAsync(string? teks, Guid? kategoriId, bool termasukNonaktif, Guid cabangId, int maks = 500, CancellationToken ct = default) =>
        MuatAsync("""
            b.dihapus_pada IS NULL AND (@semua OR b.aktif) AND (@kat::uuid IS NULL OR b.kategori_id = @kat) AND (
                @pola = '%%' OR b.kode ILIKE @pola OR b.nama ILIKE @pola
                OR EXISTS (SELECT 1 FROM barang_satuan s WHERE s.barang_id = b.id AND s.barcode = @teks))
            """, new { pola = "%" + (teks ?? "").Trim() + "%", teks = (teks ?? "").Trim(), kat = kategoriId, semua = termasukNonaktif, cabangId, maks },
            cabangId, ct, "LIMIT @maks");

    private async Task<List<Barang>> MuatAsync(string where, object param, Guid cabangId, CancellationToken ct, string limit = "")
    {
        await using var conn = await db.BukaAsync(ct);
        // Langkah 1: ambil data barangnya. Langkah 2: satuan & harga untuk barang-barang itu.
        var barang = (await conn.QueryAsync<BarisBarang>(
            $"SELECT b.id, b.kode, b.nama, b.satuan_dasar, b.kena_ppn, b.stok_minimum, b.aktif, k.nama AS kategori FROM barang b LEFT JOIN kategori k ON k.id = b.kategori_id WHERE {where} ORDER BY b.nama {limit}",
            param)).ToList();
        if (barang.Count == 0) return [];

        var ids = barang.Select(b => b.Id).ToArray();

        using var multi = await conn.QueryMultipleAsync("""
            SELECT barang_id, satuan, isi, barcode, bisa_jual FROM barang_satuan
             WHERE barang_id = ANY(@ids) AND dihapus_pada IS NULL ORDER BY isi;
            SELECT barang_id, satuan, level_kode, cabang_id, harga, 0::numeric AS min_qty FROM harga_jual
             WHERE barang_id = ANY(@ids) AND dihapus_pada IS NULL AND (cabang_id IS NULL OR cabang_id = @cabangId);
            SELECT barang_id, satuan, level_kode, cabang_id, harga, min_qty FROM harga_bertingkat
             WHERE barang_id = ANY(@ids) AND dihapus_pada IS NULL AND (cabang_id IS NULL OR cabang_id = @cabangId);
            """, new { ids, cabangId });

        var satuan = (await multi.ReadAsync<BarisSatuan>()).ToLookup(s => s.BarangId);
        var harga = (await multi.ReadAsync<BarisHarga>()).ToLookup(h => h.BarangId);
        var tingkat = (await multi.ReadAsync<BarisHarga>()).ToLookup(h => h.BarangId);

        return barang.Select(b => new Barang
        {
            Id = b.Id, Kode = b.Kode, Nama = b.Nama, SatuanDasar = b.SatuanDasar,
            KenaPpn = b.KenaPpn, StokMinimum = b.StokMinimum, Aktif = b.Aktif, Kategori = b.Kategori,
            Satuan = satuan[b.Id].Select(s => new BarangSatuan(s.Satuan, s.Isi, s.Barcode, s.BisaJual)).ToList(),
            Harga = harga[b.Id].Select(h => new HargaJual(h.Satuan, h.LevelKode, h.CabangId, h.Harga)).ToList(),
            HargaBertingkat = tingkat[b.Id].Select(h => new HargaBertingkat(h.Satuan, h.LevelKode, h.CabangId, h.MinQty, h.Harga)).ToList(),
        }).ToList();
    }

    /// <summary>Stok (satuan dasar) beberapa barang di satu gudang.</summary>
    public async Task<Dictionary<Guid, decimal>> StokAsync(Guid gudangId, IEnumerable<Guid> barangIds, CancellationToken ct = default)
    {
        await using var conn = await db.BukaAsync(ct);
        var rows = await conn.QueryAsync<(Guid BarangId, decimal Qty)>(
            "SELECT barang_id, qty FROM stok WHERE gudang_id = @gudangId AND barang_id = ANY(@ids)",
            new { gudangId, ids = barangIds.ToArray() });
        return rows.ToDictionary(r => r.BarangId, r => r.Qty);
    }

    /// <summary>Teks stok per cabang untuk daftar barang: "BTN 11 CRT 1 KLG · KPG 4 CRT 2 KLG".</summary>
    public async Task<Dictionary<Guid, string>> StokPerCabangAsync(IEnumerable<Guid> barangIds, CancellationToken ct = default)
    {
        await using var conn = await db.BukaAsync(ct);
        var rows = await conn.QueryAsync<(Guid BarangId, string Teks)>("""
            SELECT barang_id, string_agg(cabang_kode || ' ' || stok_teks, ' · ' ORDER BY cabang_kode)
              FROM v_stok_toko WHERE barang_id = ANY(@ids) GROUP BY barang_id
            """, new { ids = barangIds.ToArray() });
        return rows.ToDictionary(r => r.BarangId, r => r.Teks);
    }

    // ================================================================== MASTER (hanya BO Pusat)

    public Task<List<Pilihan>> KategoriAsync(CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT id, '' AS kode, nama FROM kategori WHERE dihapus_pada IS NULL ORDER BY nama", null, ct);

    public Task<List<Pilihan>> MerekAsync(CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT id, '' AS kode, nama FROM merek WHERE dihapus_pada IS NULL ORDER BY nama", null, ct);

    public Task<List<Pilihan>> SatuanAsync(CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT gen_random_uuid() AS id, kode, nama FROM satuan ORDER BY kode", null, ct);

    public Task<Guid> TambahKategoriAsync(string nama, CancellationToken ct = default) =>
        db.SatuAsync<Guid>("""
            INSERT INTO kategori (nama) VALUES (@nama) ON CONFLICT (nama) DO UPDATE SET dihapus_pada = NULL RETURNING id
            """, new { nama = nama.Trim() }, ct);

    public Task<Guid> TambahMerekAsync(string nama, CancellationToken ct = default) =>
        db.SatuAsync<Guid>("""
            INSERT INTO merek (nama) VALUES (@nama) ON CONFLICT (nama) DO UPDATE SET dihapus_pada = NULL RETURNING id
            """, new { nama = nama.Trim() }, ct);

    public sealed class SatuanEdit
    {
        public string Satuan { get; set; } = "";
        public decimal Isi { get; set; } = 1;
        public string? Barcode { get; set; }
        public bool BisaJual { get; set; } = true;
        public bool BisaBeli { get; set; } = true;
        /// <summary>Harga umum per level: ECER, GROSIR_A, GROSIR_B. null / 0 = tidak dijual di level itu.</summary>
        public Dictionary<string, decimal?> Harga { get; set; } = new();
    }

    public sealed record HargaKhusus(Guid? CabangId, string LevelKode, string Satuan, decimal Harga);
    public sealed record Tingkat(Guid? CabangId, string LevelKode, string Satuan, decimal MinQty, decimal Harga);

    public sealed class BarangEdit
    {
        public Guid Id { get; set; }
        public string Kode { get; set; } = "";
        public string Nama { get; set; } = "";
        public Guid? KategoriId { get; set; }
        public Guid? MerekId { get; set; }
        public Guid? SupplierId { get; set; }
        public string SatuanDasar { get; set; } = "PCS";
        public bool KenaPpn { get; set; } = true;
        public decimal StokMinimum { get; set; }
        public bool Aktif { get; set; } = true;
        public List<SatuanEdit> Satuan { get; set; } = new();
        public List<HargaKhusus> HargaCabang { get; set; } = new();
        public List<Tingkat> Bertingkat { get; set; } = new();
    }

    public async Task<BarangEdit?> MuatEditAsync(Guid id, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var b = await c.QueryFirstOrDefaultAsync<BarangEdit>("""
            SELECT id, kode, nama, kategori_id, merek_id, supplier_id, satuan_dasar, kena_ppn, stok_minimum, aktif FROM barang WHERE id = @id
            """, new { id });
        if (b is null) return null;
        var sat = (await c.QueryAsync<SatuanEdit>("""
            SELECT satuan, isi, barcode, bisa_jual, bisa_beli FROM barang_satuan WHERE barang_id = @id AND dihapus_pada IS NULL ORDER BY isi
            """, new { id })).ToList();
        var harga = (await c.QueryAsync<(string Satuan, string Level, Guid? Cabang, decimal Harga)>("""
            SELECT satuan, level_kode, cabang_id, harga FROM harga_jual WHERE barang_id = @id AND dihapus_pada IS NULL
            """, new { id })).ToList();
        foreach (var s in sat)
            foreach (var h in harga.Where(h => h.Cabang is null && h.Satuan == s.Satuan))
                s.Harga[h.Level] = h.Harga;
        b.Satuan = sat;
        b.HargaCabang = harga.Where(h => h.Cabang is not null).Select(h => new HargaKhusus(h.Cabang, h.Level, h.Satuan, h.Harga)).ToList();
        b.Bertingkat = (await c.QueryAsync<(Guid? Cabang, string Level, string Satuan, decimal Min, decimal Harga)>("""
            SELECT cabang_id, level_kode, satuan, min_qty, harga FROM harga_bertingkat WHERE barang_id = @id AND dihapus_pada IS NULL ORDER BY min_qty
            """, new { id })).Select(t => new Tingkat(t.Cabang, t.Level, t.Satuan, t.Min, t.Harga)).ToList();
        return b;
    }

    /// <summary>Simpan barang + satuan + semua harga dalam satu transaksi. Baris yang dihapus di layar = soft delete.</summary>
    public Task<Guid> SimpanAsync(BarangEdit e, Guid olehId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(e.Kode) || string.IsNullOrWhiteSpace(e.Nama)) throw new AturanBisnisException("Kode & nama barang wajib diisi");
        var dasar = e.Satuan.FirstOrDefault(s => s.Satuan == e.SatuanDasar);
        if (dasar is null || dasar.Isi != 1) throw new AturanBisnisException($"Satuan dasar {e.SatuanDasar} wajib ada di daftar satuan dengan isi 1");
        if (e.Satuan.Any(s => s.Isi <= 0)) throw new AturanBisnisException("Isi satuan harus lebih dari 0");
        if (e.Satuan.GroupBy(s => s.Satuan).Any(g => g.Count() > 1)) throw new AturanBisnisException("Ada satuan dobel");
        var barcode = e.Satuan.Where(s => !string.IsNullOrWhiteSpace(s.Barcode)).GroupBy(s => s.Barcode!.Trim()).FirstOrDefault(g => g.Count() > 1);
        if (barcode is not null) throw new AturanBisnisException($"Barcode {barcode.Key} dipakai dua kali");
        if (e.Satuan.SelectMany(s => s.Harga.Values).Any(h => h < 0)) throw new AturanBisnisException("Harga tidak boleh minus");

        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            Guid id = e.Id;
            if (id == Guid.Empty)
            {
                id = await c.ExecuteScalarAsync<Guid>("""
                    INSERT INTO barang (kode, nama, kategori_id, merek_id, supplier_id, satuan_dasar, kena_ppn, stok_minimum, aktif)
                    VALUES (upper(@Kode), @Nama, @KategoriId, @MerekId, @SupplierId, @SatuanDasar, @KenaPpn, @StokMinimum, @Aktif) RETURNING id
                    """, e, t);
            }
            else
            {
                var dasarLama = await c.ExecuteScalarAsync<string>("SELECT satuan_dasar FROM barang WHERE id = @id", new { id }, t);
                var adaStok = await c.ExecuteScalarAsync<bool>("SELECT EXISTS (SELECT 1 FROM stok_kartu WHERE barang_id = @id)", new { id }, t);
                if (dasarLama != e.SatuanDasar && adaStok)
                    throw new AturanBisnisException("Satuan dasar tidak bisa diganti karena barang sudah punya riwayat stok");
                await c.ExecuteAsync("""
                    UPDATE barang SET kode = upper(@Kode), nama = @Nama, kategori_id = @KategoriId, merek_id = @MerekId, supplier_id = @SupplierId,
                           satuan_dasar = @SatuanDasar, kena_ppn = @KenaPpn, stok_minimum = @StokMinimum, aktif = @Aktif
                     WHERE id = @Id
                    """, e, t);
            }

            // satuan
            var satuanAktif = e.Satuan.Select(s => s.Satuan).ToArray();
            await c.ExecuteAsync("UPDATE barang_satuan SET dihapus_pada = now(), barcode = NULL WHERE barang_id = @id AND dihapus_pada IS NULL AND NOT (satuan = ANY(@satuanAktif))",
                new { id, satuanAktif }, t);
            foreach (var s in e.Satuan)
                await c.ExecuteAsync("""
                    INSERT INTO barang_satuan (barang_id, satuan, isi, barcode, bisa_jual, bisa_beli) VALUES (@id, @Satuan, @Isi, @barcode, @BisaJual, @BisaBeli)
                    ON CONFLICT (barang_id, satuan) DO UPDATE SET isi = EXCLUDED.isi, barcode = EXCLUDED.barcode, bisa_jual = EXCLUDED.bisa_jual,
                        bisa_beli = EXCLUDED.bisa_beli, dihapus_pada = NULL
                    """, new { id, s.Satuan, s.Isi, barcode = string.IsNullOrWhiteSpace(s.Barcode) ? null : s.Barcode.Trim(), s.BisaJual, s.BisaBeli }, t);

            // harga umum + khusus cabang: yang tidak ada di layar dihapus (soft). Harga sama tidak dicatat ulang di riwayat.
            var semuaHarga = e.Satuan.SelectMany(s => s.Harga.Where(h => h.Value is > 0).Select(h => new HargaKhusus(null, h.Key, s.Satuan, h.Value!.Value)))
                              .Concat(e.HargaCabang.Where(h => h.Harga > 0 && satuanAktif.Contains(h.Satuan))).ToList();
            var kunci = semuaHarga.Select(h => $"{h.Satuan}|{h.LevelKode}|{h.CabangId}").ToArray();
            await c.ExecuteAsync("""
                UPDATE harga_jual SET dihapus_pada = now() WHERE barang_id = @id AND dihapus_pada IS NULL
                   AND NOT ((satuan || '|' || level_kode || '|' || COALESCE(cabang_id::text, '')) = ANY(@kunci))
                """, new { id, kunci }, t);
            foreach (var h in semuaHarga)
                await c.ExecuteAsync("""
                    INSERT INTO harga_jual (barang_id, satuan, level_kode, cabang_id, harga) VALUES (@id, @Satuan, @LevelKode, @CabangId, @Harga)
                    ON CONFLICT (barang_id, satuan, level_kode, cabang_id) DO UPDATE SET harga = EXCLUDED.harga, dihapus_pada = NULL
                     WHERE harga_jual.harga IS DISTINCT FROM EXCLUDED.harga OR harga_jual.dihapus_pada IS NOT NULL
                    """, new { id, h.Satuan, h.LevelKode, h.CabangId, h.Harga }, t);

            await c.ExecuteAsync("UPDATE harga_bertingkat SET dihapus_pada = now() WHERE barang_id = @id AND dihapus_pada IS NULL", new { id }, t);
            foreach (var b in e.Bertingkat.Where(b => b.MinQty > 0 && b.Harga > 0 && satuanAktif.Contains(b.Satuan)))
                await c.ExecuteAsync("""
                    INSERT INTO harga_bertingkat (barang_id, satuan, level_kode, cabang_id, min_qty, harga)
                    VALUES (@id, @Satuan, @LevelKode, @CabangId, @MinQty, @Harga)
                    ON CONFLICT (barang_id, satuan, level_kode, cabang_id, min_qty) DO UPDATE SET harga = EXCLUDED.harga, dihapus_pada = NULL
                    """, new { id, b.Satuan, b.LevelKode, b.CabangId, b.MinQty, b.Harga }, t);

            await LogRepository.CatatAsync(c, t, olehId, null, "PST", e.Id == Guid.Empty ? "BARANG_TAMBAH" : "BARANG_UBAH", e.Kode);
            return id;
        }, ct);
    }

    /// <summary>
    /// BO toko: ubah harga khusus cabang server ini (lihat database/09_harga_cabang.sql). Harga null/0 = kembali ke harga umum.
    /// Izin, cabang, dan kepemilikan baris (untuk sinkron) diperiksa di database.
    /// </summary>
    public Task SimpanHargaCabangAsync(Guid barangId, IEnumerable<HargaKhusus> daftar, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            foreach (var h in daftar)
                await c.ExecuteAsync("SELECT pos.fn_simpan_harga_cabang(@barangId, @satuan, @level, @harga::numeric, @olehId)",
                    new { barangId, satuan = h.Satuan, level = h.LevelKode, harga = h.Harga > 0 ? h.Harga : (decimal?)null, olehId }, t);
        }, ct);

    public sealed class BarisRiwayatHarga
    {
        public DateTime Waktu { get; set; }
        public string Satuan { get; set; } = "";
        public string Level { get; set; } = "";
        public string Cabang { get; set; } = "Semua";
        public decimal? HargaLama { get; set; }
        public decimal HargaBaru { get; set; }
        public string Oleh { get; set; } = "-";
        public string WaktuTeks => Waktu.ToString("dd-MM-yy HH:mm");
    }

    public Task<List<BarisRiwayatHarga>> RiwayatHargaAsync(Guid barangId, CancellationToken ct = default) =>
        db.DaftarAsync<BarisRiwayatHarga>("""
            SELECT r.waktu::timestamp AS waktu, r.satuan, r.level_kode AS level, COALESCE(c.kode, 'Semua') AS cabang,
                   r.harga_lama, r.harga_baru, COALESCE(u.nama, '-') AS oleh
              FROM harga_riwayat r LEFT JOIN cabang c ON c.id = r.cabang_id LEFT JOIN pengguna u ON u.id = r.diubah_oleh
             WHERE r.barang_id = @barangId ORDER BY r.waktu DESC LIMIT 200
            """, new { barangId }, ct);

    public sealed class InfoHpp
    {
        public string Cabang { get; set; } = "";
        public decimal Qty { get; set; }
        public string StokTeks { get; set; } = "";
        public decimal Hpp { get; set; }
        public decimal? BeliTerakhir { get; set; }
        public DateTime? TglBeliTerakhir { get; set; }
    }

    /// <summary>HPP rata-rata &amp; harga beli terakhir per cabang (HANYA BO Pusat).</summary>
    public Task<List<InfoHpp>> HppAsync(Guid barangId, CancellationToken ct = default) =>
        db.DaftarAsync<InfoHpp>("""
            SELECT s.cabang_kode AS cabang, s.qty, s.stok_teks, s.hpp,
                   (SELECT d.harga / d.isi FROM pembelian_detail d JOIN pembelian p ON p.id = d.pembelian_id
                     WHERE d.barang_id = s.barang_id AND p.gudang_id = s.gudang_id AND p.status = 'SELESAI' ORDER BY p.tanggal DESC, p.dibuat_pada DESC LIMIT 1) AS beli_terakhir,
                   (SELECT p.tanggal::timestamp FROM pembelian_detail d JOIN pembelian p ON p.id = d.pembelian_id
                     WHERE d.barang_id = s.barang_id AND p.gudang_id = s.gudang_id AND p.status = 'SELESAI' ORDER BY p.tanggal DESC, p.dibuat_pada DESC LIMIT 1) AS tgl_beli_terakhir
              FROM v_stok s WHERE s.barang_id = @barangId ORDER BY s.cabang_kode
            """, new { barangId }, ct);
}
