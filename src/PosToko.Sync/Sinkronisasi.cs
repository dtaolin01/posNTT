using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace PosToko.Sync;

public sealed class PengaturanSinkron
{
    public string KodeCabang { get; set; } = "";
    public string Lokal { get; set; } = "";
    public string Pusat { get; set; } = "";
    public int IntervalDetik { get; set; } = 15;
    public int UkuranBatch { get; set; } = 500;
}

public sealed record HasilSinkron(int Terima, int Kirim, int PersetujuanDiproses);

/// <summary>
/// Mesin sinkron toko ↔ VPS. Logikanya sama dengan database/uji_sinkron.py dan dites otomatis
/// (tests/PosToko.Data.Tests/SinkronTests.cs) dengan 3 database: VPS, BTN, KPG.
///
///  ATURAN KEPEMILIKAN: setiap baris hanya diubah oleh cabang pemiliknya (kolom cabang_asal).
///    - Data master (barang, harga, user, hak akses, PO, persetujuan) milik 'PST' -> diubah dari BO Pusat.
///    - Transaksi (nota, stok, mutasi, opname, ...) milik cabang yang membuatnya ('BTN', 'KPG').
///
///  KIRIM  (toko -> VPS)  : baris milik cabang ini yang rev-nya > rev terakhir yang sudah dikirim.
///  TERIMA (VPS -> toko)  : data master + data antar-cabang milik cabang LAIN (mutasi masuk, PO, persetujuan).
///  Penyalinan memakai INSERT ... ON CONFLICT DO UPDATE (upsert), jadi aman diulang kalau koneksi putus.
/// </summary>
public sealed class MesinSinkron(PengaturanSinkron o, ILogger? log = null)
{
    private readonly ILogger _log = log ?? NullLogger.Instance;

    // Urutan PENTING: tabel induk dulu, baru anak (karena foreign key).
    public static readonly string[] Master =
    [
        "cabang", "gudang", "terminal", "kategori", "merek", "supplier", "barang", "barang_satuan",
        "harga_jual", "harga_bertingkat", "salesman", "pengguna", "peran_izin", "pelanggan", "pengaturan",
    ];
    public static readonly string[] Transaksi =
    [
        "stok", "stok_kartu", "shift_kasir", "kas", "pesanan_jual", "pesanan_jual_detail",
        "penjualan", "penjualan_detail", "penjualan_bayar", "pesanan_beli", "pesanan_beli_detail",
        "pembelian", "pembelian_detail", "retur", "retur_detail", "pembayaran", "pembayaran_alokasi",
        "mutasi", "mutasi_detail", "mutasi_terima", "mutasi_terima_detail", "opname", "opname_detail",
        "persetujuan", "log_aktivitas",
    ];
    /// <summary>Transaksi milik cabang/pusat lain yang perlu diketahui toko ini.</summary>
    public static readonly HashSet<string> AntarCabang =
        ["mutasi", "mutasi_detail", "mutasi_terima", "mutasi_terima_detail", "pelanggan",
         "pesanan_beli", "pesanan_beli_detail", "persetujuan",
         "pembayaran", "pembayaran_alokasi"];   // pembayaran piutang yang dicatat Pusat (transfer ke rekening Surabaya)

    /// <summary>Saringan tambahan saat TERIMA: toko hanya mengambil data antar-cabang yang memang untuknya.</summary>
    public static readonly Dictionary<string, string> SaringanTerima = new()
    {
        ["pesanan_beli"] = "cabang_id = (SELECT id FROM pos.cabang WHERE kode = @kode)",
        ["pesanan_beli_detail"] = "pesanan_id IN (SELECT id FROM pos.pesanan_beli WHERE cabang_id = (SELECT id FROM pos.cabang WHERE kode = @kode))",
        ["pembayaran"] = "cabang_id = (SELECT id FROM pos.cabang WHERE kode = @kode)",
        ["pembayaran_alokasi"] = "pembayaran_id IN (SELECT id FROM pos.pembayaran WHERE cabang_id = (SELECT id FROM pos.cabang WHERE kode = @kode))",
        ["persetujuan"] = "untuk_cabang = @kode",
    };

    private readonly Dictionary<string, string> _cacheUpsert = new();

