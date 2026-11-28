using System.Text.Json;
using Dapper;
using PosToko.Core;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>Cabang, gudang, terminal: mengubah kode di appsettings.json menjadi ID.</summary>
public sealed class OrganisasiRepository(Db db)
{
    public async Task<KonteksToko> MuatTokoAsync(string cabangKode, string? terminalKode = null, CancellationToken ct = default)
    {
        var c = await db.SatuAsync<Pilihan>("SELECT id, kode, nama FROM cabang WHERE kode = @k AND dihapus_pada IS NULL",
                    new { k = cabangKode.ToUpperInvariant() }, ct)
                ?? throw new AturanBisnisException($"Cabang '{cabangKode}' tidak ada di database. Sudah sinkron pertama / isi data awal?");
        Guid gudang;
        Guid? terminal = null;
        if (!string.IsNullOrEmpty(terminalKode))
        {
            var t = await db.SatuAsync<(Guid Id, Guid GudangId)>(
                        "SELECT id, gudang_id FROM terminal WHERE cabang_id = @c AND kode = @t AND dihapus_pada IS NULL",
                        new { c = c.Id, t = terminalKode.ToUpperInvariant() }, ct);
            if (t.Id == Guid.Empty) throw new AturanBisnisException($"Terminal {terminalKode} untuk cabang {cabangKode} belum dibuat");
            terminal = t.Id; gudang = t.GudangId;
        }
        else
        {
            gudang = await db.SatuAsync<Guid>("SELECT id FROM gudang WHERE cabang_id = @c AND aktif AND dihapus_pada IS NULL ORDER BY kode = 'UTAMA' DESC, kode LIMIT 1",
                         new { c = c.Id }, ct);
            if (gudang == Guid.Empty) throw new AturanBisnisException($"Cabang {cabangKode} belum punya gudang");
        }
        return new KonteksToko(c.Id, c.Kode, gudang, terminal, terminalKode?.ToUpperInvariant() ?? "") { NamaCabang = c.Nama };
    }

    public Task<List<Pilihan>> CabangAsync(bool termasukPusat = false, CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT id, kode, nama FROM cabang WHERE aktif AND dihapus_pada IS NULL AND (@p OR NOT is_pusat) ORDER BY is_pusat, kode",
            new { p = termasukPusat }, ct);

    public Task<List<Pilihan>> GudangAsync(Guid? cabangId = null, CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("""
            SELECT g.id, c.kode, g.nama FROM gudang g JOIN cabang c ON c.id = g.cabang_id
             WHERE g.aktif AND g.dihapus_pada IS NULL AND (@c::uuid IS NULL OR g.cabang_id = @c) ORDER BY c.kode, g.kode
            """, new { c = cabangId }, ct);

    public Task<string?> ServerCabangAsync(CancellationToken ct = default) =>
        db.SatuAsync<string?>("SELECT fn_server_cabang()", null, ct);

    /// <summary>Waktu sinkron terakhir per arah (untuk lampu "● Sinkron 11:44").</summary>
    public Task<DateTime?> SinkronTerakhirAsync(CancellationToken ct = default) =>
        db.SatuAsync<DateTime?>("SELECT max(waktu) FROM sync_status", null, ct);

    public Task<DateTime> JamServerAsync(CancellationToken ct = default) =>
        db.SatuAsync<DateTime>("SELECT now()::timestamp", null, ct);
}

/// <summary>Login PIN, PIN supervisor, kelola user & hak akses.</summary>
public sealed class PenggunaRepository(Db db)
{
    private sealed class Baris
    {
        public Guid Id { get; set; }
        public string Username { get; set; } = "";
        public string Nama { get; set; } = "";
        public string PinHash { get; set; } = "";
        public string PeranKode { get; set; } = "";
        public string PeranNama { get; set; } = "";
        public Guid? CabangId { get; set; }
        public string? CabangKode { get; set; }
        public bool Aktif { get; set; }
    }

    private const string Pilih = """
        SELECT u.id, u.username, u.nama, u.pin_hash, u.peran_kode, p.nama AS peran_nama, u.cabang_id, c.kode AS cabang_kode, u.aktif
          FROM pengguna u JOIN peran p ON p.kode = u.peran_kode LEFT JOIN cabang c ON c.id = u.cabang_id
         WHERE u.dihapus_pada IS NULL
        """;

