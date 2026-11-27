using PosToko.Core.Services;

namespace PosToko.Core.Models;

/// <summary>Satu baris di nota kasir / faktur.</summary>
public sealed class NotaItem
{
    public required Barang Barang { get; init; }
    public required string Satuan { get; set; }
    public decimal Isi { get; set; }            // isi satuan dalam satuan dasar (dikunci saat transaksi)
    public decimal Qty { get; set; }
    public decimal Harga { get; set; }          // per satuan yang dipilih
    public decimal Diskon { get; set; }         // total diskon baris dalam rupiah
    public bool HargaManual { get; set; }       // true jika harga diubah manual (tidak ikut harga otomatis)

    public decimal Jumlah => Qty * Harga - Diskon;
    public decimal QtyDasar => Qty * Isi;
}

/// <summary>
/// Nota penjualan di memori (belum disimpan). Dipakai bersama oleh kasir (POS) dan faktur grosir.
/// Semua perhitungan total ada di sini supaya kasir & back office pasti sama.
/// </summary>
public sealed class Nota
{
    public Nota(Guid cabangId, string levelKode = PenentuHarga.LevelEcer, bool hargaTermasukPpn = true, decimal ppnPersen = 11m)
    {
        CabangId = cabangId;
        LevelKode = levelKode;
        HargaTermasukPpn = hargaTermasukPpn;
        PpnPersen = ppnPersen;
    }

    public Guid CabangId { get; }
    public string LevelKode { get; private set; }
    public bool HargaTermasukPpn { get; }
    public decimal PpnPersen { get; }
    public decimal DiskonNota { get; set; }
    public Guid? PelangganId { get; private set; }

    private readonly List<NotaItem> _items = new();
    public IReadOnlyList<NotaItem> Items => _items;

    // ----------------------------------------------------------- ubah isi nota

    /// <summary>
    /// Tambah barang. Jika barang + satuan yang sama sudah ada, qty-nya ditambah
    /// (scan 3x kaleng yang sama = 1 baris qty 3).
    /// </summary>
    public NotaItem Tambah(Barang barang, string satuan, decimal qty = 1)
    {
        if (qty <= 0) throw new AturanBisnisException("Jumlah harus lebih dari 0");
        var isi = barang.IsiDari(satuan);

        var baris = _items.FirstOrDefault(i => i.Barang.Id == barang.Id && i.Satuan == satuan && i.Diskon == 0);
        if (baris is null)
        {
            baris = new NotaItem { Barang = barang, Satuan = satuan, Isi = isi, Qty = qty };
            _items.Add(baris);
        }
        else
        {
            baris.Qty += qty;
        }
        HitungHargaBaris(baris);
        return baris;
    }

    public void UbahQty(NotaItem baris, decimal qty)
    {
        if (qty <= 0) { Hapus(baris); return; }
        baris.Qty = qty;
        HitungHargaBaris(baris);   // harga bertingkat bisa berubah saat qty naik
    }

    /// <summary>F9: ganti satuan baris (KLG -> CRT). Qty tetap, harga ikut satuan baru.</summary>
    public void GantiSatuan(NotaItem baris, string satuanBaru)
    {
        baris.Isi = baris.Barang.IsiDari(satuanBaru);
        baris.Satuan = satuanBaru;
        baris.HargaManual = false;
        HitungHargaBaris(baris);
    }

    /// <summary>Satuan berikutnya untuk tombol F9 (berputar KLG -> CRT -> DZ -> KLG).</summary>
    public static string SatuanBerikutnya(NotaItem baris)
    {
        var daftar = baris.Barang.SatuanJual;
        var idx = daftar.ToList().FindIndex(s => s.Satuan == baris.Satuan);
        return daftar[(idx + 1) % daftar.Count].Satuan;
    }

    public void Hapus(NotaItem baris) => _items.Remove(baris);

    /// <summary>Pilih pelanggan -> level harga berubah -> semua harga dihitung ulang.</summary>
    public void PilihPelanggan(Guid? pelangganId, string levelKode)
    {
        PelangganId = pelangganId;
        LevelKode = levelKode;
        foreach (var b in _items) HitungHargaBaris(b);
    }

    private void HitungHargaBaris(NotaItem baris)
    {
        if (baris.HargaManual) return;
        baris.Harga = PenentuHarga.Tentukan(baris.Barang, baris.Satuan, LevelKode, CabangId, baris.Qty)
            ?? throw new AturanBisnisException($"{baris.Barang.Nama} ({baris.Satuan}) belum punya harga jual");
    }

    // ----------------------------------------------------------- total

    public decimal Subtotal => _items.Sum(i => i.Jumlah);
    public decimal SetelahDiskon => Subtotal - DiskonNota;

    /// <summary>
    /// Hitung PPN, DPP dan total.
    ///  - Kasir (harga termasuk PPN): total = harga di rak; PPN "diambil dari dalam" (total x 11/111).
    ///  - Faktur grosir (harga belum PPN): total = subtotal + 11%.
    /// Hanya barang yang KenaPpn yang dihitung PPN-nya.
    /// </summary>
    public RingkasanNota Hitung()
    {
        var subtotal = Subtotal;
        if (DiskonNota < 0 || DiskonNota > subtotal) throw new AturanBisnisException("Diskon nota tidak valid");
        var setelahDiskon = subtotal - DiskonNota;
        var faktor = subtotal == 0 ? 0 : setelahDiskon / subtotal;
        var dasarPpn = _items.Where(i => i.Barang.KenaPpn).Sum(i => i.Jumlah) * faktor;

        decimal ppn, total;
        if (HargaTermasukPpn)
        {
            ppn = Format.BulatRupiah(dasarPpn * PpnPersen / (100 + PpnPersen));
            total = setelahDiskon;
        }
        else
        {
            ppn = Format.BulatRupiah(dasarPpn * PpnPersen / 100);
            total = setelahDiskon + ppn;
        }
        return new RingkasanNota(subtotal, DiskonNota, total - ppn, ppn, total, _items.Count);
    }
}

public sealed record RingkasanNota(decimal Subtotal, decimal DiskonNota, decimal Dpp, decimal Ppn, decimal Total, int JumlahBaris);

/// <summary>Satu cara bayar. Satu nota boleh beberapa (mis. tunai + QRIS).</summary>
public sealed record Pembayaran(string Metode, decimal Jumlah, string? Referensi = null)
{
    public static readonly string[] MetodeValid = ["TUNAI", "DEBIT", "KREDIT", "QRIS", "TRANSFER", "VOUCHER"];
}

public static class HitungBayar
{
    /// <summary>
    /// Kembalian hanya dari uang TUNAI. Non-tunai tidak boleh melebihi total
    /// (tidak ada kembalian dari kartu/QRIS).
    /// </summary>
    public static decimal Kembalian(decimal total, IEnumerable<Pembayaran> bayar)
    {
        var list = bayar.ToList();
        var nonTunai = list.Where(b => b.Metode != "TUNAI").Sum(b => b.Jumlah);
        var tunai = list.Where(b => b.Metode == "TUNAI").Sum(b => b.Jumlah);
        if (nonTunai > total) throw new AturanBisnisException("Pembayaran non-tunai melebihi total");
        var kurang = total - nonTunai - tunai;
        if (kurang > 0) throw new AturanBisnisException($"Pembayaran kurang {Format.Rupiah(kurang)}");
        return -kurang;
    }
}
