using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PosToko.BackOffice.Halaman;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice;

/// <summary>Login back office: user + PIN. Mode TOKO hanya user cabang ini (dan Owner).</summary>
public sealed class LoginWindow : Window
{
    public Pengguna? Pengguna { get; private set; }

    public LoginWindow(KonteksBo k)
    {
        Title = "Back Office — Login"; Width = 460; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        var user = Rakit.Combo(null, tampil: nameof(Pilihan.Nama)); user.Height = 36; user.FontSize = 15;
        var pin = Rakit.Pin();
        var status = Rakit.Teks("", 13);
        var sp = new StackPanel { Margin = new Thickness(24) };
        sp.Children.Add(Rakit.Label("Back Office · Mode " + (k.ModePusat ? "PUSAT (Surabaya)" : "TOKO")));
        sp.Children.Add(Rakit.Judul(k.ModePusat ? "Kantor Pusat" : "Cabang " + k.Toko!.NamaCabang, 22));
        if (k.PusatDiServerToko)
            sp.Children.Add(Rakit.Teks($"Masa uji: BO Pusat tersambung ke server toko {k.ServerCabang}. Master barang & harga dibuat di sini sampai VPS siap.", 12, warna: Tema.Merah));
        sp.Children.Add(Rakit.Label("User")); sp.Children.Add(user);
        sp.Children.Add(Rakit.Label("PIN")); sp.Children.Add(pin);
        var masuk = Rakit.Tombol("Masuk", null, utama: true);
        masuk.IsDefault = true; masuk.Height = 42; masuk.HorizontalAlignment = HorizontalAlignment.Stretch; masuk.Margin = new Thickness(0, 16, 0, 8);
        sp.Children.Add(masuk);
        sp.Children.Add(status);
        Content = sp;

        masuk.Click += async (_, _) =>
        {
            if (user.SelectedItem is not Pilihan u) return;
            await Rakit.AmanAsync(async () =>
            {
                var p = await new PenggunaRepository(k.Db).LoginAsync(u.Kode, pin.Password, k.Toko?.CabangId);
                if (k.ModePusat && p.CabangId is not null && p.CabangKode != "PST" && !p.Boleh(Izin.LaporanSemua))
                    throw new AturanBisnisException("BO Pusat hanya untuk Owner, user cabang PST (Kantor Pusat), atau user yang boleh melihat semua cabang");
                if (p.PeranKode == "KASIR") throw new AturanBisnisException("User kasir tidak bisa masuk Back Office");
                Pengguna = p;
                DialogResult = true;
            }, status);
            pin.Clear();
        };
        Loaded += async (_, _) => await Rakit.AmanAsync(async () =>
        {
            var daftar = (await new PenggunaRepository(k.Db).DaftarLoginAsync(k.Toko?.CabangId)).ToList();
            user.ItemsSource = daftar;
            user.SelectedIndex = daftar.Count > 0 ? 0 : -1;
            pin.Focus();
        }, status);
    }
}

/// <summary>Kerangka back office: bar atas + menu samping (sesuai mockup) + area halaman.</summary>
public sealed class MainWindow : Window
{
    private sealed record Menu(string Kelompok, string Nama, Func<KonteksBo, bool> Tampil, Func<KonteksBo, UserControl> Buat);

    private static readonly Menu[] DaftarMenu =
    [
        new("", "Beranda", _ => true, k => new BerandaHalaman(k)),
        new("MASTER", "Barang & Harga", _ => true, k => new BarangHalaman(k)),
        new("MASTER", "Pelanggan & Piutang", _ => true, k => new PelangganHalaman(k)),
        new("MASTER", "Supplier & Hutang", k => k.ModePusat, k => new SupplierHalaman(k)),
        new("PENJUALAN", "Faktur Penjualan", k => k.Pengguna.BolehDenganSpv(Izin.FakturBuat) || k.ModePusat, k => new FakturHalaman(k)),
        new("PEMBELIAN", "Pesanan Beli (PO)", k => k.ModePusat, k => new PoHalaman(k)),
        new("PEMBELIAN", "Penerimaan Barang", k => k.ModePusat || k.Pengguna.Boleh(Izin.StokTerimaMutasi), k => new PenerimaanHalaman(k)),
        new("STOK", "Mutasi Antar Cabang", k => k.ModePusat || k.Pengguna.Boleh(Izin.StokTerimaMutasi), k => new MutasiHalaman(k)),
        new("STOK", "Stok Opname", _ => true, k => new OpnameHalaman(k)),
        new("STOK", "Stok & Kartu Stok", _ => true, k => new StokHalaman(k)),
        new("KAS", "Kas Masuk / Keluar", _ => true, k => new KasHalaman(k)),
        new("LAINNYA", "Laporan", _ => true, k => new LaporanHalaman(k)),
        new("LAINNYA", "User & Hak Akses", k => k.ModePusat && k.Pengguna.Boleh(Izin.AdminSistem), k => new UserHalaman(k)),
        new("LAINNYA", "Pengaturan", k => k.ModePusat && k.Pengguna.Boleh(Izin.AdminSistem), k => new PengaturanHalaman(k)),
    ];

