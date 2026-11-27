using PosToko.Sync;

// Bisa dijalankan biasa (console, untuk uji) atau dipasang sebagai Windows Service:
//   sc create PosTokoSync binPath= "C:\PosToko\Sync\PosToko.Sync.exe" start= auto
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = "PosToko Sync");
builder.Services.Configure<PengaturanSinkron>(builder.Configuration.GetSection("Sinkron"));
builder.Services.AddHostedService<SinkronWorker>();
builder.Build().Run();