    /// <summary>User yang boleh login di cabang ini (dropdown layar login).</summary>
    public Task<List<Pilihan>> DaftarLoginAsync(Guid? cabangId, string? izinWajib = null, CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("""
            SELECT u.id, u.username AS kode, u.nama FROM pengguna u
             WHERE u.aktif AND u.dihapus_pada IS NULL
               AND (@c::uuid IS NULL OR u.cabang_id IS NULL OR u.cabang_id = @c)
               AND (@izin::text IS NULL OR EXISTS (SELECT 1 FROM peran_izin pi WHERE pi.peran_kode = u.peran_kode
                                                   AND pi.izin_kode = @izin AND pi.mode <> 'TIDAK'))
             ORDER BY (u.cabang_id IS NULL), u.nama
            """, new { c = cabangId, izin = izinWajib }, ct);

    /// <summary>Login dengan username + PIN. Gagal = AturanBisnisException.</summary>
    public async Task<Pengguna> LoginAsync(string username, string pin, Guid? cabangId = null, CancellationToken ct = default)
    {
        var b = await db.SatuAsync<Baris>(Pilih + " AND lower(u.username) = lower(@u)", new { u = username.Trim() }, ct);
        if (b is null || !PinHash.Cocok(pin, b.PinHash)) throw new AturanBisnisException("User atau PIN salah");
        if (!b.Aktif) throw new AturanBisnisException("User ini sudah dinonaktifkan");
        if (cabangId is { } c && b.CabangId is { } uc && uc != c)
            throw new AturanBisnisException($"User {b.Nama} terdaftar di cabang {b.CabangKode}, tidak bisa login di sini");
        return await LengkapiAsync(b, ct);
    }

    /// <summary>
    /// PIN supervisor: cari user aktif di cabang ini (atau Owner) yang PIN-nya cocok dan punya izin YA.
    /// Mengembalikan supervisor tersebut, atau error.
    /// </summary>
    public async Task<Pengguna> VerifikasiSpvAsync(string pin, string izin, Guid cabangId, CancellationToken ct = default)
    {
        var kandidat = await db.DaftarAsync<Baris>(Pilih + """
             AND u.aktif AND (u.cabang_id IS NULL OR u.cabang_id = @c)
             AND EXISTS (SELECT 1 FROM peran_izin pi WHERE pi.peran_kode = u.peran_kode AND pi.izin_kode = @izin AND pi.mode = 'YA')
            """, new { c = cabangId, izin }, ct);
        var spv = kandidat.FirstOrDefault(k => PinHash.Cocok(pin, k.PinHash))
                  ?? throw new AturanBisnisException("PIN supervisor salah / tidak berhak");
        return await LengkapiAsync(spv, ct);
    }

    private async Task<Pengguna> LengkapiAsync(Baris b, CancellationToken ct)
    {
        var izin = await db.DaftarAsync<(string Izin, string Mode)>(
            "SELECT izin_kode, mode FROM peran_izin WHERE peran_kode = @p", new { p = b.PeranKode }, ct);
        return new Pengguna
        {
            Id = b.Id, Username = b.Username, Nama = b.Nama, PeranKode = b.PeranKode, PeranNama = b.PeranNama,
            CabangId = b.CabangId, CabangKode = b.CabangKode, Aktif = b.Aktif,
            HakAkses = izin.ToDictionary(i => i.Izin, i => Pengguna.ParseMode(i.Mode)),
        };
    }

    // ----------------------------------------------------------------- kelola user (BO Pusat)

    public sealed class BarisUser
    {
        public Guid Id { get; set; }
        public string Username { get; set; } = "";
        public string Nama { get; set; } = "";
        public string PeranKode { get; set; } = "";
        public string PeranNama { get; set; } = "";
        public Guid? CabangId { get; set; }
        public string CabangKode { get; set; } = "Semua";
        public bool Aktif { get; set; }
        public string Status => Aktif ? "Aktif" : "Nonaktif";
    }

    public Task<List<BarisUser>> DaftarAsync(CancellationToken ct = default) =>
        db.DaftarAsync<BarisUser>("""
            SELECT u.id, u.username, u.nama, u.peran_kode, p.nama AS peran_nama, u.cabang_id,
                   COALESCE(c.kode, 'Semua') AS cabang_kode, u.aktif
              FROM pengguna u JOIN peran p ON p.kode = u.peran_kode LEFT JOIN cabang c ON c.id = u.cabang_id
             WHERE u.dihapus_pada IS NULL
             ORDER BY u.cabang_id NULLS FIRST, p.kode, u.nama
            """, null, ct);

    public Task<List<Pilihan>> PeranAsync(CancellationToken ct = default) =>
        db.DaftarAsync<Pilihan>("SELECT gen_random_uuid() AS id, kode, nama FROM peran ORDER BY kode", null, ct);

    /// <summary>Tambah / ubah user. pinBaru null = PIN tidak diubah (wajib untuk user baru).</summary>
    public Task<Guid> SimpanAsync(Guid? id, string username, string nama, string peran, Guid? cabangId, bool aktif,
                                  string? pinBaru, Guid olehId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(nama)) throw new AturanBisnisException("Username & nama wajib diisi");
        if (id is null && string.IsNullOrEmpty(pinBaru)) throw new AturanBisnisException("User baru wajib diberi PIN");
        if (peran != "OWNER" && cabangId is null) throw new AturanBisnisException("Selain Owner, user wajib punya cabang");
        var hash = string.IsNullOrEmpty(pinBaru) ? null : PinHash.Buat(pinBaru);
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            Guid hasil;
            if (id is null)
            {
                hasil = await c.ExecuteScalarAsync<Guid>("""
                    INSERT INTO pengguna (username, nama, pin_hash, peran_kode, cabang_id, aktif, cabang_asal)
                    VALUES (lower(@username), @nama, @hash, @peran, @cabangId, @aktif, 'PST') RETURNING id
                    """, new { username = username.Trim(), nama, hash, peran, cabangId, aktif }, t);
            }
            else
            {
                await c.ExecuteAsync("""
                    UPDATE pengguna SET username = lower(@username), nama = @nama, peran_kode = @peran, cabang_id = @cabangId,
                           aktif = @aktif, pin_hash = COALESCE(@hash, pin_hash)
                     WHERE id = @id
                    """, new { id, username = username.Trim(), nama, hash, peran, cabangId, aktif }, t);
                hasil = id.Value;
            }
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", id is null ? "USER_TAMBAH" : "USER_UBAH", username,
                new { nama, peran, aktif, ganti_pin = hash != null });
            return hasil;
        }, ct);
    }

    public sealed class SelIzin
    {
        public string IzinKode { get; set; } = "";
        public string IzinNama { get; set; } = "";
        public string Kelompok { get; set; } = "";
        public string PeranKode { get; set; } = "";
        public string Mode { get; set; } = "";
    }

    public Task<List<SelIzin>> MatriksAsync(CancellationToken ct = default) =>
        db.DaftarAsync<SelIzin>("""
            SELECT i.kode AS izin_kode, i.nama AS izin_nama, i.kelompok, pi.peran_kode, pi.mode
              FROM izin i JOIN peran_izin pi ON pi.izin_kode = i.kode
             ORDER BY i.kelompok, i.kode, pi.peran_kode
            """, null, ct);

    public Task UbahIzinAsync(string peran, string izin, ModeIzin mode, Guid olehId, CancellationToken ct = default)
    {
        if (peran == "OWNER" && mode != ModeIzin.Ya) throw new AturanBisnisException("Hak akses Owner tidak boleh dikurangi");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            await c.ExecuteAsync("UPDATE peran_izin SET mode = @m WHERE peran_kode = @p AND izin_kode = @i",
                new { m = Pengguna.TeksMode(mode), p = peran, i = izin }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", "UBAH_HAK_AKSES", $"{peran}/{izin}", new { mode = Pengguna.TeksMode(mode) });
        }, ct);
    }
}

