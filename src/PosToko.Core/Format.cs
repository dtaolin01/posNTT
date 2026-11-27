using System.Globalization;

namespace PosToko.Core;

/// <summary>Format angka & uang gaya Indonesia: 1.234.567,5</summary>
public static class Format
{
    public static readonly CultureInfo Indonesia = CultureInfo.GetCultureInfo("id-ID");

    /// <summary>568000 -> "Rp 568.000"</summary>
    public static string Rupiah(decimal nilai) => "Rp " + Angka(nilai);

    /// <summary>568000 -> "568.000" (tanpa Rp, untuk kolom tabel & struk)</summary>
    public static string Angka(decimal nilai) =>
        nilai == Math.Truncate(nilai)
            ? nilai.ToString("#,0", Indonesia)
            : nilai.ToString("#,0.##", Indonesia);

    /// <summary>Pembulatan rupiah standar (0,5 ke atas), dipakai untuk PPN.</summary>
    public static decimal BulatRupiah(decimal nilai) => Math.Round(nilai, 0, MidpointRounding.AwayFromZero);
}