    private readonly KonteksBo _k;
    private readonly ContentControl _isi = new() { Margin = new Thickness(16, 14, 16, 14) };
    private readonly TextBlock _sinkron = new() { Foreground = Brushes.LightGreen, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 16, 0) };
    private readonly Dictionary<string, RadioButton> _tombolMenu = new();
    public bool Keluar { get; private set; }

    public MainWindow(KonteksBo k)
    {
        _k = k;
        Title = "Back Office — " + (k.ModePusat ? "Pusat" : k.Toko!.NamaCabang);
        Width = 1366; Height = 768; WindowState = WindowState.Maximized;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;

        // ---- bar atas
        var atas = new DockPanel { Height = 46 };
        var judul = new TextBlock { Text = "BACK OFFICE", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 14, Width = 196, VerticalAlignment = VerticalAlignment.Center };
        atas.Children.Add(judul);
        var kanan = new StackPanel { Orientation = Orientation.Horizontal };
        kanan.Children.Add(_sinkron);
        kanan.Children.Add(new TextBlock { Text = $"{k.Pengguna.Nama} · {(k.ModePusat ? "Surabaya" : k.Toko!.NamaCabang)}", Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });
        var keluar = Rakit.Tombol("Keluar", () => { Keluar = true; Close(); });
        keluar.Margin = new Thickness(14, 0, 0, 0); keluar.Height = 28;
        kanan.Children.Add(keluar);
        DockPanel.SetDock(kanan, Dock.Right);
        atas.Children.Add(kanan);
        var cabang = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        cabang.Children.Add(new TextBlock { Text = "Cabang:  ", Foreground = Brushes.LightGray, VerticalAlignment = VerticalAlignment.Center });
        if (k.ModePusat)
        {
            var pilih = Rakit.Combo(new[] { new Pilihan { Id = Guid.Empty, Nama = "Semua cabang" } }.Concat(k.Cabang).ToList(), 200, nameof(Pilihan.Nama));
            pilih.SelectedIndex = 0; pilih.Height = 28;
            pilih.SelectionChanged += (_, _) => k.GantiCabang(pilih.SelectedItem is Pilihan p && p.Id != Guid.Empty ? p.Id : null);
            cabang.Children.Add(pilih);
        }
        else cabang.Children.Add(new TextBlock { Text = k.Toko!.NamaCabang + " (mode TOKO)", Foreground = Brushes.White, FontWeight = FontWeights.SemiBold });
        atas.Children.Add(cabang);
        var bar = new Border { Background = Tema.Navy, Padding = new Thickness(14, 0, 14, 0), Child = atas };

        // ---- menu samping
        var menu = new StackPanel { Margin = new Thickness(8) };
        var kelompok = "";
        foreach (var m in DaftarMenu.Where(m => m.Tampil(k)))
        {
            if (m.Kelompok != kelompok)
            {
                kelompok = m.Kelompok;
                menu.Children.Add(new TextBlock { Text = kelompok, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = Tema.Redup, Margin = new Thickness(10, 12, 0, 2) });
            }
            var rb = new RadioButton { Content = m.Nama, GroupName = "menu", Padding = new Thickness(10, 6, 10, 6), Margin = new Thickness(0, 1, 0, 1), Cursor = Cursors.Hand };
            rb.Checked += (_, _) => Buka(m);
            _tombolMenu[m.Nama] = rb;
            menu.Children.Add(rb);
        }
        var samping = new Border
        {
            Width = 210, Background = Brushes.White, BorderBrush = Tema.Garis, BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = menu },
        };

        var d = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top); DockPanel.SetDock(samping, Dock.Left);
        d.Children.Add(bar); d.Children.Add(samping); d.Children.Add(_isi);
        Content = d;

        // tombol cepat seperti mockup
        PreviewKeyDown += (_, e) =>
        {
            var tujuan = e.Key switch { Key.F3 => "Faktur Penjualan", Key.F4 => "Penerimaan Barang", Key.F9 => "Laporan", _ => null };
            if (tujuan is not null && _tombolMenu.TryGetValue(tujuan, out var rb) && Keyboard.FocusedElement is not TextBox) { rb.IsChecked = true; e.Handled = true; }
        };
        Loaded += (_, _) => { _tombolMenu["Beranda"].IsChecked = true; _ = SegarkanSinkronAsync(); };
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        t.Tick += async (_, _) => await SegarkanSinkronAsync();
        t.Start();
    }

    /// <summary>Buka halaman lain dari dalam halaman (mis. tombol aksi cepat di Beranda).</summary>
    public void BukaMenu(string nama)
    {
        if (_tombolMenu.TryGetValue(nama, out var rb)) rb.IsChecked = true;
    }

    private void Buka(Menu m)
    {
        try { _isi.Content = m.Buat(_k); }
        catch (Exception ex) { _isi.Content = Rakit.Teks("Gagal membuka halaman: " + ex.Message, 14, warna: Tema.Merah); }
    }

    private async Task SegarkanSinkronAsync()
    {
        try
        {
            var org = new OrganisasiRepository(_k.Db);
            if (_k.ModePusat && !_k.PusatDiServerToko) { _sinkron.Text = "● VPS terhubung " + DateTime.Now.ToString("HH:mm"); _sinkron.Foreground = Brushes.LightGreen; return; }
            var t = await org.SinkronTerakhirAsync();
            var umur = t is null ? (TimeSpan?)null : DateTime.Now - t.Value;
            _sinkron.Text = t is null ? "● Belum pernah sinkron ke VPS" : $"● Sinkron {t:HH:mm}" + (umur > TimeSpan.FromMinutes(10) ? $" ({(int)umur.Value.TotalMinutes} mnt lalu)" : "");
            _sinkron.Foreground = t is not null && umur < TimeSpan.FromMinutes(10) ? Brushes.LightGreen : Brushes.Orange;
        }
        catch { _sinkron.Text = "● Database terputus"; _sinkron.Foreground = Brushes.OrangeRed; }
    }
}
