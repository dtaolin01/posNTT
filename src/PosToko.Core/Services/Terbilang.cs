namespace PosToko.Core.Services;

/// <summary>Angka ke kata untuk faktur & kwitansi: 96459 -> "sembilan puluh enam ribu empat ratus lima puluh sembilan"</summary>
public static class Terbilang
{
    private static readonly string[] Satuan =
        ["", "satu", "dua", "tiga", "empat", "lima", "enam", "tujuh", "delapan", "sembilan", "sepuluh", "sebelas"];

    public static string Rupiah(decimal nilai)
    {
        var bulat = (long)Math.Truncate(nilai);
        var teks = bulat == 0 ? "nol" : Kata(bulat);
        teks = char.ToUpper(teks[0]) + teks[1..];
        return $"# {teks} rupiah #";
    }

    public static string Kata(long n)
    {
        if (n < 0) return "minus " + Kata(-n);
        if (n < 12) return Satuan[n];
        if (n < 20) return Kata(n - 10) + " belas";
        if (n < 100) return Gabung(Kata(n / 10) + " puluh", Kata(n % 10));
        if (n < 200) return Gabung("seratus", Kata(n - 100));
        if (n < 1_000) return Gabung(Kata(n / 100) + " ratus", Kata(n % 100));
        if (n < 2_000) return Gabung("seribu", Kata(n - 1_000));
        if (n < 1_000_000) return Gabung(Kata(n / 1_000) + " ribu", Kata(n % 1_000));
        if (n < 1_000_000_000) return Gabung(Kata(n / 1_000_000) + " juta", Kata(n % 1_000_000));
        if (n < 1_000_000_000_000) return Gabung(Kata(n / 1_000_000_000) + " miliar", Kata(n % 1_000_000_000));
        return Gabung(Kata(n / 1_000_000_000_000) + " triliun", Kata(n % 1_000_000_000_000));
    }

    private static string Gabung(string a, string b) => string.IsNullOrEmpty(b) ? a : a + " " + b;
}
