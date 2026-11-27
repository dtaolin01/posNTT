using PosToko.Core;
using PosToko.Core.Models;

namespace PosToko.Printing;

/// <summary>Data kop & identitas yang dicetak di struk.</summary>
public sealed record KopToko(string NamaToko, string Alamat, string Telp, string? Npwp, string CatatanKaki);

/// <summary>Menyusun struk kasir 80 mm / 58 mm sesuai mockup "Nota Cetak".</summary>
public static class StrukKasir
{
    public static byte[] Buat(KopToko kop, string noNota, DateTime waktu, string kasir, string pelanggan,
                              Nota nota, IReadOnlyList<Pembayaran> bayar, bool kertas80mm = true, bool bukaLaci = true)
    {
        var r = nota.Hitung();
        var p = new EscPos(kertas80mm ? 48 : 32);

        p.Tengah().Tebal().Baris(kop.NamaToko).Tebal(false)
         .Baris(kop.Alamat).Baris("Telp/WA " + kop.Telp);
        if (kertas80mm && !string.IsNullOrWhiteSpace(kop.Npwp)) p.Baris("NPWP " + kop.Npwp);
        p.Kiri().Garis();

        p.Baris("No : " + noNota)
         .KiriKanan("Tgl: " + waktu.ToString("dd-MM-yy HH:mm"), "Kasir: " + kasir)
         .Baris("Plg: " + pelanggan)
         .Garis();

        foreach (var i in nota.Items)
        {
            p.Baris(i.Barang.Nama.ToUpperInvariant());
            p.KiriKanan($"  {Format.Angka(i.Qty)} {i.Satuan} x {Format.Angka(i.Harga)}", Format.Angka(i.Qty * i.Harga));
            if (i.Diskon > 0) p.KiriKanan("    Diskon", "-" + Format.Angka(i.Diskon));
        }
        p.Garis();

        var totalDiskon = nota.Items.Sum(i => i.Diskon) + r.DiskonNota;
        p.KiriKanan("Subtotal", Format.Angka(r.Subtotal + nota.Items.Sum(i => i.Diskon)));
        if (totalDiskon > 0) p.KiriKanan("Total Diskon", "-" + Format.Angka(totalDiskon));
        p.Tebal().KiriKanan("TOTAL", Format.Angka(r.Total)).Tebal(false);

        foreach (var b in bayar) p.KiriKanan(NamaMetode(b.Metode), Format.Angka(b.Jumlah));
        p.Tebal().KiriKanan("Kembali", Format.Angka(HitungBayar.Kembalian(r.Total, bayar))).Tebal(false);

        if (nota.HargaTermasukPpn && r.Ppn > 0)
        {
            p.Garis()
             .KiriKanan("DPP", Format.Angka(r.Dpp))
             .KiriKanan($"PPN {nota.PpnPersen:0}% (termasuk)", Format.Angka(r.Ppn));
        }

        p.Garis().Tengah();
        foreach (var baris in Bungkus(kop.CatatanKaki, p.Lebar)) p.Baris(baris);
        p.Tebal().Baris("TERIMA KASIH").Tebal(false);
        if (totalDiskon > 0) p.Baris("Anda hemat " + Format.Rupiah(totalDiskon));
        p.Kiri().Potong();
        if (bukaLaci) p.BukaLaci();
        return p.Hasil();
    }

    private static string NamaMetode(string m) => m switch
    {
        "TUNAI" => "Tunai", "DEBIT" => "Kartu Debit", "KREDIT" => "Kartu Kredit",
        "QRIS" => "QRIS", "TRANSFER" => "Transfer", "VOUCHER" => "Voucher", _ => m,
    };

    /// <summary>Pecah teks panjang menjadi beberapa baris sesuai lebar kertas.</summary>
    public static IEnumerable<string> Bungkus(string teks, int lebar)
    {
        var baris = "";
        foreach (var kata in teks.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (baris.Length + kata.Length + 1 > lebar && baris.Length > 0) { yield return baris; baris = ""; }
            baris = baris.Length == 0 ? kata : baris + " " + kata;
        }
        if (baris.Length > 0) yield return baris;
    }
}
