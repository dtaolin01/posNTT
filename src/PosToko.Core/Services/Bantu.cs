using System.Globalization;
using System.Text.RegularExpressions;
using PosToko.Core.Models;

namespace PosToko.Core.Services;

/// <summary>Hitung diskon dari teks: "5000" (rupiah), "10%", atau bertingkat "3%+1%" (seperti di faktur).</summary>
public static partial class Diskon
{
    public static decimal Hitung(decimal bruto, string? teks)
    {
        teks = (teks ?? "").Replace(" ", "");
        if (teks.Length == 0 || teks == "0" || teks == "—" || teks == "-") return 0;
        if (!teks.Contains('%'))
        {
            var rp = Angka.Parse(teks);
            return rp;
        }
        var sisa = bruto;
        foreach (var bagian in teks.Split('+', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!bagian.EndsWith('%')) throw new AturanBisnisException($"Format diskon '{teks}' tidak dikenal. Contoh: 5000, 10%, 3%+1%");
            var persen = Angka.Parse(bagian.TrimEnd('%'));
            if (persen is < 0 or > 100) throw new AturanBisnisException("Persen diskon harus 0–100");
            sisa -= sisa * persen / 100;
        }
        return Format.BulatRupiah(bruto - sisa);
    }
}

/// <summary>Baca angka yang diketik orang Indonesia: "1.250.000", "2,5", "1250000".</summary>
public static class Angka
{
    public static decimal Parse(string? teks)
    {
        if (!TryParse(teks, out var v)) throw new AturanBisnisException($"'{teks}' bukan angka");
        return v;
    }

    public static bool TryParse(string? teks, out decimal hasil)
    {
        hasil = 0;
        teks = (teks ?? "").Trim().Replace("Rp", "", StringComparison.OrdinalIgnoreCase).Replace(" ", "");
        if (teks.Length == 0) return false;
        // titik = pemisah ribuan, koma = desimal (gaya Indonesia)
        var normal = teks.Replace(".", "").Replace(',', '.');
        return decimal.TryParse(normal, NumberStyles.Number, CultureInfo.InvariantCulture, out hasil);
    }
}

/// <summary>
/// Baca jumlah campur satuan untuk stok opname / penerimaan: "11 CRT + 1 KLG", "3 DZ 4", "45", "2,5".
/// Angka tanpa satuan = satuan dasar. Hasil dalam SATUAN DASAR.
/// </summary>
public static partial class ParserQty
{
    [GeneratedRegex(@"(?<n>\d+(?:[.,]\d+)?)\s*(?<s>[A-Za-z]+)?")]
    private static partial Regex Pola();

    public static decimal KeDasar(Barang barang, string teks)
    {
        teks = (teks ?? "").Trim();
        if (teks.Length == 0) throw new AturanBisnisException("Jumlah kosong");
        decimal total = 0;
        var ada = false;
        foreach (Match m in Pola().Matches(teks))
        {
            ada = true;
            var n = Angka.Parse(m.Groups["n"].Value);
            var s = m.Groups["s"].Success ? m.Groups["s"].Value.ToUpperInvariant() : barang.SatuanDasar;
            total += n * barang.IsiDari(s);
        }
        if (!ada) throw new AturanBisnisException($"'{teks}' tidak bisa dibaca. Contoh: 11 CRT + 1 KLG");
        return total;
    }
}

/// <summary>Pecahan uang di laci untuk layar Tutup Shift.</summary>
public static class PecahanUang
{
    public static readonly int[] Kertas = [100_000, 50_000, 20_000, 10_000, 5_000, 2_000, 1_000];

    /// <summary>Total dari jumlah lembar per pecahan + nilai koin (rupiah).</summary>
    public static decimal Total(IReadOnlyDictionary<int, int> lembar, decimal koin) =>
        lembar.Sum(p => (decimal)p.Key * p.Value) + koin;
}

/// <summary>Ringkasan satu shift kasir (dihitung database, lihat ShiftRepository.RingkasanAsync).</summary>
public sealed class RingkasanShift
{
    public Guid ShiftId { get; set; }
    public string NamaKasir { get; set; } = "";
    public string NamaShift { get; set; } = "";
    public DateTime BukaPada { get; set; }
    public DateTime? TutupPada { get; set; }
    public int JumlahNota { get; set; }
    public int JumlahBatal { get; set; }
    public decimal PenjualanBersih { get; set; }   // total nota selesai
    public decimal Tunai { get; set; }             // uang tunai diterima (sebelum kembalian)
    public decimal Kembalian { get; set; }
    public decimal Kartu { get; set; }             // debit + kartu kredit
    public decimal QrisTransfer { get; set; }
    public decimal Lainnya { get; set; }           // voucher
    public decimal Piutang { get; set; }           // penjualan kredit (belum dibayar)
    public decimal ModalAwal { get; set; }
    public decimal KasMasuk { get; set; }
    public decimal KasKeluar { get; set; }
    public decimal ReturTunai { get; set; }        // uang dikembalikan ke pelanggan dari laci
    public decimal? UangFisik { get; set; }

    public decimal TunaiBersih => Tunai - Kembalian;
    public decimal SeharusnyaDiLaci => ModalAwal + TunaiBersih + KasMasuk - KasKeluar - ReturTunai;
    public decimal? Selisih => UangFisik is null ? null : UangFisik - SeharusnyaDiLaci;
}