/// <summary>Log aktivitas (siapa melakukan apa). Dipakai di Beranda & User &gt; Log Aktivitas.</summary>
public sealed class LogRepository(Db db)
{
    public static Task CatatAsync(Npgsql.NpgsqlConnection c, Npgsql.NpgsqlTransaction? t, Guid? penggunaId, Guid? spvId,
                                  string cabangKode, string aksi, string? refNo, object? detail = null) =>
        c.ExecuteAsync("""
            INSERT INTO log_aktivitas (pengguna_id, disetujui_spv, cabang_kode, aksi, ref_no, detail, cabang_asal)
            VALUES (@penggunaId, @spvId, @cabangKode, @aksi, @refNo, @detail::jsonb, @cabangKode)
            """, new { penggunaId, spvId, cabangKode, aksi, refNo, detail = detail is null ? null : JsonSerializer.Serialize(detail) }, t);

    public async Task CatatAsync(Guid? penggunaId, Guid? spvId, string cabangKode, string aksi, string? refNo, object? detail = null)
    {
        await using var c = await db.BukaAsync();
        await CatatAsync(c, null, penggunaId, spvId, cabangKode, aksi, refNo, detail);
    }

    public sealed class Baris
    {
        public DateTime Waktu { get; set; }
        public string User { get; set; } = "";
        public string Cabang { get; set; } = "";
        public string Aksi { get; set; } = "";
        public string? RefNo { get; set; }
        public string? Spv { get; set; }
        public string Jam => Waktu.ToString("dd-MM HH:mm");
        public string Teks => Aksi.Replace('_', ' ').ToLowerInvariant() + (RefNo is null ? "" : " " + RefNo) + (Spv is null ? "" : $" (izin SPV {Spv})");
    }

