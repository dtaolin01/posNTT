using System.Windows;
using Microsoft.Extensions.Configuration;
using PosToko.Data;

namespace PosToko.BackOffice;

public partial class App : Application
{
    public static Db Db { get; private set; } = null!;
    public static Guid CabangHargaId { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        var cfg = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .Build();
        Db = new Db(cfg["Database:ConnectionString"]!);
        Guid.TryParse(cfg["Tampilan:CabangHargaId"], out var id);
        CabangHargaId = id;
        base.OnStartup(e);
    }
}
