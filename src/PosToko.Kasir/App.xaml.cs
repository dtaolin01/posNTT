using System.Windows;
using Microsoft.Extensions.Configuration;
using PosToko.Core.Models;
using PosToko.Data;
using PosToko.Kasir.ViewModels;
using PosToko.Ui;

namespace PosToko.Kasir;

/// <summary>
/// Titik awal aplikasi kasir:
///   baca appsettings.json -> sambung ke server toko (PC belakang) -> Login &amp; Buka Shift -> Layar Penjualan
///   -> Tutup Shift -> kembali ke Login (kasir berikutnya).
/// </summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        Tema.PasangBudayaIndonesia();
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        DispatcherUnhandledException += (_, ex) =>
        {
            Dialog.Error(null, "Terjadi kesalahan tak terduga:\n\n" + ex.Exception.Message + "\n\nData yang sudah tersimpan aman.");
            ex.Handled = true;
        };

        KonteksKasir? k = null;
        while (k is null)
        {
            try { k = await SiapkanAsync(); }
            catch (Exception ex)
            {
                var pesan = "Aplikasi kasir belum bisa tersambung ke server toko (komputer belakang):\n\n" + ex.Message +
                            "\n\nPeriksa: komputer belakang menyala, kabel LAN terpasang, dan isi appsettings.json.\n\nCoba lagi?";
                if (!Dialog.Tanya(null, pesan, "Kasir")) { Shutdown(1); return; }
            }
        }

        while (true)
        {
            var login = new LoginWindow(k);
            if (login.ShowDialog() != true || login.Sesi is null) break;
            var vm = new PenjualanViewModel(k, login.Sesi);
            try { await vm.MuatBarangAsync(); }
            catch (Exception ex) { Dialog.Error(null, "Gagal memuat barang: " + ex.Message); continue; }
            var w = new MainWindow(vm);
            MainWindow = w;
            vm.MulaiDengarHarga();
            w.ShowDialog();
            vm.BerhentiDengar();
            if (!w.ShiftDitutup && !w.KeluarSaja) break;      // jendela ditutup paksa (Alt+F4) -> keluar aplikasi
            if (w.KeluarSaja) break;
        }
        Shutdown(0);
    }

    private static async Task<KonteksKasir> SiapkanAsync()
    {
        var cfg = Konfigurasi.Muat();
        var db = new Db(cfg["Database:ConnectionString"] ?? throw new AturanBisnisException("Database:ConnectionString kosong di appsettings.json"));
        var toko = await new OrganisasiRepository(db).MuatTokoAsync(cfg["Toko:CabangKode"] ?? "", cfg["Toko:TerminalKode"] ?? "T01");
        var p = await new PengaturanRepository(db).SemuaAsync(toko.CabangId);
        var pkp = PengaturanRepository.Bool(p, "pkp", true);
        return new KonteksKasir
        {
            Db = db, Toko = toko, Kop = KopDariPengaturan.Buat(p, toko.NamaCabang),
            Printer = cfg.GetSection("Printer").Get<PengaturanPrinter>() ?? new PengaturanPrinter(),
            PpnPersen = pkp ? PengaturanRepository.Angka(p, "ppn_persen", 11) : 0,
            PembulatanKe = PengaturanRepository.Angka(p, "pembulatan_total", 0),
            DaftarShift = cfg.GetSection("Shift").Get<List<string>>() is { Count: > 0 } s ? s : ["Shift 1 · 07.00 – 15.00", "Shift 2 · 15.00 – 22.00"],
        };
    }
}
