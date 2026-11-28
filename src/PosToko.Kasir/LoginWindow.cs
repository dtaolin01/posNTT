using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Kasir.ViewModels;
using PosToko.Ui;

namespace PosToko.Kasir;

/// <summary>Layar "Login &amp; Buka Shift" (mockup Kasir-Login). Jika shift terminal ini masih terbuka, kasirnya bisa melanjutkan.</summary>
public sealed class LoginWindow : Window
{
    private readonly KonteksKasir _k;
    private readonly ComboBox _user = Rakit.Combo(null, double.NaN);
    private readonly PasswordBox _pin = Rakit.Pin();
    private readonly ComboBox _shift = Rakit.Combo();
    private readonly TextBox _modal = Rakit.Kotak("0", angka: true);
    private readonly TextBlock _status = Rakit.Teks("", 13);
    private readonly TextBlock _infoShift = Rakit.Teks("", 13, true, Tema.Merah);
    private readonly Button _tombol;
    private readonly StackPanel _lampu = new();
    private (Guid Id, Guid PenggunaId, string NamaShift) _shiftBuka;

    public SesiKasir? Sesi { get; private set; }

    public LoginWindow(KonteksKasir k)
    {
        _k = k;
        Title = "Kasir — Login & Buka Shift";
        WindowState = WindowState.Maximized;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14;

        _shift.ItemsSource = k.DaftarShift;
        _shift.SelectedIndex = DateTime.Now.Hour >= 15 && k.DaftarShift.Count > 1 ? 1 : 0;
        _user.DisplayMemberPath = nameof(Pilihan.Nama);
        _user.FontSize = 16; _user.Height = 36;
        _modal.FontSize = 18; _modal.Height = 38;
        _tombol = Rakit.Tombol("Buka Shift & Mulai Jualan", null, utama: true);
        _tombol.Height = 46; _tombol.FontSize = 16; _tombol.Margin = new Thickness(0, 16, 0, 0);
        _tombol.HorizontalAlignment = HorizontalAlignment.Stretch;
        _tombol.Click += async (_, _) => await MasukAsync();

        // kiri: identitas & lampu status
        var kiri = new StackPanel();
        kiri.Children.Add(Rakit.Label("Aplikasi Kasir"));
        kiri.Children.Add(Rakit.Judul(k.Kop.NamaToko, 26));
        kiri.Children.Add(Rakit.Teks($"Cabang {k.Toko.NamaCabang} · Terminal {k.Toko.TerminalKode}", 15, warna: Tema.Redup));
        kiri.Children.Add(new Border { Height = 16 });
        kiri.Children.Add(_lampu);
        var kartuKiri = Rakit.Kartu(kiri, 24);
        kartuKiri.Width = 380; kartuKiri.Margin = new Thickness(0, 0, 20, 0); kartuKiri.VerticalAlignment = VerticalAlignment.Top;

        // kanan: form buka shift
        var kanan = new StackPanel();
        kanan.Children.Add(Rakit.Judul("Buka Shift", 22));
        kanan.Children.Add(Rakit.Teks("Masuk dengan user kasir, lalu hitung uang modal di laci.", warna: Tema.Redup));
        kanan.Children.Add(_infoShift);
        kanan.Children.Add(Rakit.Label("User")); kanan.Children.Add(_user);
        kanan.Children.Add(Rakit.Label("PIN")); kanan.Children.Add(_pin);
        kanan.Children.Add(Rakit.Label("Shift")); kanan.Children.Add(_shift);
        kanan.Children.Add(Rakit.Label("Modal awal di laci (Rp)")); kanan.Children.Add(_modal);
        kanan.Children.Add(_tombol);
        kanan.Children.Add(new Border { Height = 8 });
        kanan.Children.Add(_status);
        kanan.Children.Add(Rakit.Teks("Lupa PIN? Hubungi Admin Cabang.", 12, warna: Tema.Redup));
        var kartuKanan = Rakit.Kartu(kanan, 24);
        kartuKanan.Width = 420;

        var tengah = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        tengah.Children.Add(kartuKiri);
        tengah.Children.Add(kartuKanan);

        var atas = new Border { Background = Tema.Navy, Padding = new Thickness(14, 8, 14, 8) };
        atas.Child = new TextBlock { Text = $"KASIR   {k.Kop.NamaToko} · Cabang {k.Toko.NamaCabang} · Terminal {k.Toko.TerminalKode}   ·   Belum login",
                                     Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        var d = new DockPanel();
        DockPanel.SetDock(atas, Dock.Top);
        d.Children.Add(atas);
        d.Children.Add(tengah);
        Content = d;

        _pin.KeyDown += (_, e) => { if (e.Key == Key.Enter) { _modal.Focus(); e.Handled = true; } };
        _modal.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await MasukAsync(); } };
        Loaded += async (_, _) => await MuatAsync();
    }

    private void Lampu(string nama, bool ok, string keterangan)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        sp.Children.Add(new TextBlock { Text = "●", Foreground = ok ? Tema.Hijau : Tema.Merah, FontSize = 16, Margin = new Thickness(0, 0, 8, 0) });
        sp.Children.Add(new TextBlock { Text = nama, Width = 140, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = keterangan, Foreground = ok ? Tema.Hijau : Tema.Merah, VerticalAlignment = VerticalAlignment.Center });
        _lampu.Children.Add(sp);
    }

    private async Task MuatAsync()
    {
        _lampu.Children.Clear();
        var server = await _k.Db.CekAsync();
        Lampu("Server toko", server, server ? "terhubung" : "TIDAK terhubung");
        var printer = false;
        try { printer = new LocalPrintServer().GetPrintQueues().Any(q => q.FullName == _k.Printer.NamaPrinterStruk); } catch { }
        Lampu("Printer struk", printer, printer ? "siap" : $"'{_k.Printer.NamaPrinterStruk}' tidak ditemukan");
        Lampu("Laci uang", printer && _k.Printer.BukaLaci, _k.Printer.BukaLaci ? "lewat printer struk" : "tidak dipakai");
        Lampu("Scanner barcode", true, "mode keyboard");
        if (!server) { _status.Pesan("Server toko tidak terhubung. Periksa komputer belakang & kabel LAN.", true); return; }

        await Rakit.AmanAsync(async () =>
        {
            var users = await new PenggunaRepository(_k.Db).DaftarLoginAsync(_k.Toko.CabangId, Izin.KasirJual);
            _user.ItemsSource = users;
            _shiftBuka = await new ShiftRepository(_k.Db, _k.Toko).ShiftBukaAsync();
            if (_shiftBuka.Id != Guid.Empty)
            {
                var u = users.FirstOrDefault(x => x.Id == _shiftBuka.PenggunaId);
                _infoShift.Text = $"Shift \"{_shiftBuka.NamaShift}\" milik {u?.Nama ?? "?"} belum ditutup. Masukkan PIN {u?.Nama} untuk melanjutkan, " +
                                  "lalu tutup shift (F11) sebelum kasir lain mulai.";
                _user.SelectedItem = u;
                _user.IsEnabled = false; _shift.IsEnabled = false; _modal.IsEnabled = false;
                _tombol.Content = "Lanjutkan Shift";
            }
            else _user.SelectedIndex = users.Count > 0 ? 0 : -1;
            _pin.Focus();
        }, _status);
    }

    private async Task MasukAsync()
    {
        if (_user.SelectedItem is not Pilihan u) { _status.Pesan("Pilih user", true); return; }
        await Rakit.AmanAsync(async () =>
        {
            var kasir = await new PenggunaRepository(_k.Db).LoginAsync(u.Kode, _pin.Password, _k.Toko.CabangId);
            if (!kasir.BolehDenganSpv(Izin.KasirJual)) throw new AturanBisnisException("User ini tidak punya izin jual di kasir");
            var repo = new ShiftRepository(_k.Db, _k.Toko);
            if (_shiftBuka.Id != Guid.Empty)
            {
                if (_shiftBuka.PenggunaId != kasir.Id) throw new AturanBisnisException("Hanya kasir pemilik shift yang bisa melanjutkan");
                Sesi = new SesiKasir(kasir, _shiftBuka.Id, _shiftBuka.NamaShift);
            }
            else
            {
                var namaShift = (_shift.SelectedItem as string ?? "Shift").Split('·')[0].Trim();
                var modal = Angka.TryParse(_modal.Text, out var m) ? m : 0;
                var id = await repo.BukaAsync(kasir.Id, namaShift, modal);
                Sesi = new SesiKasir(kasir, id, namaShift);
            }
            DialogResult = true;
        }, _status);
        _pin.Clear();
    }
}

/// <summary>Cek izin: YA = langsung, SPV = minta PIN supervisor, TIDAK = ditolak.</summary>
public static class Izinkan
{
    /// <returns>(boleh, id supervisor bila pakai PIN SPV)</returns>
    public static async Task<(bool Boleh, Guid? SpvId)> CekAsync(Window pemilik, KonteksKasir k, Pengguna kasir, string izin, string tindakan)
    {
        var mode = kasir.Mode(izin);
        if (mode == ModeIzin.Ya) return (true, null);
        if (mode == ModeIzin.Tidak)
        {
            Dialog.Error(pemilik, $"{kasir.Nama} tidak punya izin untuk {tindakan}.");
            return (false, null);
        }
        while (true)
        {
            var pin = Dialog.Pin(pemilik, "Izin Supervisor", $"{tindakan} butuh persetujuan supervisor.\nMinta Admin / Owner memasukkan PIN-nya.");
            if (pin is null) return (false, null);
            try
            {
                var spv = await new PenggunaRepository(k.Db).VerifikasiSpvAsync(pin, izin, k.Toko.CabangId);
                return (true, spv.Id);
            }
            catch (AturanBisnisException ex) { Dialog.Error(pemilik, ex.Message); }
        }
    }
}
