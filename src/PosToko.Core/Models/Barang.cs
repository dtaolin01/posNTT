namespace PosToko.Core.Models;

/// <summary>Satu satuan yang dimiliki barang. Contoh: CRT berisi 4 (KLG).</summary>
public sealed record BarangSatuan(string Satuan, decimal Isi, string? Barcode, bool BisaJual = true);

/// <summary>Harga jual umum (CabangId = null) atau khusus satu cabang.</summary>
public sealed record HargaJual(string Satuan, string LevelKode, Guid? CabangId, decimal Harga);

/// <summary>Harga bertingkat: beli minimal MinQty (dalam satuan ini) -> harga per satuan turun.</summary>
public sealed record HargaBertingkat(string Satuan, string LevelKode, Guid? CabangId, decimal MinQty, decimal Harga);

/// <summary>
/// Barang lengkap dengan semua satuan & harganya. Dimuat sekali lalu disimpan di memori kasir
/// supaya scan barcode terasa instan.
/// </summary>
public sealed class Barang
{
    public Guid Id { get; init; }
    public string Kode { get; init; } = "";
    public string Nama { get; init; } = "";
    public string SatuanDasar { get; init; } = "";
    public bool KenaPpn { get; init; } = true;
    public decimal StokMinimum { get; init; }
    public bool Aktif { get; init; } = true;
    public string? Kategori { get; init; }

    public List<BarangSatuan> Satuan { get; init; } = new();
    public List<HargaJual> Harga { get; init; } = new();
    public List<HargaBertingkat> HargaBertingkat { get; init; } = new();

    /// <summary>Isi satuan dalam satuan dasar. Melempar error jika satuan tidak dikenal barang ini.</summary>
    public decimal IsiDari(string satuan)
    {
        var s = Satuan.FirstOrDefault(x => string.Equals(x.Satuan, satuan, StringComparison.OrdinalIgnoreCase))
            ?? throw new AturanBisnisException($"{Nama} tidak punya satuan {satuan}");
        return s.Isi;
    }

    /// <summary>Satuan yang bisa dipilih di kasir, urut dari terkecil (KLG, CRT, DZ).</summary>
    public IReadOnlyList<BarangSatuan> SatuanJual =>
        Satuan.Where(s => s.BisaJual).OrderBy(s => s.Isi).ToList();

    /// <summary>Cari satuan berdasarkan barcode (scan karton -> CRT).</summary>
    public BarangSatuan? SatuanDariBarcode(string barcode) =>
        Satuan.FirstOrDefault(s => s.Barcode == barcode);
}

/// <summary>Pelanggaran aturan bisnis; pesannya aman ditampilkan ke kasir.</summary>
public sealed class AturanBisnisException(string pesan) : Exception(pesan);
