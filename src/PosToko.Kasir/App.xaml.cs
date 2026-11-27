using System.IO;
using System.Windows;
using Microsoft.Extensions.Configuration;
using PosToko.Data;
using PosToko.Kasir.ViewModels;
using PosToko.Printing;

namespace PosToko.Kasir;

/// <summary>
/// Titik awal aplikasi kasir: baca appsettings.json, sambungkan database, buka jendela utama.
/// Urutan yang direncanakan: LoginWindow (buka shift) -> MainWindow (jualan) -> TutupShiftWindow.
/// Di kerangka ini LoginWindow belum dibuat: kasir & shift diisi contoh (lihat TODO).
/// </summary>
public partial class App : Application
{
    public static Db Db { get; private set; } = null!;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var cfg = new ConfigurationBuilder()
                .SetBasePath(AppContext.BaseDirectory)
                .AddJsonFile("appsettings.json", optional: false)
                .Build();

            Db = new Db(cfg["Database:ConnectionString"]!);
            var toko = new KonteksToko(
                Guid.Parse(cfg["Toko:CabangId"]!), cfg["Toko:CabangKode"]!,
                Guid.Parse(cfg["Toko:GudangId"]!), Guid.Parse(cfg["Toko:TerminalId"]!), cfg["Toko:TerminalKode"]!);
            var kop = cfg.GetSection("Kop").Get<KopToko>()!;
            var printer = cfg.GetSection("Printer").Get<PengaturanPrinter>()!;

            // TODO: ganti dengan hasil LoginWindow (pengguna & shift yang sedang buka)
            var sesi = new SesiKasir(PenggunaId: null, NamaKasir: "Maria", ShiftId: null);

            var vm = new PenjualanViewModel(new BarangRepository(Db), new PenjualanRepository(Db, toko), toko, sesi, kop, printer);
            await vm.MuatBarangAsync();
            var w = new MainWindow(vm);
            MainWindow = w;
            w.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Aplikasi kasir gagal dibuka:\n\n" + ex.Message, "Kasir", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}

public sealed record SesiKasir(Guid? PenggunaId, string NamaKasir, Guid? ShiftId);

public sealed class PengaturanPrinter
{
    public string NamaPrinterStruk { get; set; } = "";
    public bool Kertas80mm { get; set; } = true;
    public bool BukaLaci { get; set; } = true;
}
