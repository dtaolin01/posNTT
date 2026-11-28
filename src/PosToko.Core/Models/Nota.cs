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
    public string? DiskonTeks { get; set; }     // yang diketik, mis. "2%" atau "3%+1%" (untuk cetak faktur)
    public bool HargaManual { get; set; }       // true jika harga diubah manual (tidak ikut harga otomatis)

    public decimal Bruto => Qty * Harga;
    public decimal Jumlah => Bruto - Diskon;
    public decimal QtyDasar => Qty * Isi;
}

/// <summary>
/// Nota penjualan di memori (belum disimpan). Dipakai bersama oleh kasir (POS) dan faktur grosir.
/// Semua perhitungan total ada di sini supaya kasir &amp; back office pasti sama.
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
    public decimal PpnPersen { get; set; }
    /// <summary>Diskon nota dalam rupiah (faktur: dari persen, lihat <see cref="DiskonNotaPersen"/>).</summary>
    public decimal DiskonNota { get; set; }
    /// <summary>Jika diisi, DiskonNota dihitung ulang = persen x subtotal.</summary>
    public decimal? DiskonNotaPersen { get; set; }
    /// <summary>Total kasir dibulatkan ke bawah ke kelipatan ini (0 = tidak). Selisihnya jadi diskon.</summary>
    public decimal PembulatanKe { get; set; }
    public Guid? PelangganId { get; private set; }
    public string PelangganNama { get; private set; } = "Umum";

    private readonly List<NotaItem> _items = new();
    public IReadOnlyList<NotaItem> Items => _items;

    // ----------------------------------------------------------- ubah isi nota

    /// <summary>
    /// Tambah barang. Jika barang + satuan yang sama sudah ada (dan belum didiskon), qty-nya ditambah
    /// (scan 3x kaleng yang sama = 1 baris qty 3).
    /// </summary>
    public NotaItem Tambah(Barang barang, string satuan, decimal qty = 1)
    {
        if (qty <= 0) throw new AturanBisnisException("Jumlah harus lebih dari 0");
        var isi = barang.IsiDari(satuan);

        var baris = _items.FirstOrDefault(i => i.Barang.Id == barang.Id && i.Satuan == satuan && i.Diskon == 0 && !i.HargaManual);
        if (baris is null)
        {
            baris = new NotaItem { Barang = barang, Satuan = satuan, Isi = isi, Qty = qty };
            HitungHargaBaris(baris);              // lempar error dulu sebelum masuk nota jika belum ada harga
            _items.Add(baris);
        }
        else
        {
            baris.Qty += qty;
            HitungHargaBaris(baris);
        }
        return baris;
    }

    public void UbahQty(NotaItem baris, decimal qty)
    {
        if (qty <= 0) { Hapus(baris); return; }
        if (qty > 100_000) throw new AturanBisnisException("Jumlah terlalu besar, periksa lagi");
        baris.Qty = qty;
        HitungHargaBaris(baris);   // harga bertingkat bisa berubah saat qty naik
    }

    /// <summary>F9: ganti satuan baris (KLG -> CRT). Qty tetap, harga ikut satuan baru.</summary>
    public void GantiSatuan(NotaItem baris, string satuanBaru)
    {
        var isiBaru = baris.Barang.IsiDari(satuanBaru);
        var lama = (baris.Satuan, baris.Isi, baris.HargaManual, baris.Harga);
        baris.Isi = isiBaru;
        baris.Satuan = satuanBaru;
        baris.HargaManual = false;
        baris.Diskon = 0; baris.DiskonTeks = null;
        try { HitungHargaBaris(baris); }
        catch
        {
            (baris.Satuan, baris.Isi, baris.HargaManual, baris.Harga) = lama;
            throw;
        }
    }

    /// <summary>Satuan berikutnya untuk tombol F9 (berputar KLG -> CRT -> DZ -> KLG).</summary>
    public static string SatuanBerikutnya(NotaItem baris)
    {
        var daftar = baris.Barang.SatuanJual;
        var idx = daftar.ToList().FindIndex(s => s.Satuan == baris.Satuan);
        return daftar[(idx + 1) % daftar.Count].Satuan;
    }

    /// <summary>F4: diskon baris. Teks boleh "5000" (rupiah), "10%", atau bertingkat "3%+1%".</summary>
    public void BeriDiskon(NotaItem baris, string teks)
    {
        var rp = Diskon.Hitung(baris.Bruto, teks);
        if (rp < 0 || rp > baris.Bruto) throw new AturanBisnisException("Diskon melebihi harga barang");
        baris.Diskon = rp;
        baris.DiskonTeks = rp == 0 ? null : teks.Trim();
    }

    /// <summary>Harga diketik manual (faktur grosir / nego). Harga otomatis tidak dipakai lagi untuk baris ini.</summary>
    public void UbahHarga(NotaItem baris, decimal harga)
    {
        if (harga < 0) throw new AturanBisnisException("Harga tidak boleh minus");
        baris.Harga = harga;
        baris.HargaManual = true;
        HitungHargaBaris(baris);
    }

    public void Hapus(NotaItem baris) => _items.Remove(baris);

    /// <summary>Pilih pelanggan -> level harga berubah -> semua harga dihitung ulang.</summary>
    public void PilihPelanggan(Guid? pelangganId, string levelKode, string nama = "Umum")
    {
        var levelLama = LevelKode;
        LevelKode = levelKode;
        try
        {
            foreach (var b in _items) HitungHargaBaris(b);
        }
        catch
        {
            LevelKode = levelLama;
            foreach (var b in _items) HitungHargaBaris(b);
            throw;
        }
        PelangganId = pelangganId;
        PelangganNama = nama;
    }

    private void HitungHargaBaris(NotaItem baris)
    {
        if (!baris.HargaManual)
            baris.Harga = PenentuHarga.Tentukan(baris.Barang, baris.Satuan, LevelKode, CabangId, baris.Qty)
                ?? throw new AturanBisnisException($"{baris.Barang.Nama} ({baris.Satuan}) belum punya harga jual");
        // diskon persen ikut harga & qty baru; diskon rupiah tetap (maksimal sebesar harga baris)
        if (baris.DiskonTeks is { } t && t.Contains('%')) baris.Diskon = Diskon.Hitung(baris.Bruto, t);
        else baris.Diskon = Math.Min(baris.Diskon, baris.Bruto);
    }

    // ----------------------------------------------------------- simpan / pulihkan (tunda nota)

    public List<ItemTunda> Snapshot() =>
        _items.Select(i => new ItemTunda(i.Barang.Id, i.Satuan, i.Qty, i.Harga, i.Diskon, i.DiskonTeks, i.HargaManual)).ToList();

    /// <summary>Isi nota dari data tunda. Barang yang sudah tidak ada dilewati (dikembalikan namanya).</summary>
    public List<string> Pulihkan(IEnumerable<ItemTunda> isi, Func<Guid, Barang?> cariBarang)
    {
        var gagal = new List<string>();
        foreach (var t in isi)
        {
            var b = cariBarang(t.BarangId);
            if (b is null) { gagal.Add(t.BarangId.ToString()); continue; }
            try
            {
                var baris = new NotaItem { Barang = b, Satuan = t.Satuan, Isi = b.IsiDari(t.Satuan), Qty = t.Qty };
                if (t.HargaManual) { baris.Harga = t.Harga; baris.HargaManual = true; }
                else HitungHargaBaris(baris);                // harga terbaru
                baris.Diskon = Math.Min(t.Diskon, baris.Bruto);
                baris.DiskonTeks = t.DiskonTeks;
                _items.Add(baris);
            }
            catch (AturanBisnisException) { gagal.Add(b.Nama); }
        }
        return gagal;
    }

    // ----------------------------------------------------------- total

    public decimal Subtotal => _items.Sum(i => i.Jumlah);

    /// <summary>
    /// Hitung PPN, DPP dan total.
    ///  - Kasir (harga termasuk PPN): total = harga di rak; PPN "diambil dari dalam" (total x 11/111).
    ///  - Faktur grosir (harga belum PPN): total = subtotal - diskon nota + 11%.
    /// Hanya barang yang KenaPpn yang dihitung PPN-nya.
    /// </summary>
    public RingkasanNota Hitung()
    {
        var subtotal = Subtotal;
        var diskonNota = DiskonNotaPersen is { } persen ? Format.BulatRupiah(subtotal * persen / 100) : DiskonNota;
        if (diskonNota < 0 || diskonNota > subtotal) throw new AturanBisnisException("Diskon nota tidak valid");

        var setelahDiskon = subtotal - diskonNota;
        decimal pembulatan = 0;
        if (HargaTermasukPpn && PembulatanKe > 0)
        {
            pembulatan = setelahDiskon - Math.Floor(setelahDiskon / PembulatanKe) * PembulatanKe;
            setelahDiskon -= pembulatan;
        }
        var faktor = subtotal == 0 ? 0 : setelahDiskon / subtotal;
        var dasarPpn = _items.Where(i => i.Barang.KenaPpn).Sum(i => i.Jumlah) * faktor;

        decimal ppn, total;
        if (PpnPersen <= 0) { ppn = 0; total = setelahDiskon; }
        else if (HargaTermasukPpn)
        {
            ppn = Format.BulatRupiah(dasarPpn * PpnPersen / (100 + PpnPersen));
            total = setelahDiskon;
        }
        else
        {
            ppn = Format.BulatRupiah(dasarPpn * PpnPersen / 100);
            total = setelahDiskon + ppn;
        }
        return new RingkasanNota(subtotal, diskonNota + pembulatan, total - ppn, ppn, total, _items.Count)
        {
            Pembulatan = pembulatan,
            TotalDiskonBaris = _items.Sum(i => i.Diskon),
            TotalQty = _items.Sum(i => i.Qty),
        };
    }
}

