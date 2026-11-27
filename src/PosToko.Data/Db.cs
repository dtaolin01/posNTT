using Npgsql;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>
/// Pintu masuk ke database. Satu instance untuk seluruh aplikasi.
/// Connection string diambil dari appsettings.json, contoh:
///   "Host=192.168.1.10;Port=5432;Database=postoko;Username=app_kasir;Password=...;Search Path=pos"
/// </summary>
public sealed class Db : IAsyncDisposable
{
    public NpgsqlDataSource Sumber { get; }

    static Db()
    {
        // kolom database pakai_garis_bawah -> properti C# PakaiGarisBawah
        Dapper.DefaultTypeMap.MatchNamesWithUnderscores = true;
    }

    public Db(string connectionString)
    {
        var builder = new NpgsqlDataSourceBuilder(connectionString);
        Sumber = builder.Build();
    }

    public ValueTask<NpgsqlConnection> BukaAsync(CancellationToken ct = default) => Sumber.OpenConnectionAsync(ct);

    public ValueTask DisposeAsync() => Sumber.DisposeAsync();

    /// <summary>
    /// Ubah error dari fungsi database (RAISE EXCEPTION) menjadi pesan yang bisa ditampilkan ke kasir.
    /// Kode P0001..P0004 dibuat di database/02_functions.sql.
    /// </summary>
    public static Exception Terjemahkan(PostgresException ex) => ex.SqlState switch
    {
        "P0001" or "P0002" or "P0003" or "P0004" => new AturanBisnisException(ex.MessageText),
        "23505" => new AturanBisnisException("Data dengan kode/nomor yang sama sudah ada"),
        "42501" => new AturanBisnisException("User database tidak punya izin untuk tindakan ini"),
        _ => ex,
    };
}

/// <summary>Identitas tempat aplikasi berjalan (dibaca dari appsettings.json).</summary>
public sealed record KonteksToko(Guid CabangId, string CabangKode, Guid GudangId, Guid? TerminalId, string TerminalKode);
