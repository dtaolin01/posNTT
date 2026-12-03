using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Npgsql;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Printing;
using PosToko.Ui;

namespace PosToko.Kasir.ViewModels;

/// <summary>Satu baris di tabel layar kasir (pembungkus NotaItem untuk tampilan).</summary>
public sealed class BarisNotaVm(int no, NotaItem item)
{
    public int No { get; } = no;
    public NotaItem Item { get; } = item;
    public string Nama => Item.Barang.Nama;
    public string Satuan => Item.Satuan + " ▾";
    public string Qty => Format.Angka(Item.Qty);
    public string Harga => Format.Angka(Item.Harga) + (Item.HargaManual ? " *" : "");
    public string Diskon => Item.Diskon > 0 ? (Item.DiskonTeks is { } t && t.Contains('%') ? t : Format.Angka(Item.Diskon)) : "—";
    public string Jumlah => Format.Angka(Item.Jumlah);
}

/// <summary>Siapa yang login &amp; shift yang sedang berjalan.</summary>
public sealed record SesiKasir(Pengguna Kasir, Guid ShiftId, string NamaShift);

/// <summary>
/// Otak layar penjualan. Semua tombol F di MainWindow memanggil method di sini.
/// Barang dimuat sekali ke memori supaya scan instan walaupun barang ribuan; perubahan harga dari Pusat
/// diterima lewat LISTEN harga_berubah (dikirim database saat sinkron menurunkan harga baru).
/// </summary>
public sealed partial class PenjualanViewModel : ObservableObject
{
    private readonly KonteksKasir _k;
    private readonly SesiKasir _sesi;
    private Dictionary<string, (Barang Barang, string Satuan)> _perBarcode = new();
    private Dictionary<string, Barang> _perKode = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Guid, Barang> _perId = new();
    private Nota _nota;
    private CancellationTokenSource? _dengar;

    public ObservableCollection<BarisNotaVm> Baris { get; } = new();
    public IReadOnlyCollection<Barang> SemuaBarang => _perId.Values;
    public SesiKasir Sesi => _sesi;
    public KonteksKasir Konteks => _k;
    public Nota Nota => _nota;
    public Guid? NotaTerakhirId { get; private set; }

    [ObservableProperty] private string _input = "";
    [ObservableProperty] private BarisNotaVm? _dipilih;
    [ObservableProperty] private string _pesan = "Siap. Scan barcode atau ketik kode barang.";
    [ObservableProperty] private bool _pesanError;
    [ObservableProperty] private string _barangTerakhir = "";
    [ObservableProperty] private string _barangTerakhirInfo = "";
    [ObservableProperty] private string _barangTerakhirHarga = "";
    [ObservableProperty] private bool _serverOk = true;
    [ObservableProperty] private bool _printerOk = true;
    [ObservableProperty] private string _jam = "";

    public string Judul => $"KASIR   {_k.Kop.NamaToko} · Cabang {_k.Toko.NamaCabang} · Terminal {_k.Toko.TerminalKode}";
    public string InfoKasir => $"Kasir: {_sesi.Kasir.Nama} · {_sesi.NamaShift}";
    public string Pelanggan => $"{_nota.PelangganNama} · Harga {NamaLevel(_nota.LevelKode)}";

    public string TotalTeks => Format.Rupiah(_nota.Hitung().Total);
    public string SubtotalTeks => Format.Rupiah(_nota.Items.Sum(i => i.Bruto));
    public string DiskonTeks => Format.Rupiah(_nota.Items.Sum(i => i.Diskon) + _nota.Hitung().DiskonNota);
    public string PpnTeks => Format.Rupiah(_nota.Hitung().Ppn);
    public string JumlahBarisTeks => $"{_nota.Items.Count} baris · " + (_k.PpnPersen > 0 ? "harga termasuk PPN" : "non-PKP");

    public PenjualanViewModel(KonteksKasir k, SesiKasir sesi)
    {
        _k = k; _sesi = sesi;
        _nota = NotaKosong();
    }

    private Nota NotaKosong() => new(_k.Toko.CabangId, PenentuHarga.LevelEcer, true, _k.PpnPersen) { PembulatanKe = _k.PembulatanKe };

    public static string NamaLevel(string kode) => kode switch { "ECER" => "Eceran", "GROSIR_A" => "Grosir A", "GROSIR_B" => "Grosir B", _ => kode };

    public async Task MuatBarangAsync()
    {
        var semua = await new BarangRepository(_k.Db).MuatSemuaAsync(_k.Toko.CabangId);
        _perId = semua.ToDictionary(b => b.Id);
        SusunIndeks();
        Info($"{semua.Count} barang dimuat. Siap jualan.");
    }