/// <summary>Hasil hitung nota. DiskonNota sudah termasuk pembulatan.</summary>
public sealed record RingkasanNota(decimal Subtotal, decimal DiskonNota, decimal Dpp, decimal Ppn, decimal Total, int JumlahBaris)
{
    public decimal Pembulatan { get; init; }
    public decimal TotalDiskonBaris { get; init; }
    public decimal TotalQty { get; init; }
}

/// <summary>Isi satu baris nota yang ditunda (disimpan sebagai JSON di pos.nota_tunda).</summary>
public sealed record ItemTunda(Guid BarangId, string Satuan, decimal Qty, decimal Harga, decimal Diskon, string? DiskonTeks, bool HargaManual);

/// <summary>Satu cara bayar. Satu nota boleh beberapa (mis. tunai + QRIS).</summary>
public sealed record Pembayaran(string Metode, decimal Jumlah, string? Referensi = null)
{
    public static readonly string[] MetodeValid = ["TUNAI", "DEBIT", "KREDIT", "QRIS", "TRANSFER", "VOUCHER"];

    public static string NamaMetode(string m) => m switch
    {
        "TUNAI" => "Tunai", "DEBIT" => "Kartu Debit", "KREDIT" => "Kartu Kredit",
        "QRIS" => "QRIS", "TRANSFER" => "Transfer", "VOUCHER" => "Voucher", _ => m,
    };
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
        if (list.Any(b => b.Jumlah <= 0)) throw new AturanBisnisException("Jumlah bayar harus lebih dari 0");
        if (nonTunai > total) throw new AturanBisnisException("Pembayaran non-tunai melebihi total");
        var kurang = total - nonTunai - tunai;
        if (kurang > 0) throw new AturanBisnisException($"Pembayaran kurang {Format.Rupiah(kurang)}");
        return -kurang;
    }

    /// <summary>Penjualan kredit (piutang): uang muka boleh kurang dari total, tidak ada kembalian.</summary>
    public static decimal SisaPiutang(decimal total, IEnumerable<Pembayaran> uangMuka)
    {
        var dp = uangMuka.Sum(b => b.Jumlah);
        if (dp >= total) throw new AturanBisnisException("Uang muka sudah menutup total. Pilih bayar tunai.");
        return total - dp;
    }

    /// <summary>Sisa yang belum dibayar (untuk layar bayar campur). 0 jika sudah cukup.</summary>
    public static decimal Sisa(decimal total, IEnumerable<Pembayaran> bayar) => Math.Max(0, total - bayar.Sum(b => b.Jumlah));
}
