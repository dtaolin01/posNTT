using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;

namespace PosToko.Printing;

/// <summary>
/// Struk thermal 80 mm (48 karakter) / 58 mm (32 karakter) sesuai mockup "Struk Kasir 80 mm".
/// Selalu dibuat dari data yang SUDAH tersimpan (DokumenJual), jadi cetak ulang hasilnya sama persis.
/// </summary>
public static class StrukKasir
{
    public static byte[] Buat(KopToko kop, DokumenJual n, bool kertas80mm = true, bool bukaLaci = true, bool salinan = false)
    {
        var p = new EscPos(kertas80mm ? 48 : 32);
        foreach (var baris in Teks(kop, n, p.Lebar, salinan))
        {
            switch (baris)
            {
                case { Gaya: GayaBaris.Judul }: p.Tengah().Tebal().Baris(baris.Isi).Tebal(false).Kiri(); break;
                case { Gaya: GayaBaris.Tengah }: p.Tengah().Baris(baris.Isi).Kiri(); break;
                case { Gaya: GayaBaris.Tebal }: p.Tebal().Baris(baris.Isi).Tebal(false); break;
                default: p.Baris(baris.Isi); break;
            }
        }
        p.Potong();
        if (bukaLaci) p.BukaLaci();
        return p.Hasil();
    }

    public enum GayaBaris { Biasa, Judul, Tengah, Tebal }
    public sealed record BarisStruk(string Isi, GayaBaris Gaya = GayaBaris.Biasa);

    /// <summary>
    /// Isi struk sebagai baris teks (dipakai untuk cetak &amp; pratinjau di layar &amp; tes otomatis).
    /// Dibuat ringkas supaya kertas hemat: 80 mm = satu baris per barang, PPN satu baris, tanpa baris kosong.
    /// </summary>
    public static List<BarisStruk> Teks(KopToko kop, DokumenJual n, int lebar = 48, bool salinan = false)
    {
        var o = new List<BarisStruk>();
        void B(string s, GayaBaris g = GayaBaris.Biasa) => o.Add(new BarisStruk(s, g));
        void KK(string kiri, string kanan, GayaBaris g = GayaBaris.Biasa) => B(Teks2.KiriKanan(kiri, kanan, lebar), g);
        var garis = new string('-', lebar);

        // Kop: nama, alamat + telp (digabung bila muat satu baris)
        B(kop.NamaToko, GayaBaris.Judul);
        var telp = string.IsNullOrWhiteSpace(kop.Telp) ? "" : "Telp " + kop.Telp;
        var alamat = (kop.Alamat ?? "").Trim();
        if (alamat.Length > 0 && telp.Length > 0 && alamat.Length + telp.Length + 3 <= lebar) B(alamat + " - " + telp, GayaBaris.Tengah);
        else
        {
            foreach (var s in Teks2.Bungkus(alamat, lebar)) B(s, GayaBaris.Tengah);
            if (telp.Length > 0) B(telp, GayaBaris.Tengah);
        }
        if (salinan) B("** CETAK ULANG **", GayaBaris.Tengah);
        if (n.Status == "BATAL") B("** NOTA DIBATALKAN **", GayaBaris.Tengah);
        B(garis);
        KK(n.No, n.Tanggal.ToString("dd-MM-yy HH:mm"));
        var plg = string.IsNullOrWhiteSpace(n.Pelanggan) || n.Pelanggan == "Umum" ? "" : "Plg: " + n.Pelanggan;
        KK("Kasir: " + n.Kasir, plg);
        B(garis);

        foreach (var i in n.Baris)
        {
            var jumlah = Format.Angka(i.Qty * i.Harga);
            var qty = $"{Format.Angka(i.Qty)} {i.Satuan}" + (i.Qty != 1 ? " x" + Format.Angka(i.Harga) : "");
            var sisa = lebar - jumlah.Length - qty.Length - 2;
            if (sisa >= 12)
            {
                // satu baris: NAMA BARANG      2 ZAK x61.000    122.000
                var nama = Teks2.Kiri(i.Nama.ToUpperInvariant(), sisa);
                B(nama + " " + Teks2.KiriKanan(qty, jumlah, lebar - sisa - 1));
            }
            else
            {
                foreach (var s in Teks2.Bungkus(i.Nama.ToUpperInvariant(), lebar)) B(s);
                KK($"  {Format.Angka(i.Qty)} {i.Satuan} x {Format.Angka(i.Harga)}", jumlah);
            }
            if (i.Diskon > 0) KK("    Diskon" + (i.DiskonTeks is { } t && t.Contains('%') ? " " + t : ""), "-" + Format.Angka(i.Diskon));
        }
        B(garis);

        var totalDiskon = n.TotalDiskonBaris + n.DiskonNota;
        if (totalDiskon > 0)
        {
            KK($"Subtotal ({Format.Angka(n.Baris.Sum(b => b.Qty))} item)", Format.Angka(n.Subtotal + n.TotalDiskonBaris));
            KK("Total Diskon", "-" + Format.Angka(totalDiskon));
        }
        KK("TOTAL", Format.Angka(n.Total), GayaBaris.Tebal);
        foreach (var b in n.Bayar) KK(Pembayaran.NamaMetode(b.Metode) + (b.Referensi is { } r ? " " + r : ""), Format.Angka(b.Jumlah));
        if (n.CaraBayar == "KREDIT")
        {
            KK("SISA (PIUTANG)", Format.Angka(n.SisaPiutang), GayaBaris.Tebal);
            if (n.JatuhTempo is { } jt) B("Jatuh tempo: " + jt.ToString("dd-MM-yyyy"));
        }
        else KK("Kembali", Format.Angka(n.Kembalian), GayaBaris.Tebal);
        if (n.HargaTermasukPpn && n.Ppn > 0) KK("Termasuk PPN 11%", Format.Angka(n.Ppn));

        B(garis);
        foreach (var s in Teks2.Bungkus(kop.CatatanKaki, lebar)) B(s, GayaBaris.Tengah);
        var hemat = totalDiskon > 0 ? " - Anda hemat " + Format.Rupiah(totalDiskon) : "";
        if (("TERIMA KASIH" + hemat).Length <= lebar) B("TERIMA KASIH" + hemat, GayaBaris.Tengah);
        else { B("TERIMA KASIH", GayaBaris.Tengah); B(hemat.TrimStart(' ', '-'), GayaBaris.Tengah); }
        return o;
    }