    private void SusunIndeks()
    {
        _perKode = _perId.Values.ToDictionary(b => b.Kode, StringComparer.OrdinalIgnoreCase);
        _perBarcode = new();
        foreach (var b in _perId.Values)
            foreach (var s in b.Satuan.Where(s => !string.IsNullOrEmpty(s.Barcode)))
                _perBarcode[s.Barcode!] = (b, s.Satuan);
    }

    public Barang? CariId(Guid id) => _perId.GetValueOrDefault(id);

    /// <summary>Dengarkan notifikasi harga_berubah dari database (harga baru dari Pusat langsung terpakai).</summary>
    public void MulaiDengarHarga()
    {
        _dengar = new CancellationTokenSource();
        var ct = _dengar.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var c = await _k.Db.Sumber.OpenConnectionAsync(ct);
                    c.Notification += (_, e) =>
                    {
                        if (Guid.TryParse(e.Payload, out var id))
                            Application.Current?.Dispatcher.InvokeAsync(async () => await MuatUlangBarangAsync(id));
                    };
                    await using (var cmd = new NpgsqlCommand("LISTEN harga_berubah", c)) await cmd.ExecuteNonQueryAsync(ct);
                    Application.Current?.Dispatcher.Invoke(() => ServerOk = true);
                    while (!ct.IsCancellationRequested) await c.WaitAsync(TimeSpan.FromSeconds(30), ct);
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    Application.Current?.Dispatcher.Invoke(() => ServerOk = false);
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ContinueWith(_ => { });
                }
            }
        }, ct);
    }

    public void BerhentiDengar() => _dengar?.Cancel();

    private async Task MuatUlangBarangAsync(Guid id)
    {
        try
        {
            var b = await new BarangRepository(_k.Db).MuatSatuAsync(id, _k.Toko.CabangId);
            if (b is null || !b.Aktif) _perId.Remove(id); else _perId[id] = b;
            SusunIndeks();
        }
        catch { /* dicoba lagi saat notifikasi berikutnya */ }
    }

    // ------------------------------------------------------------------ aksi kasir

    /// <summary>Enter di kolom scan. Format "3*kode" = jumlah 3. Kosong = tidak apa-apa.</summary>
    public async Task ScanAsync()
    {
        var teks = Input.Trim();
        if (teks.Length == 0) return;
        try
        {
            decimal qty = 1;
            var bintang = teks.IndexOf('*');
            if (bintang > 0)
            {
                qty = Angka.Parse(teks[..bintang]);
                teks = teks[(bintang + 1)..].Trim();
            }
            if (_perBarcode.TryGetValue(teks, out var hasil)) await TambahAsync(hasil.Barang, hasil.Satuan, qty);
            else if (_perKode.TryGetValue(teks, out var b)) await TambahAsync(b, b.SatuanDasar, qty);
            else throw new AturanBisnisException($"'{teks}' tidak ditemukan. Tekan F2 untuk cari nama barang.");
            Input = "";
        }
        catch (AturanBisnisException ex) { Error(ex.Message); }
    }

    public async Task TambahAsync(Barang b, string satuan, decimal qty)
    {
        var item = _nota.Tambah(b, satuan, qty);
        Segarkan(item);
        BarangTerakhir = b.Nama;
        BarangTerakhirHarga = string.Join("   ", b.SatuanJual.Select(s =>
            $"{s.Satuan} {Format.Angka(PenentuHarga.Tentukan(b, s.Satuan, _nota.LevelKode, _k.Toko.CabangId, 1) ?? 0)}"));
        var info = $"{Format.Angka(item.Qty)} {item.Satuan}" + (item.Isi > 1 ? $" = {Format.Angka(item.QtyDasar)} {b.SatuanDasar}" : "");
        try
        {
            var stok = (await new BarangRepository(_k.Db).StokAsync(_k.Toko.GudangId, [b.Id])).GetValueOrDefault(b.Id);
            var dipakai = _nota.Items.Where(i => i.Barang.Id == b.Id).Sum(i => i.QtyDasar);
            var sisa = stok - dipakai;
            info += $" · stok sisa {KonversiSatuan.Teks(b, Math.Max(0, sisa))}";
            if (sisa < 0) { Error($"Stok {b.Nama} tidak cukup (tersedia {KonversiSatuan.Teks(b, stok)}). Nota akan ditolak saat bayar."); }
            else Info($"+ {b.Nama}");
            ServerOk = true;
        }
        catch { ServerOk = false; Info($"+ {b.Nama} (stok tidak terbaca: server?)"); }
        BarangTerakhirInfo = info;
    }

    /// <summary>F9: ganti satuan baris terpilih (KLG -> CRT -> DZ).</summary>
    public void GantiSatuan() => Jalankan(() =>
    {
        var b = Dipilih ?? Baris.LastOrDefault() ?? throw new AturanBisnisException("Belum ada barang");
        _nota.GantiSatuan(b.Item, Nota.SatuanBerikutnya(b.Item));
        Segarkan(b.Item);
    });

    /// <summary>F3: ketik angka di kolom scan lalu tekan F3 untuk mengubah qty baris terpilih.</summary>
    public void UbahQty(string? teks = null) => Jalankan(() =>
    {
        var b = Dipilih ?? Baris.LastOrDefault() ?? throw new AturanBisnisException("Belum ada barang");
        if (!Angka.TryParse(teks ?? Input, out var qty)) throw new AturanBisnisException("Ketik jumlah dulu di kolom scan, lalu tekan F3");
        _nota.UbahQty(b.Item, qty);
        Input = "";
        Segarkan(qty > 0 ? b.Item : null);
    });

    public BarisNotaVm? BarisAktif => Dipilih ?? Baris.LastOrDefault();

    public void BeriDiskon(BarisNotaVm baris, string teks, Guid? spvId) => Jalankan(() =>
    {
        _nota.BeriDiskon(baris.Item, teks);
        Segarkan(baris.Item);
        _ = Catat("DISKON_ITEM", baris.Nama + " " + teks, spvId);
    });

    /// <summary>Diskon untuk seluruh nota (dari layar bayar): "10000", "5%", "3%+1%". Kosong / 0 = tanpa diskon.</summary>
    public decimal DiskonNota => _nota.DiskonNota;

    public void BeriDiskonNota(string teks, Guid? spvId) => Jalankan(() =>
    {
        teks = (teks ?? "").Replace(" ", "");
        var subtotal = _nota.Hitung().Subtotal;
        var rp = Diskon.Hitung(subtotal, teks);
        if (rp < 0 || rp > subtotal) throw new AturanBisnisException("Diskon melebihi total belanja");
        _nota.DiskonNotaPersen = null;
        _nota.DiskonNota = rp;
        Segarkan(Dipilih?.Item);
        Info(rp > 0 ? $"Diskon nota {Format.Rupiah(rp)}" : "Diskon nota dihapus");
        _ = Catat("DISKON_NOTA", teks, spvId);
    });

    public void HapusBaris(BarisNotaVm baris, Guid? spvId) => Jalankan(() =>
    {
        _nota.Hapus(baris.Item);
        Segarkan(null);
        _ = Catat("HAPUS_ITEM", $"{baris.Nama} {baris.Qty} {baris.Item.Satuan}", spvId);
    });

    public void PilihPelanggan(BarisPelanggan? p) => Jalankan(() =>
    {
        if (p is null) _nota.PilihPelanggan(null, PenentuHarga.LevelEcer, "Umum");
        else _nota.PilihPelanggan(p.Id, p.LevelKode, p.Nama);
        Segarkan(Dipilih?.Item);
        OnPropertyChanged(nameof(Pelanggan));
        Info(p is null ? "Pelanggan: Umum (harga eceran)" : $"Pelanggan {p.Nama} — harga {NamaLevel(p.LevelKode)}");
    });

    // ------------------------------------------------------------------ tunda / panggil
    public async Task TundaAsync(string? label)
    {
        try
        {
            await new TundaRepository(_k.Db, _k.Toko).SimpanAsync(_nota, label, _sesi.Kasir.Id);
            NotaBaru();
            Info("Nota ditunda. Tekan F6 untuk memanggil kembali.");
        }
        catch (AturanBisnisException ex) { Error(ex.Message); }
    }

    public async Task PanggilAsync(TundaRepository.BarisTunda t)
    {
        try
        {
            if (_nota.Items.Count > 0) throw new AturanBisnisException("Selesaikan / tunda dulu nota yang sedang berjalan");
            var (info, isi) = await new TundaRepository(_k.Db, _k.Toko).PanggilAsync(t.Id);
            _nota = NotaKosong();
            if (info.PelangganId is { } pid) _nota.PilihPelanggan(pid, info.LevelKode, info.Pelanggan);
            var gagal = _nota.Pulihkan(isi, CariId);
            Segarkan(null);
            OnPropertyChanged(nameof(Pelanggan));
            if (gagal.Count > 0) Error($"{gagal.Count} barang tidak bisa dipulihkan (sudah tidak dijual / tanpa harga)");
            else Info($"Nota tunda {info.Label ?? info.Jam} dipanggil kembali");
        }
        catch (AturanBisnisException ex) { Error(ex.Message); }
    }

    // ------------------------------------------------------------------ bayar
    /// <summary>F12 -> layar bayar memanggil ini. Mengembalikan nomor nota jika tersimpan.</summary>
    public async Task<string?> SelesaikanAsync(IReadOnlyList<Pembayaran> bayar, string caraBayar, bool cetak, bool bukaLaci)
    {
        try
        {
            var (id, no) = await new PenjualanRepository(_k.Db, _k.Toko).SimpanAsync(_nota, bayar,
                new InfoSimpanNota("POS", caraBayar, _sesi.Kasir.Id, _sesi.ShiftId));
            NotaTerakhirId = id;
            var adaTunai = bayar.Any(b => b.Metode == "TUNAI");
            NotaBaru();
            var dok = await new PenjualanRepository(_k.Db, _k.Toko).AmbilAsync(id);
            var pesan = $"Nota {no} tersimpan." + (dok!.Kembalian > 0 ? $" Kembalian {Format.Rupiah(dok.Kembalian)}" : "")
                        + (dok.SisaPiutang > 0 ? $" Piutang {Format.Rupiah(dok.SisaPiutang)}" : "");
            if (cetak || (bukaLaci && adaTunai))
            {
                var gagal = CetakStruk(dok, cetak, bukaLaci && adaTunai, salinan: false);
                if (gagal is not null) { Error($"{pesan} TAPI struk gagal dicetak: {gagal}"); return no; }
                if (cetak) await new PenjualanRepository(_k.Db, _k.Toko).CatatCetakAsync(id);
            }
            Info(pesan);
            return no;
        }
        catch (AturanBisnisException ex) { Error(ex.Message); return null; }
    }

    /// <summary>Kirim struk ke printer thermal. null = berhasil, selain itu pesan error.</summary>
    public string? CetakStruk(DokumenJual dok, bool cetak, bool laci, bool salinan)
    {
        if (string.IsNullOrEmpty(_k.Printer.NamaPrinterStruk)) return "printer struk belum diatur di appsettings.json";
        try
        {
            if (!OperatingSystem.IsWindows()) return "bukan Windows";
            if (cetak) RawPrinter.Kirim(_k.Printer.NamaPrinterStruk, StrukKasir.Buat(_k.Kop, dok, _k.Printer.Kertas80mm, laci, salinan), "Struk " + dok.No);
            else if (laci) RawPrinter.Kirim(_k.Printer.NamaPrinterStruk, new EscPos(48).BukaLaci().Hasil(), "Buka laci");
            PrinterOk = true;
            return null;
        }
        catch (Exception ex) { PrinterOk = false; return ex.Message; }
    }

    public async Task CetakUlangAsync(Guid id)
    {
        var repo = new PenjualanRepository(_k.Db, _k.Toko);
        var dok = await repo.AmbilAsync(id) ?? throw new AturanBisnisException("Nota tidak ditemukan");
        var gagal = CetakStruk(dok, true, false, salinan: true);
        if (gagal is not null) throw new AturanBisnisException("Gagal cetak: " + gagal);
        await repo.CatatCetakAsync(id);
        await Catat("CETAK_ULANG", dok.No, null);
        Info($"Struk {dok.No} dicetak ulang");
    }

    public decimal Total => _nota.Hitung().Total;

    public void NotaBaru()
    {
        _nota = NotaKosong();
        Segarkan(null);
        BarangTerakhir = ""; BarangTerakhirInfo = ""; BarangTerakhirHarga = "";
        OnPropertyChanged(nameof(Pelanggan));
    }

    private Task Catat(string aksi, string? refNo, Guid? spvId) =>
        new LogRepository(_k.Db).CatatAsync(_sesi.Kasir.Id, spvId, _k.Toko.CabangKode, aksi, refNo).ContinueWith(_ => { });

    // ------------------------------------------------------------------ bantuan
    private void Segarkan(NotaItem? pilih)
    {
        Baris.Clear();
        var no = 0;
        foreach (var i in _nota.Items) Baris.Add(new BarisNotaVm(++no, i));
        Dipilih = pilih is null ? null : Baris.FirstOrDefault(b => b.Item == pilih);
        foreach (var p in new[] { nameof(TotalTeks), nameof(SubtotalTeks), nameof(PpnTeks), nameof(DiskonTeks), nameof(JumlahBarisTeks) })
            OnPropertyChanged(p);
    }

    private void Jalankan(Action aksi)
    {
        try { aksi(); PesanError = false; }
        catch (AturanBisnisException ex) { Error(ex.Message); }
    }

    public void Info(string s) { Pesan = s; PesanError = false; }
    public void Error(string s) { Pesan = s; PesanError = true; System.Media.SystemSounds.Exclamation.Play(); }
}

/// <summary>Semua yang dibutuhkan layar kasir: database, toko, kop, printer, pengaturan.</summary>
public sealed class KonteksKasir
{
    public required Db Db { get; init; }
    public required KonteksToko Toko { get; init; }
    public required KopToko Kop { get; init; }
    public required PengaturanPrinter Printer { get; init; }
    public decimal PpnPersen { get; init; } = 11;
    public decimal PembulatanKe { get; init; }
    public List<string> DaftarShift { get; init; } = ["Shift 1 · 07.00 – 15.00", "Shift 2 · 15.00 – 22.00"];
}
