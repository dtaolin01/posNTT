using System.Data;
using Dapper;
using Npgsql;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>
/// Pintu masuk ke database. Satu instance untuk seluruh aplikasi.
/// Connection string diambil dari appsettings.json, contoh:
///   "Host=192.168.10.1;Port=5432;Database=postoko;Username=app_kasir;Password=...;Search Path=pos"
/// </summary>
public sealed class Db : IAsyncDisposable
{
    public NpgsqlDataSource Sumber { get; }

    static Db()
    {
        // kolom database pakai_garis_bawah -> properti C# PakaiGarisBawah
        DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public Db(string connectionString)
    {
        var csb = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(csb.SearchPath)) csb.SearchPath = "pos,public";
        if (csb.Timeout < 5) csb.Timeout = 5;
        var builder = new NpgsqlDataSourceBuilder(csb.ConnectionString);
        Sumber = builder.Build();
    }

    public async ValueTask<NpgsqlConnection> BukaAsync(CancellationToken ct = default)
    {
        try { return await Sumber.OpenConnectionAsync(ct); }
        catch (NpgsqlException ex) when (ex is not PostgresException)
        {
            throw new AturanBisnisException("Tidak bisa tersambung ke server database. Periksa kabel LAN / komputer server. (" + ex.Message + ")");
        }
        catch (PostgresException ex) { throw Terjemahkan(ex); }
    }

    /// <summary>Cek koneksi (untuk lampu status "Server toko").</summary>
    public async Task<bool> CekAsync(CancellationToken ct = default)
    {
        try
        {
            await using var c = await Sumber.OpenConnectionAsync(ct);
            await c.ExecuteScalarAsync<int>("SELECT 1");
            return true;
        }
        catch { return false; }
    }

    /// <summary>Jalankan beberapa perintah dalam SATU transaksi; error database diterjemahkan.</summary>
    public async Task<T> TransaksiAsync<T>(Guid? penggunaId, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> kerja, CancellationToken ct = default)
    {
        await using var conn = await BukaAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        try
        {
            // dipakai trigger riwayat harga & log
            await conn.ExecuteAsync("SELECT set_config('pos.pengguna_id', @id, true)", new { id = penggunaId?.ToString() ?? "" }, tx);
            var hasil = await kerja(conn, tx);
            await tx.CommitAsync(ct);
            return hasil;
        }
        catch (PostgresException ex)
        {
            await tx.RollbackAsync(CancellationToken.None);
            throw Terjemahkan(ex);
        }
    }

    public Task TransaksiAsync(Guid? penggunaId, Func<NpgsqlConnection, NpgsqlTransaction, Task> kerja, CancellationToken ct = default) =>
        TransaksiAsync<bool>(penggunaId, async (c, t) => { await kerja(c, t); return true; }, ct);

    /// <summary>Query biasa (tanpa transaksi) dengan terjemahan error.</summary>
    public async Task<List<T>> DaftarAsync<T>(string sql, object? param = null, CancellationToken ct = default)
    {
        await using var conn = await BukaAsync(ct);
        try { return (await conn.QueryAsync<T>(new CommandDefinition(sql, param, cancellationToken: ct))).ToList(); }
        catch (PostgresException ex) { throw Terjemahkan(ex); }
    }

    public async Task<T?> SatuAsync<T>(string sql, object? param = null, CancellationToken ct = default)
    {
        await using var conn = await BukaAsync(ct);
        try { return await conn.QueryFirstOrDefaultAsync<T>(new CommandDefinition(sql, param, cancellationToken: ct)); }
        catch (PostgresException ex) { throw Terjemahkan(ex); }
    }

    public async Task<int> EksekusiAsync(string sql, object? param = null, CancellationToken ct = default)
    {
        await using var conn = await BukaAsync(ct);
        try { return await conn.ExecuteAsync(new CommandDefinition(sql, param, cancellationToken: ct)); }
        catch (PostgresException ex) { throw Terjemahkan(ex); }
    }

    public ValueTask DisposeAsync() => Sumber.DisposeAsync();

    /// <summary>
    /// Ubah error dari fungsi database (RAISE EXCEPTION) menjadi pesan yang bisa ditampilkan ke kasir.
    /// Kode P0001..P0005 dibuat di database/02_functions.sql.
    /// </summary>
    public static Exception Terjemahkan(PostgresException ex) => ex.SqlState switch
    {
        "P0001" or "P0002" or "P0003" or "P0004" or "P0005" => new AturanBisnisException(ex.MessageText),
        "23505" => new AturanBisnisException("Data dengan kode/nomor yang sama sudah ada" +
                                             (ex.ConstraintName is { } c ? $" ({c})" : "")),
        "23503" => new AturanBisnisException("Data terkait tidak ditemukan / masih dipakai (" + ex.ConstraintName + ")"),
        "23514" => new AturanBisnisException("Isian tidak memenuhi aturan (" + ex.ConstraintName + ")"),
        "42501" => new AturanBisnisException("Akses ditolak database: user ini tidak punya izin untuk tindakan/data ini."),
        "28P01" => new AturanBisnisException("Password database salah (cek appsettings.json)"),
        "3D000" => new AturanBisnisException("Database 'postoko' belum dibuat di server"),
        _ => ex.SqlState.StartsWith('P')
            ? new AturanBisnisException(ex.MessageText)
            : ex,
    };
}

/// <summary>Identitas tempat aplikasi berjalan (dicari dari kode cabang & terminal di appsettings.json).</summary>
public sealed record KonteksToko(Guid CabangId, string CabangKode, Guid GudangId, Guid? TerminalId, string TerminalKode)
{
    public string NamaCabang { get; init; } = "";
}

/// <summary>Baris pilihan sederhana untuk ComboBox (id + teks).</summary>
public sealed class Pilihan
{
    public Guid Id { get; set; }
    public string Kode { get; set; } = "";
    public string Nama { get; set; } = "";
    public override string ToString() => string.IsNullOrEmpty(Kode) ? Nama : $"{Kode} · {Nama}";
}