    /// <summary>Laporan tutup shift di kertas thermal (mockup "Laporan Tutup Shift").</summary>
    public static byte[] BuatLaporanShift(KopToko kop, RingkasanShift r, string terminal, bool kertas80mm = true)
    {
        var p = new EscPos(kertas80mm ? 48 : 32);
        foreach (var b in TeksLaporanShift(kop, r, terminal, p.Lebar))
        {
            if (b.Gaya == GayaBaris.Judul) p.Tengah().Tebal().Baris(b.Isi).Tebal(false).Kiri();
            else if (b.Gaya == GayaBaris.Tebal) p.Tebal().Baris(b.Isi).Tebal(false);
            else if (b.Gaya == GayaBaris.Tengah) p.Tengah().Baris(b.Isi).Kiri();
            else p.Baris(b.Isi);
        }
        p.Potong();
        return p.Hasil();
    }

    public static List<BarisStruk> TeksLaporanShift(KopToko kop, RingkasanShift r, string terminal, int lebar = 48)
    {
        var o = new List<BarisStruk>();
        void B(string s, GayaBaris g = GayaBaris.Biasa) => o.Add(new BarisStruk(s, g));
        void KK(string kiri, decimal nilai, GayaBaris g = GayaBaris.Biasa) => B(Teks2.KiriKanan(kiri, Format.Angka(nilai), lebar), g);
        var garis = new string('-', lebar);
        B(kop.NamaToko, GayaBaris.Judul);
        B("LAPORAN TUTUP SHIFT", GayaBaris.Judul);
        B(garis);
        B(Teks2.KiriKanan("Kasir", r.NamaKasir, lebar));
        B(Teks2.KiriKanan("Shift / Terminal", $"{r.NamaShift} / {terminal}", lebar));
        B(Teks2.KiriKanan("Buka", r.BukaPada.ToString("dd-MM-yy HH:mm"), lebar));
        B(Teks2.KiriKanan("Tutup", (r.TutupPada ?? DateTime.Now).ToString("dd-MM-yy HH:mm"), lebar));
        B(garis); B("PENJUALAN", GayaBaris.Tebal);
        B(Teks2.KiriKanan("Jumlah nota", r.JumlahNota.ToString(), lebar));
        if (r.JumlahBatal > 0) B(Teks2.KiriKanan("Nota batal", r.JumlahBatal.ToString(), lebar));
        KK("Penjualan bersih", r.PenjualanBersih);
        B(garis); B("PER CARA BAYAR", GayaBaris.Tebal);
        KK("Tunai (setelah kembalian)", r.TunaiBersih);
        KK("Debit / Kartu Kredit", r.Kartu);
        KK("QRIS / Transfer", r.QrisTransfer);
        if (r.Lainnya > 0) KK("Voucher", r.Lainnya);
        if (r.Piutang > 0) KK("Kredit (piutang)", r.Piutang);
        B(garis); B("KAS LACI", GayaBaris.Tebal);
        KK("Modal awal", r.ModalAwal);
        KK("+ Tunai masuk", r.TunaiBersih);
        if (r.KasMasuk > 0) KK("+ Kas masuk", r.KasMasuk);
        if (r.KasKeluar > 0) KK("- Kas keluar", r.KasKeluar);
        if (r.ReturTunai > 0) KK("- Retur uang kembali", r.ReturTunai);
        KK("Seharusnya di laci", r.SeharusnyaDiLaci, GayaBaris.Tebal);
        if (r.UangFisik is { } f) KK("Uang fisik", f);
        if (r.Selisih is { } s) KK("SELISIH", s, GayaBaris.Tebal);
        B(garis);
        B(Teks2.KiriKanan("Kasir", "Supervisor", lebar));
        B(""); B("");
        B(Teks2.KiriKanan($"({r.NamaKasir})", "(............)", lebar));
        return o;
    }
}

