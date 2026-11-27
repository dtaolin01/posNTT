using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Printing;

namespace PosToko.Kasir.ViewModels;

/// <summary>Satu baris di tabel layar kasir (pembungkus NotaItem untuk tampilan).</summary>
public sealed class BarisNotaVm(int no, NotaItem item)
{
    public int No { get; } = no;
    public NotaItem Item { get; } = item;
    public string Nama => Item.Barang.Nama;
    public string Satuan => Item.Satuan;
    public string Qty => Format.Angka(Item.Qty);
    public string Harga => Format.Angka(Item.Harga);
    public string Diskon => Item.Diskon > 0 ? Format.Angka(Item.Diskon) : "—";
    public string Jumlah => Format.Angka(Item.Jumlah);
}

/// <summary>
/// Otak layar penjualan. Semua tombol F di MainWindow memanggil method di sini.
/// Barang dimuat sekali ke memori (_barang, _perBarcode) supaya scan instan walaupun barang ribuan.
/// </summary>
public sealed partial class PenjualanViewModel : ObservableObject
{
    private readonly BarangRepository _repoBarang;
    private readonly PenjualanRepository _repoJual;
    private readonly KonteksToko _toko;
    private readonly SesiKasir _sesi;
    private readonly KopToko _kop;
    private readonly PengaturanPrinter _printer;

    private Dictionary<string, (Barang Barang, string Satuan)> _perBarcode = new();
    private Dictionary<string, Barang> _perKode = new(StringComparer.OrdinalIgnoreCase);
    private Nota _nota;

    public ObservableCollection<BarisNotaVm> Baris { get; } = new();

    [ObservableProperty] private string _input = "";
    [ObservableProperty] private BarisNotaVm? _dipilih;
    [ObservableProperty] private string _pesan = "Siap. Scan barcode atau ketik kode barang.";
    [ObservableProperty] private bool _pesanError;
    [ObservableProperty] private string _barangTerakhir = "";
    [ObservableProperty] private string _barangTerakhirInfo = "";

    public string Judul => $"KASIR   [{_toko.CabangKode}] Terminal {_toko.TerminalKode}   Kasir: {_sesi.NamaKasir}";
    public string Pelanggan => "Umum · Harga Eceran";

    public string TotalTeks => Format.Rupiah(_nota.Hitung().Total);
    public string SubtotalTeks => Format.Rupiah(_nota.Hitung().Subtotal);
    public string PpnTeks => Format.Rupiah(_nota.Hitung().Ppn);
    public string JumlahBarisTeks => $"{_nota.Items.Count} baris · harga termasuk PPN";

    public PenjualanViewModel(BarangRepository repoBarang, PenjualanRepository repoJual, KonteksToko toko,
                              SesiKasir sesi, KopToko kop, PengaturanPrinter printer)
    {
        _repoBarang = repoBarang; _repoJual = repoJual; _toko = toko; _sesi = sesi; _kop = kop; _printer = printer;
        _nota = new Nota(toko.CabangId);
    }

    public async Task MuatBarangAsync()
    {
        var semua = await _repoBarang.MuatSemuaAsync(_toko.CabangId);
        _perKode = semua.ToDictionary(b => b.Kode, StringComparer.OrdinalIgnoreCase);
        _perBarcode = semua.SelectMany(b => b.Satuan.Where(s => s.Barcode != null).Select(s => (s.Barcode!, b, s.Satuan)))
                           .ToDictionary(x => x.Item1, x => (x.b, x.Satuan));
        Info($"{semua.Count} barang dimuat.");
    }

    // ------------------------------------------------------------------ aksi kasir

    /// <summary>Enter di kolom scan. Format "3*kode" = jumlah 3.</summary>
    public void Scan()
    {
        var teks = Input.Trim();
        if (teks.Length == 0) return;
        var qty = 1m;
        var bintang = teks.IndexOf('*');
        if (bintang > 0 && decimal.TryParse(teks[..bintang], out var q)) { qty = q; teks = teks[(bintang + 1)..]; }

        Jalankan(() =>
        {
            if (_perBarcode.TryGetValue(teks, out var hasil))          // barcode kaleng / karton
                Tambah(hasil.Barang, hasil.Satuan, qty);
            else if (_perKode.TryGetValue(teks, out var b))            // kode barang -> satuan dasar
                Tambah(b, b.SatuanDasar, qty);
            else
                throw new AturanBisnisException($"'{teks}' tidak ditemukan. Tekan F2 untuk cari nama barang.");
            Input = "";
        });
    }