    /// <summary>Satu putaran: terima dari VPS, jalankan persetujuan Owner, lalu kirim ke VPS.</summary>
    public async Task<HasilSinkron> SatuPutaranAsync(CancellationToken ct = default)
    {
        await using var lokal = new NpgsqlConnection(o.Lokal);
        await using var pusat = new NpgsqlConnection(o.Pusat);
        await lokal.OpenAsync(ct);
        await pusat.OpenAsync(ct);
        await CekIdentitasAsync(lokal, ct);

        var terima = 0;
        foreach (var t in Master.Concat(Transaksi).Where(t => Master.Contains(t) || AntarCabang.Contains(t)))
            terima += await SalinAsync(pusat, lokal, lokal, t, "TERIMA",
                "cabang_asal <> @kode" + (SaringanTerima.TryGetValue(t, out var f) ? " AND " + f : ""), ct);

        int proses;
        await using (var cmd = new NpgsqlCommand("SELECT pos.fn_proses_persetujuan()", lokal))
            proses = Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));

        var kirim = 0;
        foreach (var t in Master.Concat(Transaksi))
            kirim += await SalinAsync(lokal, pusat, lokal, t, "KIRIM", "cabang_asal = @kode", ct);

        if (terima + kirim + proses > 0)
            _log.LogInformation("Sinkron: terima {T} baris, kirim {K} baris, persetujuan {P}", terima, kirim, proses);
        return new HasilSinkron(terima, kirim, proses);
    }

    /// <summary>
    /// SEKALI SAJA saat VPS baru dipasang dan data master selama ini dibuat di server toko (masa uji Kupang):
    /// salin semua baris milik PST (barang, harga, user, PO, ...) dari server toko ke VPS yang masih kosong,
    /// beserta penghitung nomor dokumen PST. Setelah itu master diubah dari VPS seperti biasa.
    /// </summary>
    public async Task<int> KirimMasterAwalAsync(CancellationToken ct = default)
    {
        await using var lokal = new NpgsqlConnection(o.Lokal);
        await using var pusat = new NpgsqlConnection(o.Pusat);
        await lokal.OpenAsync(ct);
        await pusat.OpenAsync(ct);
        var total = 0;
        foreach (var t in Master.Concat(Transaksi))
            total += await SalinSemuaAsync(lokal, pusat, t, "cabang_asal = 'PST'", ct);

        // penghitung nomor dokumen PST ikut pindah supaya nomor PO dsb. tidak dobel
        var nomor = new List<(string Jenis, string Periode, int Terakhir)>();
        await using (var cmd = new NpgsqlCommand("SELECT jenis, periode, terakhir FROM pos.nomor_dokumen WHERE cabang_kode = 'PST'", lokal))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) nomor.Add((r.GetString(0), r.GetString(1), r.GetInt32(2)));
        foreach (var (jenis, periode, terakhir) in nomor)
        {
            await using var up = new NpgsqlCommand("""
                INSERT INTO pos.nomor_dokumen (cabang_kode, jenis, periode, terakhir) VALUES ('PST', @j, @p, @n)
                ON CONFLICT (cabang_kode, jenis, periode) DO UPDATE SET terakhir = greatest(pos.nomor_dokumen.terakhir, EXCLUDED.terakhir)
                """, pusat);
            up.Parameters.AddWithValue("j", jenis); up.Parameters.AddWithValue("p", periode); up.Parameters.AddWithValue("n", terakhir);
            await up.ExecuteNonQueryAsync(ct);
        }
        _log.LogInformation("Kirim master awal: {N} baris milik PST disalin ke VPS", total);
        return total;
    }

    /// <summary>Pastikan server lokal memang server cabang ini (mencegah salah isi appsettings).</summary>
    private async Task CekIdentitasAsync(NpgsqlConnection lokal, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("SELECT pos.fn_server_cabang()", lokal);
        var id = await cmd.ExecuteScalarAsync(ct) as string;
        if (id is not null && !string.Equals(id, o.KodeCabang, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Server lokal terdaftar sebagai {id}, tetapi appsettings KodeCabang = {o.KodeCabang}");
    }

    /// <summary>Salin satu tabel dari 'sumber' ke 'tujuan', mencatat posisi di sync_status milik 'status'.</summary>
    private async Task<int> SalinAsync(NpgsqlConnection sumber, NpgsqlConnection tujuan, NpgsqlConnection status,
                                       string tabel, string arah, string filter, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var revTerakhir = await RevTerakhirAsync(status, arah, tabel, ct);
            var baris = await AmbilAsync(sumber, tabel, $"rev > @rev AND {filter}", revTerakhir, o.UkuranBatch, ct);
            if (baris.Count == 0) return total;
            await TulisAsync(tujuan, tabel, baris.Select(b => b.Json), ct);
            // Catat posisi terakhir (baru setelah tujuan berhasil commit)
            await SimpanRevAsync(status, arah, tabel, baris[^1].Rev, ct);
            total += baris.Count;
            if (baris.Count < o.UkuranBatch) return total;
        }
    }

    private async Task<int> SalinSemuaAsync(NpgsqlConnection sumber, NpgsqlConnection tujuan, string tabel, string filter, CancellationToken ct)
    {
        var total = 0; long rev = -1;
        while (true)
        {
            var baris = await AmbilAsync(sumber, tabel, $"rev > @rev AND {filter}", rev, o.UkuranBatch, ct);
            if (baris.Count == 0) return total;
            await TulisAsync(tujuan, tabel, baris.Select(b => b.Json), ct);
            rev = baris[^1].Rev; total += baris.Count;
        }
    }

    private async Task<List<(long Rev, string Json)>> AmbilAsync(NpgsqlConnection sumber, string tabel, string where, long rev, int n, CancellationToken ct)
    {
        var baris = new List<(long Rev, string Json)>();
        await using var cmd = new NpgsqlCommand(
            $"SELECT rev, row_to_json(x)::text FROM pos.{tabel} x WHERE {where} ORDER BY rev LIMIT @n", sumber);
        cmd.Parameters.AddWithValue("rev", rev);
        cmd.Parameters.AddWithValue("kode", o.KodeCabang.ToUpperInvariant());
        cmd.Parameters.AddWithValue("n", n);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) baris.Add((r.GetInt64(0), r.GetString(1)));
        return baris;
    }

    private async Task TulisAsync(NpgsqlConnection tujuan, string tabel, IEnumerable<string> json, CancellationToken ct)
    {
        var sql = await SqlUpsertAsync(tujuan, tabel, ct);
        await using var tx = await tujuan.BeginTransactionAsync(ct);
        foreach (var j in json)
        {
            await using var up = new NpgsqlCommand(sql, tujuan, tx);
            up.Parameters.AddWithValue("j", NpgsqlTypes.NpgsqlDbType.Jsonb, j);
            await up.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Buat SQL upsert otomatis dari struktur tabel tujuan:
    /// INSERT INTO pos.t (kolom...) SELECT kolom... FROM jsonb_populate_record(NULL::pos.t, @j)
    /// ON CONFLICT (primary key) DO UPDATE SET kolom = EXCLUDED.kolom ...
    /// Kolom 'rev' dan kolom GENERATED dilewati (diisi ulang oleh database tujuan).
    /// </summary>
    private async Task<string> SqlUpsertAsync(NpgsqlConnection conn, string tabel, CancellationToken ct)
    {
        var kunciCache = conn.DataSource + "/" + conn.Database + "/" + tabel;
        if (_cacheUpsert.TryGetValue(kunciCache, out var ada)) return ada;

        var kolom = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT column_name FROM information_schema.columns
             WHERE table_schema = 'pos' AND table_name = @t AND column_name <> 'rev' AND is_generated = 'NEVER'
             ORDER BY ordinal_position
            """, conn))
        {
            cmd.Parameters.AddWithValue("t", tabel);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) kolom.Add(r.GetString(0));
        }

        var pk = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT a.attname FROM pg_index i
              JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey)
             WHERE i.indrelid = ('pos.' || @t)::regclass AND i.indisprimary
            """, conn))
        {
            cmd.Parameters.AddWithValue("t", tabel);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) pk.Add(r.GetString(0));
        }

        var daftar = string.Join(", ", kolom);
        var ubah = string.Join(", ", kolom.Where(k => !pk.Contains(k)).Select(k => $"{k} = EXCLUDED.{k}"));
        var sql = $"""
            INSERT INTO pos.{tabel} ({daftar})
            SELECT {daftar} FROM jsonb_populate_record(NULL::pos.{tabel}, @j)
            ON CONFLICT ({string.Join(", ", pk)}) DO UPDATE SET {ubah}
            """;
        _cacheUpsert[kunciCache] = sql;
        return sql;
    }

    private static async Task<long> RevTerakhirAsync(NpgsqlConnection c, string arah, string tabel, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT rev_terakhir FROM pos.sync_status WHERE tujuan = 'VPS' AND arah = @a AND tabel = @t", c);
        cmd.Parameters.AddWithValue("a", arah);
        cmd.Parameters.AddWithValue("t", tabel);
        return (long?)await cmd.ExecuteScalarAsync(ct) ?? 0;
    }

    private static async Task SimpanRevAsync(NpgsqlConnection c, string arah, string tabel, long rev, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO pos.sync_status (tujuan, arah, tabel, rev_terakhir) VALUES ('VPS', @a, @t, @r)
            ON CONFLICT (tujuan, arah, tabel) DO UPDATE SET rev_terakhir = @r, waktu = now()
            """, c);
        cmd.Parameters.AddWithValue("a", arah);
        cmd.Parameters.AddWithValue("t", tabel);
        cmd.Parameters.AddWithValue("r", rev);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Windows Service: menjalankan MesinSinkron setiap IntervalDetik. Internet putus = coba lagi nanti.</summary>
public sealed class SinkronWorker(IOptions<PengaturanSinkron> opsi, ILogger<SinkronWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = opsi.Value;
        var mesin = new MesinSinkron(o, log);
        log.LogInformation("Sinkron cabang {Kode} dimulai, interval {Detik} detik", o.KodeCabang, o.IntervalDetik);
        var gagalBeruntun = 0;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await mesin.SatuPutaranAsync(stop);
                if (gagalBeruntun > 0) log.LogInformation("Sinkron tersambung lagi setelah {N} kali gagal", gagalBeruntun);
                gagalBeruntun = 0;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                gagalBeruntun++;
                // Internet putus = hal biasa di toko. Catat sekali-sekali saja supaya log tidak penuh.
                if (gagalBeruntun is 1 or 10 or 100 || gagalBeruntun % 500 == 0)
                    log.LogWarning("Sinkron gagal ({N}x), dicoba lagi nanti: {Pesan}", gagalBeruntun, ex.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(5, o.IntervalDetik)), stop);
        }
    }
}
