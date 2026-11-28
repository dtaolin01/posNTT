using System.Windows;
using Microsoft.Extensions.Configuration;
using PosToko.Core.Models;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice;

/// <summary>
/// Back Office punya dua mode (diatur di appsettings.json, "Mode"):
///   TOKO  : PC belakang Betun / Kupang. User database app_bo_toko -> HPP, harga beli, laba DITOLAK database.
///   PUSAT : Surabaya (tersambung ke VPS). User database app_backoffice -> semua menu.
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
            Dialog.Error(null, "Terjadi kesalahan:\n\n" + ex.Exception.Message);
            ex.Handled = true;
        };

        KonteksBo? k = null;
        while (k is null)
        {
            try { k = await SiapkanAsync(); }
            catch (Exception ex)
            {
                if (!Dialog.Tanya(null, "Back Office belum bisa tersambung ke database:\n\n" + ex.Message +
                                        "\n\nPeriksa server database & appsettings.json. Coba lagi?", "Back Office"))
                { Shutdown(1); return; }
            }
        }

        while (true)
        {
            var login = new LoginWindow(k);
            if (login.ShowDialog() != true || login.Pengguna is null) break;
            k.Pengguna = login.Pengguna;
            var w = new MainWindow(k);
            MainWindow = w;
            w.ShowDialog();
            if (!w.Keluar) break;
        }
        Shutdown(0);
    }

    private static async Task<KonteksBo> SiapkanAsync()
    {
        var cfg = Konfigurasi.Muat();
        var pusat = string.Equals(cfg["Mode"], "PUSAT", StringComparison.OrdinalIgnoreCase);
        var db = new Db(cfg["Database:ConnectionString"] ?? throw new AturanBisnisException("Database:ConnectionString kosong"));
        var org = new OrganisasiRepository(db);
        KonteksToko? toko = null;
        if (!pusat) toko = await org.MuatTokoAsync(cfg["Toko:CabangKode"] ?? throw new AturanBisnisException("Toko:CabangKode kosong di appsettings.json"));
        var k = new KonteksBo
        {
            Db = db, ModePusat = pusat, Toko = toko,
            Printer = cfg.GetSection("Printer").Get<PengaturanPrinter>() ?? new PengaturanPrinter(),
            Cabang = await org.CabangAsync(),
            ServerCabang = await org.ServerCabangAsync(),
        };
        await k.MuatPengaturanAsync();
        return k;
    }
}

/// <summary>Semua yang dibutuhkan halaman back office.</summary>
public sealed class KonteksBo
{
    public required Db Db { get; init; }
    public required bool ModePusat { get; init; }
    /// <summary>Mode TOKO: cabang tempat BO ini dipasang. Mode PUSAT: null.</summary>
    public KonteksToko? Toko { get; init; }
    public required PengaturanPrinter Printer { get; init; }
    public List<Pilihan> Cabang { get; init; } = new();
    /// <summary>Identitas server database (PST di VPS, KPG di server Kupang).</summary>
    public string? ServerCabang { get; init; }
    public Pengguna Pengguna { get; set; } = new();
    public Dictionary<string, string> Pengaturan { get; private set; } = new();

    /// <summary>Filter cabang di bar atas. Mode TOKO: selalu cabangnya sendiri. Mode PUSAT: null = semua cabang.</summary>
    public Guid? CabangDipilih { get; set; }
    public event Action? CabangBerubah;
    public void GantiCabang(Guid? id) { CabangDipilih = id; CabangBerubah?.Invoke(); }

    public Guid? FilterCabang => ModePusat ? CabangDipilih : Toko!.CabangId;
    public bool BolehLihatHpp => ModePusat && Pengguna.Boleh(Izin.LihatHpp);
    public decimal PpnPersen => PengaturanRepository.Bool(Pengaturan, "pkp", true) ? PengaturanRepository.Angka(Pengaturan, "ppn_persen", 11) : 0;

    /// <summary>Untuk repository yang hanya membaca (tidak memakai identitas toko).</summary>
    public KonteksToko TokoAtauKosong => Toko ?? new KonteksToko(Guid.Empty, "PST", Guid.Empty, null, "");

    public string KodeCabangSaya => ModePusat ? "PST" : Toko!.CabangKode;

    public async Task MuatPengaturanAsync() =>
        Pengaturan = await new PengaturanRepository(Db).SemuaAsync(Toko?.CabangId);

    /// <summary>Kop nota untuk cabang tertentu (default: cabang BO ini).</summary>
    public async Task<KopToko> KopAsync(Guid? cabangId = null)
    {
        var id = cabangId ?? Toko?.CabangId;
        var nama = Cabang.FirstOrDefault(c => c.Id == id)?.Nama ?? "";
        var p = id is null || id == Toko?.CabangId ? Pengaturan : await new PengaturanRepository(Db).SemuaAsync(id);
        return KopDariPengaturan.Buat(p, nama);
    }

    /// <summary>Konteks toko untuk cabang tertentu (dipakai Pusat saat mencatat pembayaran untuk faktur cabang).</summary>
    public Task<KonteksToko> TokoUntukAsync(string kode) => new OrganisasiRepository(Db).MuatTokoAsync(kode);

    /// <summary>
    /// Masa uji tanpa VPS: BO mode PUSAT dipasang di server toko (identitas KPG). Transaksi stok (penerimaan, mutasi,
    /// opname) tetap boleh dari mode TOKO. Peringatan ditampilkan supaya tidak bingung.
    /// </summary>
    public bool PusatDiServerToko => ModePusat && ServerCabang is not null && ServerCabang != "PST";
}
