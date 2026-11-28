using PosToko.Sync;

// Cara pakai:
//   PosToko.Sync.exe                 -> jalan terus (console untuk uji, atau sebagai Windows Service)
//   PosToko.Sync.exe sekali          -> satu putaran sinkron lalu keluar (cek koneksi ke VPS)
//   PosToko.Sync.exe kirim-master    -> SEKALI saat VPS baru dipasang: salin master dari server toko ini ke VPS
//
// Memasang sebagai Windows Service (dilakukan otomatis oleh installer):
//   sc create PosTokoSync binPath= "C:\PosToko\Sync\PosToko.Sync.exe" start= auto
var perintah = args.FirstOrDefault()?.ToLowerInvariant();

if (perintah is "sekali" or "kirim-master")
{
    var cfg = new ConfigurationBuilder()
        .SetBasePath(AppContext.BaseDirectory)
        .AddJsonFile("appsettings.json", optional: false)
        .AddJsonFile("appsettings.Local.json", optional: true)
        .Build();
    var o = cfg.GetSection("Sinkron").Get<PengaturanSinkron>() ?? new PengaturanSinkron();
    using var lf = LoggerFactory.Create(b => b.AddSimpleConsole(s => s.SingleLine = true));
    var mesin = new MesinSinkron(o, lf.CreateLogger("Sinkron"));
    try
    {
        if (perintah == "kirim-master")
            Console.WriteLine($"Selesai: {await mesin.KirimMasterAwalAsync()} baris master dikirim ke VPS.");
        var h = await mesin.SatuPutaranAsync();
        Console.WriteLine($"Sinkron OK: terima {h.Terima}, kirim {h.Kirim}, persetujuan {h.PersetujuanDiproses}.");
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine("GAGAL: " + ex.Message);
        return 1;
    }
}

// ContentRoot = folder .exe: Windows Service dijalankan dari C:\Windows\System32, bukan dari folder aplikasi.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { Args = args, ContentRootPath = AppContext.BaseDirectory });
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true);
builder.Services.AddWindowsService(o => o.ServiceName = "PosToko Sync");
builder.Services.Configure<PengaturanSinkron>(builder.Configuration.GetSection("Sinkron"));
builder.Services.AddHostedService<SinkronWorker>();
builder.Build().Run();
return 0;