/// <summary>Bantuan menyusun teks lebar tetap.</summary>
public static class Teks2
{
    /// <summary>Kiri &amp; kanan dalam satu baris: "Subtotal ........ 226.500"</summary>
    public static string KiriKanan(string kiri, string kanan, int lebar)
    {
        if (kanan.Length >= lebar) return kanan[..lebar];
        if (kiri.Length + kanan.Length + 1 > lebar) kiri = kiri[..Math.Max(0, lebar - kanan.Length - 1)];
        return kiri + new string(' ', Math.Max(1, lebar - kiri.Length - kanan.Length)) + kanan;
    }

    /// <summary>Pecah teks panjang menjadi beberapa baris sesuai lebar kertas.</summary>
    public static IEnumerable<string> Bungkus(string? teks, int lebar)
    {
        var baris = "";
        foreach (var kata in (teks ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var k = kata.Length > lebar ? kata[..lebar] : kata;
            if (baris.Length + k.Length + 1 > lebar && baris.Length > 0) { yield return baris; baris = ""; }
            baris = baris.Length == 0 ? k : baris + " " + k;
        }
        if (baris.Length > 0) yield return baris;
    }

    public static string Kiri(string? s, int n) { s ??= ""; return s.Length >= n ? s[..n] : s.PadRight(n); }
    public static string Kanan(string? s, int n) { s ??= ""; return s.Length >= n ? s[^n..] : s.PadLeft(n); }
    public static string Tengah(string? s, int n)
    {
        s ??= "";
        if (s.Length >= n) return s[..n];
        var kiri = (n - s.Length) / 2;
        return new string(' ', kiri) + s + new string(' ', n - s.Length - kiri);
    }
}
