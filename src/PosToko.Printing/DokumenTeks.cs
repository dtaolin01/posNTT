using System.Text;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;

namespace PosToko.Printing;

/// <summary>
/// Dokumen untuk printer dot matrix (½ folio, 80 kolom) dan pratinjau layar: Faktur, Surat Jalan,
/// Nota Retur, PO, Bukti Penerimaan Barang, Kwitansi, Surat Jalan Mutasi. Hasilnya baris teks lebar tetap.
/// Tata letak mengikuti mockup halaman "Nota Cetak".
/// </summary>
public static class DokumenTeks
{
    public const int Lebar = 80;

    private sealed record Kolom(string Judul, int Lebar, bool Kanan = false);

    private static string BarisTabel(IReadOnlyList<Kolom> k, params string[] isi)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < k.Count; i++)
        {
            sb.Append(k[i].Kanan ? Teks2.Kanan(isi[i], k[i].Lebar) : Teks2.Kiri(isi[i], k[i].Lebar));
            if (i < k.Count - 1) sb.Append(' ');
        }
        return sb.ToString().TrimEnd();
    }

    private static List<string> Kop(KopToko kop, string judul)
    {
        var o = new List<string>
        {
            Teks2.KiriKanan(kop.NamaToko, judul, Lebar),
            Teks2.Kiri(kop.Alamat, Lebar).TrimEnd(),
            ("Telp/WA " + kop.Telp + (string.IsNullOrWhiteSpace(kop.Npwp) ? "" : " · NPWP " + kop.Npwp)).Trim(),
            new string('=', Lebar),
        };
        return o;
    }

    private static string Garis => new('-', Lebar);

    private static IEnumerable<string> Tandatangan(params string[] nama)
    {
        var w = Lebar / nama.Length;
        yield return "";
        yield return string.Concat(nama.Select(n => Teks2.Tengah(n, w))).TrimEnd();
        yield return ""; yield return "";
        yield return string.Concat(nama.Select(_ => Teks2.Tengah("(..................)", w))).TrimEnd();
    }

    // ------------------------------------------------------------------ Faktur penjualan
    public static List<string> Faktur(KopToko kop, DokumenJual f)
    {
        var o = Kop(kop, "FAKTUR PENJUALAN");
        o.Add(Teks2.KiriKanan("Kepada Yth:", "No        : " + f.No, Lebar));
        o.Add(Teks2.KiriKanan(f.Pelanggan, "Tanggal   : " + f.Tanggal.ToString("dd-MM-yyyy"), Lebar));
        o.Add(Teks2.KiriKanan(f.PelangganAlamat ?? "", "Jth Tempo : " + (f.JatuhTempo?.ToString("dd-MM-yyyy") ?? "-"), Lebar));
        o.Add(Teks2.KiriKanan("Salesman : " + (f.Salesman ?? "-"),
              "Bayar     : " + (f.CaraBayar == "KREDIT" ? $"Kredit {f.TempoHari} hari" : "Tunai"), Lebar));
        if (f.Status == "BATAL") o.Add("*** FAKTUR DIBATALKAN ***");
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 11), new("Nama Barang", 23), new("Qty", 6, true), new("Sat", 4),
                              new("Harga", 10, true), new("Disc", 6), new("Jumlah", 10, true) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in f.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.Qty), b.Satuan, Format.Angka(b.Harga),
                             b.Diskon > 0 ? (b.DiskonTeks ?? Format.Angka(b.Diskon)) : "", Format.Angka(b.Jumlah)));
        o.Add(Garis);
        var terbilang = Teks2.Bungkus("Terbilang: " + Terbilang.Rupiah(f.Total), 50).ToList();
        var kanan = new List<string> { Teks2.KiriKanan("Subtotal", Format.Angka(f.Subtotal), 28) };
        if (f.DiskonNota > 0) kanan.Add(Teks2.KiriKanan("Diskon nota", "-" + Format.Angka(f.DiskonNota), 28));
        kanan.Add(Teks2.KiriKanan("DPP", Format.Angka(f.Dpp), 28));
        if (f.Ppn > 0) kanan.Add(Teks2.KiriKanan("PPN 11%", Format.Angka(f.Ppn), 28));
        kanan.Add(Teks2.KiriKanan("TOTAL", Format.Angka(f.Total), 28));
        if (f.Dibayar > 0 && f.CaraBayar == "KREDIT")
        {
            kanan.Add(Teks2.KiriKanan("Uang muka", "-" + Format.Angka(f.Dibayar), 28));
            kanan.Add(Teks2.KiriKanan("SISA", Format.Angka(f.SisaPiutang), 28));
        }
        var kiri = terbilang.Concat(Teks2.Bungkus(kop.Rekening is { Length: > 0 } r ? "Pembayaran transfer ke: " + r : "", 50))
                            .Concat(Teks2.Bungkus(kop.CatatanFaktur, 50)).ToList();
        for (var i = 0; i < Math.Max(kiri.Count, kanan.Count); i++)
            o.Add((Teks2.Kiri(i < kiri.Count ? kiri[i] : "", 51) + (i < kanan.Count ? kanan[i] : "")).TrimEnd());
        if (!string.IsNullOrWhiteSpace(f.Keterangan)) o.Add("Keterangan: " + f.Keterangan);
        o.AddRange(Tandatangan("Penerima", "Hormat kami"));
        return o;
    }

    // ------------------------------------------------------------------ Surat jalan (tanpa harga)
    public static List<string> SuratJalan(KopToko kop, DokumenJual f, string? kendaraan = null, string? sopir = null)
    {
        var o = Kop(kop, "SURAT JALAN");
        var noSj = f.No.Replace("-FJ-", "-SJ-");
        o.Add(Teks2.KiriKanan("Dikirim ke:", "No         : " + noSj, Lebar));
        o.Add(Teks2.KiriKanan(f.Pelanggan, "Tanggal    : " + f.Tanggal.ToString("dd-MM-yyyy"), Lebar));
        o.Add(Teks2.KiriKanan(f.PelangganAlamat ?? "", "Ref Faktur : " + f.No, Lebar));
        o.Add(Teks2.KiriKanan("Kendaraan : " + (kendaraan ?? "................"), "Gudang     : " + f.Gudang, Lebar));
        o.Add("Sopir     : " + (sopir ?? "................"));
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 12), new("Nama Barang", 30), new("Qty", 8, true), new("Satuan", 7), new("Keterangan", 15) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in f.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.Qty), b.Satuan,
                             b.Isi > 1 ? $"= {Format.Angka(b.QtyDasar)} {b.SatuanDasar}" : ""));
        o.Add(Garis);
        o.Add($"Total: {f.Baris.Count} jenis barang, {Format.Angka(f.Baris.Sum(b => b.Qty))} unit");
        o.Add("Mohon barang diperiksa saat diterima. Tanpa harga — dokumen pengiriman saja.");
        o.AddRange(Tandatangan("Penerima", "Sopir", "Bagian Gudang"));
        return o;
    }

    // ------------------------------------------------------------------ Nota retur
    public static List<string> Retur(KopToko kop, DokumenRetur r)
    {
        var o = Kop(kop, "NOTA RETUR");
        o.Add(Teks2.KiriKanan("Dari:", "No         : " + r.No, Lebar));
        o.Add(Teks2.KiriKanan(r.Pelanggan, "Tanggal    : " + r.Tanggal.ToString("dd-MM-yyyy"), Lebar));
        o.Add(Teks2.KiriKanan(r.PelangganAlamat ?? "", "Ref        : " + r.RefNo, Lebar));
        o.Add(Teks2.KiriKanan("Penyelesaian : " + r.PenyelesaianTeks, "Barang masuk: " + r.Gudang, Lebar));
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 11), new("Nama Barang", 22), new("Qty", 6, true), new("Sat", 4),
                              new("Harga", 10, true), new("Alasan", 7), new("Jumlah", 10, true) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in r.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.Qty), b.Satuan, Format.Angka(b.Harga), b.Keterangan ?? "", Format.Angka(b.Jumlah)));
        o.Add(Garis);
        o.Add(Teks2.KiriKanan("Terbilang: " + Terbilang.Rupiah(r.Total), "", Lebar).TrimEnd());
        if (!r.HargaTermasukPpn)
        {
            o.Add(Teks2.Kanan(Teks2.KiriKanan("Subtotal", Format.Angka(r.Subtotal), 28), Lebar));
            o.Add(Teks2.Kanan(Teks2.KiriKanan("PPN 11%", Format.Angka(r.Ppn), 28), Lebar));
        }
        o.Add(Teks2.Kanan(Teks2.KiriKanan("TOTAL RETUR", Format.Angka(r.Total), 28), Lebar));
        if (r.Penyelesaian == "POTONG_TAGIHAN") o.Add($"Nilai retur mengurangi piutang {r.RefNo}.");
        o.AddRange(Tandatangan("Pelanggan", "Hormat kami"));
        return o;
    }

    // ------------------------------------------------------------------ PO & Bukti penerimaan
    public static List<string> Po(KopToko kop, DokumenBeli po)
    {
        var o = Kop(kop, "PURCHASE ORDER");
        o.Add(Teks2.KiriKanan("Kepada:", "No      : " + po.No, Lebar));
        o.Add(Teks2.KiriKanan(po.Supplier, "Tanggal : " + po.Tanggal.ToString("dd-MM-yyyy"), Lebar));
        o.Add(Teks2.KiriKanan(po.SupplierAlamat ?? "", "Kirim paling lambat : " + (po.KirimPalingLambat?.ToString("dd-MM-yyyy") ?? "-"), Lebar));
        o.Add(Teks2.KiriKanan($"Kirim ke : {po.Gudang} ({po.CabangKode})", "Pembayaran: " + (po.TempoHari > 0 ? $"Kredit {po.TempoHari} hari" : "Tunai"), Lebar));
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 12), new("Nama Barang", 27), new("Qty", 7, true), new("Sat", 4),
                              new("Harga", 10, true), new("Jumlah", 11, true) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in po.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.QtyPesan), b.Satuan,
                             po.DenganHarga ? Format.Angka(b.Harga) : "", po.DenganHarga ? Format.Angka(b.Jumlah) : ""));
        o.Add(Garis);
        o.Add("Mohon cantumkan No. PO pada faktur & surat jalan.");
        if (po.DenganHarga)
        {
            o.Add(Teks2.Kanan(Teks2.KiriKanan("Subtotal", Format.Angka(po.Subtotal), 28), Lebar));
            o.Add(Teks2.Kanan(Teks2.KiriKanan("PPN 11%", Format.Angka(po.Ppn), 28), Lebar));
            o.Add(Teks2.Kanan(Teks2.KiriKanan("TOTAL", Format.Angka(po.Total), 28), Lebar));
        }
        o.AddRange(Tandatangan("Disetujui", "Pembelian"));
        return o;
    }

    public static List<string> BuktiTerima(KopToko kop, DokumenBeli d)
    {
        var o = Kop(kop, "PENERIMAAN BARANG");
        o.Add(Teks2.KiriKanan("Dari Supplier:", "No        : " + d.No, Lebar));
        o.Add(Teks2.KiriKanan(d.Supplier, "Tanggal   : " + d.Tanggal.ToString("dd-MM-yyyy"), Lebar));
        o.Add(Teks2.KiriKanan("No. faktur supplier: " + (d.NoFakturSupplier ?? "-"), "Ref PO    : " + (d.RefNo ?? "-"), Lebar));
        o.Add(Teks2.KiriKanan("Kendaraan : " + (d.Kendaraan ?? "-"), "Gudang    : " + d.Gudang, Lebar));
        o.Add("Diperiksa : " + (d.DiperiksaOleh ?? "-"));
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 12), new("Nama Barang", 28), new("Dipesan", 8, true), new("Diterima", 8, true),
                              new("Sat", 4), new("Catatan", 11) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in d.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.QtyPesan), Format.Angka(b.QtyDiterima), b.Satuan,
                             b.Catatan ?? (b.QtyDiterima < b.QtyPesan ? "kurang" : "Baik")));
        o.Add(Garis);
        var kurang = d.Baris.Where(b => b.QtyDiterima < b.QtyPesan).ToList();
        if (kurang.Count > 0)
            o.Add("Selisih: " + string.Join(", ", kurang.Select(b => $"{b.Nama} kurang {Format.Angka(b.QtyPesan - b.QtyDiterima)} {b.Satuan}")) + " — dicatat sebagai sisa PO.");
        o.Add("Stok bertambah otomatis setelah dokumen ini disimpan.");
        o.AddRange(Tandatangan("Pengirim", "Bagian Gudang", "Mengetahui"));
        return o;
    }

    // ------------------------------------------------------------------ Kwitansi
    public static List<string> Kwitansi(KopToko kop, DokumenKwitansi k)
    {
        var o = Kop(kop, "KWITANSI");
        o.Add(Teks2.Kanan("No : " + k.No, Lebar));
        o.Add("");
        o.Add("Sudah terima dari  : " + k.Dari);
        foreach (var (s, i) in Teks2.Bungkus(Terbilang.Rupiah(k.Jumlah), Lebar - 21).Select((s, i) => (s, i)))
            o.Add((i == 0 ? "Uang sejumlah      : " : new string(' ', 21)) + s);
        foreach (var (s, i) in Teks2.Bungkus(k.Untuk, Lebar - 21).Select((s, i) => (s, i)))
            o.Add((i == 0 ? "Untuk pembayaran   : " : new string(' ', 21)) + s);
        o.Add("Cara bayar         : " + Pembayaran.NamaMetode(k.Metode) + (k.Referensi is { } r ? " " + r : "") + " tgl " + k.Tanggal.ToString("dd-MM-yyyy"));
        o.Add("Sisa piutang       : " + (k.SisaPiutang == 0 ? "0 (LUNAS)" : Format.Angka(k.SisaPiutang)));
        o.Add("");
        o.Add(Teks2.KiriKanan("Rp " + Format.Angka(k.Jumlah), $"{k.Kota}, {k.Tanggal:dd-MM-yyyy}", Lebar));
        o.Add(""); o.Add(""); o.Add(Teks2.Kanan("(..................)", Lebar));
        return o;
    }

    // ------------------------------------------------------------------ Surat jalan mutasi
    public static List<string> SuratJalanMutasi(KopToko kop, DokumenMutasi m)
    {
        var o = Kop(kop, "SURAT JALAN MUTASI");
        o.Add(Teks2.KiriKanan($"Dari : {m.Dari} ({m.DariKode})", "No       : " + m.No, Lebar));
        o.Add(Teks2.KiriKanan($"Ke   : {m.Ke} ({m.KeKode})", "Tgl kirim: " + (m.TglKirim?.ToString("dd-MM-yyyy") ?? "-"), Lebar));
        o.Add(Teks2.KiriKanan("Kendaraan : " + (m.Kendaraan ?? "-"), "Sopir    : " + (m.Sopir ?? "-"), Lebar));
        o.Add(Garis);
        var k = new Kolom[] { new("No", 3, true), new("Kode", 12), new("Nama Barang", 30), new("Dikirim", 8, true), new("Sat", 4), new("Diterima", 9, true), new("Ket", 8) };
        o.Add(BarisTabel(k, k.Select(x => x.Judul).ToArray()));
        o.Add(Garis);
        var no = 0;
        foreach (var b in m.Baris)
            o.Add(BarisTabel(k, (++no).ToString(), b.Kode, b.Nama, Format.Angka(b.QtyKirim), b.Satuan,
                             b.QtyTerima is { } q ? Format.Angka(q) : "......", b.KeteranganTerima ?? ""));
        o.Add(Garis);
        o.AddRange(Tandatangan("Pengirim", "Sopir", "Penerima"));
        return o;
    }

    /// <summary>Gabung baris jadi satu teks (untuk pratinjau / printer Windows biasa).</summary>
    public static string Gabung(IEnumerable<string> baris) => string.Join(Environment.NewLine, baris);

    /// <summary>Byte untuk printer dot matrix (ESC/P): reset, 10 cpi, isi, form feed.</summary>
    public static byte[] KeDotMatrix(IEnumerable<string> baris, bool formFeed = true)
    {
        var data = new List<byte> { 0x1B, 0x40, 0x1B, 0x50 };       // ESC @ (reset), ESC P (10 cpi = 80 kolom)
        data.AddRange(Encoding.Latin1.GetBytes(string.Join("\r\n", baris).Replace('—', '-').Replace('·', '.').Replace('−', '-').Replace('→', '>') + "\r\n"));
        if (formFeed) data.Add(0x0C);
        return data.ToArray();
    }
}