    public Task<List<Baris>> TerakhirAsync(Guid? cabangId, int jumlah = 50, CancellationToken ct = default) =>
        db.DaftarAsync<Baris>("""
            SELECT l.waktu::timestamp AS waktu, COALESCE(u.nama, '-') AS "user", COALESCE(l.cabang_kode, '') AS cabang,
                   l.aksi, l.ref_no, s.nama AS spv
              FROM log_aktivitas l LEFT JOIN pengguna u ON u.id = l.pengguna_id LEFT JOIN pengguna s ON s.id = l.disetujui_spv
             WHERE (@c::uuid IS NULL OR l.cabang_kode = (SELECT kode FROM cabang WHERE id = @c))
             ORDER BY l.waktu DESC LIMIT @jumlah
            """, new { c = cabangId, jumlah }, ct);
}

/// <summary>Pengaturan (pos.pengaturan). Nilai disimpan JSON: true/false, angka, atau "teks".</summary>
public sealed class PengaturanRepository(Db db)
{
    /// <summary>Semua pengaturan untuk satu cabang (khusus cabang mengalahkan umum).</summary>
    public async Task<Dictionary<string, string>> SemuaAsync(Guid? cabangId, CancellationToken ct = default)
    {
        var rows = await db.DaftarAsync<(string Kunci, string Nilai)>("""
            SELECT DISTINCT ON (kunci) kunci, nilai #>> '{}' FROM pengaturan
             WHERE dihapus_pada IS NULL AND (cabang_id IS NULL OR cabang_id = @c)
             ORDER BY kunci, (cabang_id IS NULL)
            """, new { c = cabangId }, ct);
        return rows.ToDictionary(r => r.Kunci, r => r.Nilai);
    }

    public Task SimpanAsync(string kunci, Guid? cabangId, object nilai, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            await c.ExecuteAsync("""
                INSERT INTO pengaturan (kunci, cabang_id, nilai, cabang_asal) VALUES (@kunci, @cabangId, @nilai::jsonb, 'PST')
                ON CONFLICT (kunci, cabang_id) DO UPDATE SET nilai = EXCLUDED.nilai, dihapus_pada = NULL
                """, new { kunci, cabangId, nilai = JsonSerializer.Serialize(nilai) }, t);
        }, ct);

    public static bool Bool(IReadOnlyDictionary<string, string> p, string k, bool d) =>
        p.TryGetValue(k, out var v) && bool.TryParse(v, out var b) ? b : d;

    public static decimal Angka(IReadOnlyDictionary<string, string> p, string k, decimal d) =>
        p.TryGetValue(k, out var v) && decimal.TryParse(v, System.Globalization.NumberStyles.Number,
            System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : d;

    public static string Teks(IReadOnlyDictionary<string, string> p, string k, string d = "") =>
        p.TryGetValue(k, out var v) ? v : d;
}