    private void Tambah(Barang b, string satuan, decimal qty)
    {
        var item = _nota.Tambah(b, satuan, qty);
        BarangTerakhir = b.Nama;
        var hargaSatuan = string.Join(" · ", b.SatuanJual.Select(s =>
            $"{s.Satuan} {Format.Angka(PenentuHarga.Tentukan(b, s.Satuan, _nota.LevelKode, _toko.CabangId, 1) ?? 0)}"));
        BarangTerakhirInfo = $"{Format.Angka(item.Qty)} {item.Satuan} (= {Format.Angka(item.QtyDasar)} {b.SatuanDasar})   {hargaSatuan}";
        Segarkan(item);
    }

    /// <summary>F9: ganti satuan baris terpilih (KLG -> CRT -> DZ).</summary>
    public void GantiSatuan() => Jalankan(() =>
    {
        var b = Dipilih ?? Baris.LastOrDefault() ?? throw new AturanBisnisException("Belum ada barang");
        _nota.GantiSatuan(b.Item, Nota.SatuanBerikutnya(b.Item));
        Segarkan(b.Item);
    });

    /// <summary>F3: ketik angka di kolom scan lalu tekan F3 untuk mengubah qty baris terpilih.</summary>
    public void UbahQty() => Jalankan(() =>
    {
        var b = Dipilih ?? Baris.LastOrDefault() ?? throw new AturanBisnisException("Belum ada barang");
        if (!decimal.TryParse(Input, out var qty)) throw new AturanBisnisException("Ketik jumlah dulu di kolom scan, lalu tekan F3");
        _nota.UbahQty(b.Item, qty);
        Input = "";
        Segarkan(qty > 0 ? b.Item : null);
    });

    /// <summary>Del: hapus baris. (Nanti: minta PIN supervisor sesuai hak akses KASIR_HAPUS_ITEM.)</summary>
    public void HapusBaris() => Jalankan(() =>
    {
        var b = Dipilih ?? throw new AturanBisnisException("Pilih baris yang mau dihapus");
        _nota.Hapus(b.Item);
        Segarkan(null);
    });

    /// <summary>F12 -> layar bayar memanggil ini setelah uang dimasukkan.</summary>
    public async Task<bool> SelesaikanAsync(IReadOnlyList<Pembayaran> bayar)
    {
        try
        {
            var kembalian = HitungBayar.Kembalian(_nota.Hitung().Total, bayar);
            var no = await _repoJual.SimpanAsync(_nota, bayar,
                new InfoSimpanNota("POS", "TUNAI", _sesi.PenggunaId, _sesi.ShiftId));
            try
            {
                if (OperatingSystem.IsWindows() && !string.IsNullOrEmpty(_printer.NamaPrinterStruk))
                    RawPrinter.Kirim(_printer.NamaPrinterStruk,
                        StrukKasir.Buat(_kop, no, DateTime.Now, _sesi.NamaKasir, "Umum", _nota, bayar,
                                        _printer.Kertas80mm, _printer.BukaLaci));
            }
            catch (Exception ex)
            {
                Error($"Nota {no} TERSIMPAN, tapi struk gagal dicetak: {ex.Message}");
                NotaBaru();
                return true;
            }
            NotaBaru();
            Info($"Nota {no} tersimpan. Kembalian {Format.Rupiah(kembalian)}");
            return true;
        }
        catch (AturanBisnisException ex) { Error(ex.Message); return false; }
    }

    public decimal Total => _nota.Hitung().Total;

    public void NotaBaru()
    {
        _nota = new Nota(_toko.CabangId);
        Segarkan(null);
        BarangTerakhir = ""; BarangTerakhirInfo = "";
    }

    // ------------------------------------------------------------------ bantuan

    private void Segarkan(NotaItem? pilih)
    {
        Baris.Clear();
        var no = 0;
        foreach (var i in _nota.Items) Baris.Add(new BarisNotaVm(++no, i));
        Dipilih = pilih is null ? null : Baris.FirstOrDefault(b => b.Item == pilih);
        OnPropertyChanged(nameof(TotalTeks));
        OnPropertyChanged(nameof(SubtotalTeks));
        OnPropertyChanged(nameof(PpnTeks));
        OnPropertyChanged(nameof(JumlahBarisTeks));
    }

    private void Jalankan(Action aksi)
    {
        try { aksi(); PesanError = false; }
        catch (AturanBisnisException ex) { Error(ex.Message); }
    }

    private void Info(string s) { Pesan = s; PesanError = false; }
    private void Error(string s) { Pesan = s; PesanError = true; System.Media.SystemSounds.Exclamation.Play(); }
}
