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

    private async Task<List<Barang>> MuatAsync(string where, object param, Guid cabangId, CancellationToken ct, string limit = "")
    {
        await using var conn = await db.BukaAsync(ct);
        // Langkah 1: ambil data barangnya. Langkah 2: satuan & harga untuk barang-barang itu.
        var barang = (await conn.QueryAsync<BarisBarang>(
            $"SELECT b.id, b.kode, b.nama, b.satuan_dasar, b.kena_ppn, b.stok_minimum FROM barang b WHERE {where} ORDER BY b.nama {limit}",
            param)).ToList();
        if (barang.Count == 0) return [];

        var ids = barang.Select(b => b.Id).ToArray();

        using var multi = await conn.QueryMultipleAsync("""
            SELECT barang_id, satuan, isi, barcode, bisa_jual FROM barang_satuan
             WHERE barang_id = ANY(@ids) AND dihapus_pada IS NULL;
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
            KenaPpn = b.KenaPpn, StokMinimum = b.StokMinimum,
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
              FROM v_stok WHERE barang_id = ANY(@ids) GROUP BY barang_id
            """, new { ids = barangIds.ToArray() });
        return rows.ToDictionary(r => r.BarangId, r => r.Teks);
    }
}
