using Dapper;
using Npgsql;
using PosToko.Core.Models;
using PosToko.Data;

namespace PosToko.Data.Tests;

/// <summary>
/// Membuat database uji baru dari file SQL di folder database/ (sama persis dengan pemasangan sungguhan),
/// lalu menghapusnya setelah tes selesai.
/// </summary>
public sealed class DatabaseUji : IAsyncDisposable
{
    public static readonly string Admin = Environment.GetEnvironmentVariable("POSTOKO_TEST_PG")
                                          ?? "Host=localhost;Port=5432;Username=postgres;Password=postgres";
    public const string PasswordApp = "uji-rahasia";

    public static readonly Guid Pst = Guid.Parse("10000000-0000-4000-8000-000000000001");
    public static readonly Guid Btn = Guid.Parse("10000000-0000-4000-8000-000000000002");
    public static readonly Guid Kpg = Guid.Parse("10000000-0000-4000-8000-000000000003");
    public static readonly Guid GudangBtn = Guid.Parse("20000000-0000-4000-8000-000000000002");
    public static readonly Guid GudangKpg = Guid.Parse("20000000-0000-4000-8000-000000000003");

    public string Nama { get; }
    public string Koneksi { get; }
    public Db Db { get; }

    private static bool? _ada;

    /// <summary>Apakah PostgreSQL untuk tes tersedia? (dipakai Skip.IfNot)</summary>
    public static bool Tersedia
    {
        get
        {
            if (_ada is { } a) return a;
            try
            {
                using var c = new NpgsqlConnection(Admin + ";Timeout=3");
                c.Open();
                _ada = true;
            }
            catch { _ada = false; }
            return _ada.Value;
        }
    }

    private DatabaseUji(string nama)
    {
        Nama = nama;
        Koneksi = new NpgsqlConnectionStringBuilder(Admin) { Database = nama, SearchPath = "pos,public" }.ConnectionString;
        Db = new Db(Koneksi);
    }

    /// <param name="identitas">kode server (PST/BTN/KPG) atau null = database "satu untuk semua" (semua cabang boleh)</param>
    /// <param name="master">jalankan 05_seed_pusat + 05b_contoh_barang</param>
    private static readonly SemaphoreSlim Kunci = new(1, 1);   // ALTER ROLE bersamaan bisa bentrok

    public static async Task<DatabaseUji> BuatAsync(string? identitas = null, bool master = true)
    {
        await Kunci.WaitAsync();
        try { return await BuatCoreAsync(identitas, master); }
        finally { Kunci.Release(); }
    }

    private static async Task<DatabaseUji> BuatCoreAsync(string? identitas, bool master)
    {
        var nama = "postoko_uji_" + Guid.NewGuid().ToString("N")[..10];
        await using (var c = new NpgsqlConnection(Admin))
        {
            await c.OpenAsync();
            await c.ExecuteAsync($"CREATE DATABASE {nama}");
        }
        var db = new DatabaseUji(nama);
        var file = new List<string> { "01_schema.sql", "02_functions.sql", "03_roles.sql", "04_seed_referensi.sql", "09_harga_cabang.sql" };
        if (master) file.AddRange(["05_seed_pusat.sql", "05b_contoh_barang.sql"]);
        await using (var c = new NpgsqlConnection(db.Koneksi))
        {
            await c.OpenAsync();
            foreach (var f in file)
                await c.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "database", f)));
            if (identitas is not null)
                await c.ExecuteAsync("INSERT INTO pos.server_identitas (cabang_kode) VALUES (@identitas)", new { identitas });
            foreach (var r in new[] { "app_kasir", "app_bo_toko", "app_backoffice", "app_sync" })
                await c.ExecuteAsync($"ALTER ROLE {r} PASSWORD '{PasswordApp}'");
        }
        return db;
    }

    /// <summary>Koneksi sebagai user aplikasi (app_kasir, app_bo_toko, app_backoffice, app_sync).</summary>
    public Db SebagaiDb(string peran) => new(new NpgsqlConnectionStringBuilder(Koneksi) { Username = peran, Password = PasswordApp }.ConnectionString);
    public string KoneksiSebagai(string peran) => new NpgsqlConnectionStringBuilder(Koneksi) { Username = peran, Password = PasswordApp }.ConnectionString;

    /// <summary>Isi stok awal (sama seperti 06_contoh_saldo_awal_toko.sql), sebagai superuser.</summary>
    public async Task SaldoAwalAsync(string cabang, params (string Kode, decimal Qty, decimal Hpp)[] isi)
    {
        await using var c = new NpgsqlConnection(Koneksi);
        await c.OpenAsync();
        foreach (var (kode, qty, hpp) in isi)
            await c.ExecuteAsync("""
                SELECT pos.fn_posting_stok(g.id, b.id, @qty, 0, 'SALDO_AWAL', 'SALDO-AWAL', NULL, @hpp)
                  FROM pos.gudang g JOIN pos.cabang c ON c.id = g.cabang_id, pos.barang b
                 WHERE c.kode = @cabang AND b.kode = @kode
                """, new { cabang, kode, qty, hpp });
    }

    public async Task SaldoAwalContohAsync(string cabang)
    {
        if (cabang == "BTN")
            await SaldoAwalAsync("BTN", ("CTI-05-PTH", 45, 80000), ("CKB-01-PTH", 60, 75000), ("THN-A-1L", 40, 25000),
                ("ROL-9IN", 24, 27000), ("KUS-3IN", 5, 6700), ("DMP-500", 15, 27000), ("AMP-120", 300, 1400));
        else
            await SaldoAwalAsync("KPG", ("CTI-05-PTH", 18, 80500), ("THN-A-1L", 4, 25500), ("KUS-3IN", 36, 6800), ("DMP-500", 3, 27500));
    }

    public async Task<T> SkalarAsync<T>(string sql, object? p = null)
    {
        await using var c = new NpgsqlConnection(Koneksi);
        return await c.ExecuteScalarAsync<T>(sql, p) ?? default!;
    }

    public async Task<decimal> StokAsync(string cabang, string kode) =>
        await SkalarAsync<decimal>("""
            SELECT COALESCE((SELECT s.qty FROM pos.stok s JOIN pos.gudang g ON g.id = s.gudang_id JOIN pos.cabang c ON c.id = g.cabang_id
                              JOIN pos.barang b ON b.id = s.barang_id WHERE c.kode = @cabang AND b.kode = @kode), 0)
            """, new { cabang, kode });

    public async Task<Pengguna> LoginAsync(string user, string pin) => await new PenggunaRepository(Db).LoginAsync(user, pin);

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using var c = new NpgsqlConnection(Admin);
        await c.OpenAsync();
        await c.ExecuteAsync($"DROP DATABASE IF EXISTS {Nama} WITH (FORCE)");
    }
}
