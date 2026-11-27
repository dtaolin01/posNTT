using PosToko.Core.Models;

namespace PosToko.Core.Services;

/// <summary>Konversi antara satuan besar (CRT, DZ) dan satuan dasar (KLG).</summary>
public static class KonversiSatuan
{
    public static decimal KeDasar(Barang barang, string satuan, decimal qty) => qty * barang.IsiDari(satuan);

    /// <summary>
    /// Teks stok yang mudah dibaca, sama seperti pos.fn_stok_teks:
    ///   45 KLG dengan CRT isi 4 -> "11 CRT 1 KLG"
    /// satuanTampil null = satuan terkecil yang lebih besar dari satuan dasar.
    /// </summary>
    public static string Teks(Barang barang, decimal qtyDasar, string? satuanTampil = null)
    {
        var besar = satuanTampil is null
            ? barang.Satuan.Where(s => s.Isi > 1).OrderBy(s => s.Isi).FirstOrDefault()
            : barang.Satuan.FirstOrDefault(s => s.Satuan == satuanTampil);

        if (besar is null || besar.Isi <= 1 || qtyDasar < besar.Isi)
            return $"{Angka(qtyDasar)} {barang.SatuanDasar}";

        var jumlahBesar = Math.Truncate(qtyDasar / besar.Isi);
        var sisa = qtyDasar - jumlahBesar * besar.Isi;
        return sisa > 0
            ? $"{Angka(jumlahBesar)} {besar.Satuan} {Angka(sisa)} {barang.SatuanDasar}"
            : $"{Angka(jumlahBesar)} {besar.Satuan}";
    }

    private static string Angka(decimal d) => d.ToString("0.###", Format.Indonesia);
}
