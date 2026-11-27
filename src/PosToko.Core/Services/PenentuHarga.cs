using PosToko.Core.Models;

namespace PosToko.Core.Services;

/// <summary>
/// Menentukan harga jual. Aturannya SAMA dengan fungsi database pos.fn_harga:
///   1. harga bertingkat khusus cabang (min_qty terbesar yang &lt;= qty)
///   2. harga bertingkat umum
///   3. harga jual khusus cabang
///   4. harga jual umum
///   5. level grosir tanpa harga -> pakai harga ECER
/// Jika tetap tidak ada harga, hasilnya null dan barang TIDAK boleh dijual.
/// </summary>
public static class PenentuHarga
{
    public const string LevelEcer = "ECER";

    public static decimal? Tentukan(Barang barang, string satuan, string level, Guid cabangId, decimal qty)
    {
        bool cocok(string s, string l) =>
            string.Equals(s, satuan, StringComparison.OrdinalIgnoreCase) && l == level;

        var bertingkat = barang.HargaBertingkat
            .Where(h => cocok(h.Satuan, h.LevelKode) && h.MinQty <= qty
                        && (h.CabangId == cabangId || h.CabangId is null))
            .OrderBy(h => h.CabangId is null)          // khusus cabang dulu
            .ThenByDescending(h => h.MinQty)           // tingkat tertinggi yang tercapai
            .FirstOrDefault();
        if (bertingkat is not null) return bertingkat.Harga;

        var harga = barang.Harga
            .Where(h => cocok(h.Satuan, h.LevelKode) && (h.CabangId == cabangId || h.CabangId is null))
            .OrderBy(h => h.CabangId is null)
            .FirstOrDefault();
        if (harga is not null) return harga.Harga;

        return level != LevelEcer ? Tentukan(barang, satuan, LevelEcer, cabangId, qty) : null;
    }
}
