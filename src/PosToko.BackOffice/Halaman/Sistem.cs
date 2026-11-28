using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>User &amp; Hak Akses (mockup BO-User): daftar user, form user + PIN, matriks hak akses per peran, log aktivitas.</summary>
public sealed class UserHalaman : HalamanDasar
{
    public sealed class BarisMatriks : BarisVm
    {
        public required string IzinKode { get; init; }
        public required string IzinNama { get; init; }
        public required Dictionary<string, string> Mode { get; init; }
        public Action<string, string, string>? SaatUbah;
        public List<string> Pilihan => ["YA", "SPV", "TIDAK"];
        private string Get(string p) => Mode.GetValueOrDefault(p, "TIDAK");
        private void Set(string p, string v) { if (v is null || Get(p) == v) return; Mode[p] = v; SaatUbah?.Invoke(p, IzinKode, v); }
        public string Owner { get => Get("OWNER"); set => Set("OWNER", value); }
        public string Admin { get => Get("ADMIN"); set => Set("ADMIN", value); }
        public string Kasir { get => Get("KASIR"); set => Set("KASIR", value); }
        public string Gudang { get => Get("GUDANG"); set => Set("GUDANG", value); }
        public string Sales { get => Get("SALES"); set => Set("SALES", value); }
    }

    private readonly DataGrid _user = Rakit.Tabel();
    private readonly DataGrid _matriks = Rakit.Tabel(true);
    private readonly DataGrid _log = Rakit.Tabel();

    public UserHalaman(KonteksBo k) : base(k)
    {
        _user.Kolom("Nama", nameof(PenggunaRepository.BarisUser.Nama));
        _user.Kolom("Username", nameof(PenggunaRepository.BarisUser.Username), 110);
        _user.Kolom("Peran", nameof(PenggunaRepository.BarisUser.PeranNama), 110);
        _user.Kolom("Cabang", nameof(PenggunaRepository.BarisUser.CabangKode), 70);
        _user.Kolom("Status", nameof(PenggunaRepository.BarisUser.Status), 80);
        _user.MouseDoubleClick += async (_, _) => await UbahAsync(false);
        _matriks.Kolom("Hak akses", nameof(BarisMatriks.IzinNama));
        foreach (var p in new[] { "Owner", "Admin", "Kasir", "Gudang", "Sales" }) _matriks.KolomPilihan(p, p, nameof(BarisMatriks.Pilihan), 95);
        _log.Kolom("Waktu", nameof(LogRepository.Baris.Jam), 100);
        _log.Kolom("User", nameof(LogRepository.Baris.User), 110);
        _log.Kolom("Cab", nameof(LogRepository.Baris.Cabang), 50);
        _log.Kolom("Aktivitas", nameof(LogRepository.Baris.Teks));

        var kiri = Bantu.Tumpuk(Rakit.Baris(Rakit.Tombol("+ User Baru", async () => await UbahAsync(true), utama: true),
                                            Rakit.Tombol("Ubah / Ganti PIN", async () => await UbahAsync(false))), _user);
        var kanan = Bantu.Tumpuk(new StackPanel
        {
            Children =
            {
                Rakit.Judul("Matriks hak akses per peran", 15),
                Rakit.Teks("Klik sel untuk ubah · SPV = boleh setelah supervisor memasukkan PIN · berlaku di semua cabang (turun lewat sinkron).", 12, warna: Tema.Redup),
            },
        }, _matriks);
        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "User & Hak Akses", Content = new Border { Padding = new Thickness(10), Child = Bantu.DuaKolom(kiri, kanan, 520) } });
        tab.Items.Add(new TabItem { Header = "Log Aktivitas", Content = new Border { Padding = new Thickness(10), Child = _log } });
        Content = Rakit.Halaman("User & Hak Akses", null, tab, Status);
    }

    protected override async Task MuatAsync()
    {
        var repo = new PenggunaRepository(K.Db);
        _user.ItemsSource = await repo.DaftarAsync();
        var sel = await repo.MatriksAsync();
        _matriks.ItemsSource = sel.GroupBy(s => (s.IzinKode, s.IzinNama)).Select(g => new BarisMatriks
        {
            IzinKode = g.Key.IzinKode, IzinNama = g.Key.IzinNama, Mode = g.ToDictionary(x => x.PeranKode, x => x.Mode),
            SaatUbah = async (peran, izin, mode) => await Aman(async () => await repo.UbahIzinAsync(peran, izin, Pengguna.ParseMode(mode), K.Pengguna.Id),
                                                         $"Hak akses {peran} · {izin} = {mode}"),
        }).ToList();
        _log.ItemsSource = await new LogRepository(K.Db).TerakhirAsync(K.FilterCabang, 300);
    }

    private async Task UbahAsync(bool baru)
    {
        var u = baru ? new PenggunaRepository.BarisUser { Aktif = true, PeranKode = "KASIR" } : _user.SelectedItem as PenggunaRepository.BarisUser;
        if (u is null) return;
        var peranDaftar = await new PenggunaRepository(K.Db).PeranAsync();
        var username = Rakit.Kotak(u.Username); var nama = Rakit.Kotak(u.Nama);
        var peran = Rakit.Combo(peranDaftar, tampil: nameof(Pilihan.Nama)); peran.SelectedItem = peranDaftar.FirstOrDefault(p => p.Kode == u.PeranKode);
        // Termasuk "PST · Kantor Pusat Surabaya" supaya admin/staf kantor pusat bisa dibuat (selain Owner wajib punya cabang).
        var daftarCabang = new[] { new Pilihan { Nama = "Semua (Owner)" } }
            .Concat((await new OrganisasiRepository(K.Db).CabangAsync(termasukPusat: true)).Select(c => new Pilihan { Id = c.Id, Kode = c.Kode, Nama = $"{c.Kode} · {c.Nama}" }))
            .ToList();
        var cabang = Rakit.Combo(daftarCabang, tampil: nameof(Pilihan.Nama));
        cabang.SelectedItem = daftarCabang.FirstOrDefault(c => c.Id == u.CabangId) ?? daftarCabang[u.CabangId is null ? 0 : 1];
        var pin = Rakit.Pin(); var pin2 = Rakit.Pin();
        var aktif = Rakit.Cek("Aktif", u.Aktif);
        var sp = Rakit.Form(Rakit.Isian("Username (untuk login)", username, 200), Rakit.Isian("Nama tampil", nama, 230), Rakit.Isian("Peran", peran, 200),
            Rakit.Isian("Cabang", cabang, 230), Rakit.Isian(baru ? "PIN (4–8 angka)" : "PIN baru (kosong = tidak diganti)", pin, 200), Rakit.Isian("Ulangi PIN", pin2, 230), aktif);
        var w = Dialog.Jendela(Jendela, baru ? "User Baru" : "Ubah User", sp, 520, () =>
        {
            if (pin.Password != pin2.Password) { Dialog.Error(null, "PIN tidak sama"); return false; }
            return true;
        });
        if (w.ShowDialog() != true) return;
        await Aman(async () =>
        {
            var cab = (cabang.SelectedItem as Pilihan)?.Id is { } c && c != Guid.Empty ? c : (Guid?)null;
            await new PenggunaRepository(K.Db).SimpanAsync(baru ? null : u.Id, username.Text, nama.Text, (peran.SelectedItem as Pilihan)?.Kode ?? "KASIR",
                cab, aktif.IsChecked == true, string.IsNullOrEmpty(pin.Password) ? null : pin.Password, K.Pengguna.Id);
            await MuatAsync();
        }, "User tersimpan. Berlaku di toko setelah sinkron.");
    }
}

/// <summary>Pengaturan (mockup BO-Pengaturan): toko &amp; pajak, nota, aturan penjualan, alamat per cabang, status sinkron.</summary>
public sealed class PengaturanHalaman : HalamanDasar
{
    private readonly TextBox _nama = Rakit.Kotak(), _npwp = Rakit.Kotak(), _ppn = Rakit.Kotak(null, double.NaN, true), _bulat = Rakit.Kotak(null, double.NaN, true),
                             _kakiStruk = Rakit.Kotak(), _kakiFaktur = Rakit.Kotak(), _rekening = Rakit.Kotak();
    private readonly CheckBox _pkp = Rakit.Cek("Toko PKP (PPN dihitung & dicetak)"), _hpp = Rakit.Cek("Tolak penjualan di bawah HPP"),
                              _minus = Rakit.Cek("Tolak stok minus"), _limit = Rakit.Cek("Batas kredit pelanggan wajib");
    private readonly StackPanel _cabang = new();
    private readonly Dictionary<Guid, (TextBox Alamat, TextBox Telp)> _perCabang = new();

    public PengaturanHalaman(KonteksBo k) : base(k)
    {
        foreach (var t in new[] { _kakiStruk, _kakiFaktur }) { t.Height = 52; t.TextWrapping = TextWrapping.Wrap; t.AcceptsReturn = false; }
        var toko = Rakit.Kartu(new StackPanel
        {
            Children =
            {
                Rakit.Judul("Toko & pajak", 15),
                Rakit.Form(Rakit.Isian("Nama toko (kop nota)", _nama, 300), Rakit.Isian("NPWP", _npwp, 220), Rakit.Isian("Tarif PPN %", _ppn, 100),
                           Rakit.Isian("Bulatkan total kasir ke (Rp, 0 = tidak)", _bulat, 230)),
                _pkp,
            },
        });
        var nota = Rakit.Kartu(new StackPanel
        {
            Children =
            {
                Rakit.Judul("Nota & faktur", 15),
                Rakit.Label("Catatan kaki struk kasir"), _kakiStruk,
                Rakit.Label("Catatan kaki faktur"), _kakiFaktur,
                Rakit.Label("Rekening pembayaran transfer (dicetak di faktur)"), _rekening,
            },
        });
        var aturan = Rakit.Kartu(new StackPanel { Children = { Rakit.Judul("Aturan penjualan", 15), _hpp, _minus, _limit } });
        var cab = Rakit.Kartu(new StackPanel { Children = { Rakit.Judul("Alamat & telp per cabang (kop nota)", 15), _cabang } });
        var info = Rakit.Kartu(new StackPanel
        {
            Children =
            {
                Rakit.Judul("Sinkron & backup", 15),
                Rakit.Teks("Sinkron berjalan otomatis di PC belakang setiap toko (layanan PosToko Sync, tiap 15 detik saat internet ada). " +
                           "Backup VPS harian jam 02.00 ke Synology (lihat README Tutorial C7). Pengaturan di halaman ini turun ke toko lewat sinkron.", 12.5),
                Rakit.Teks(k.PusatDiServerToko ? $"⚠ Masa uji: BO Pusat ini tersambung ke server toko {k.ServerCabang}, belum ke VPS." : "", 12.5, true, Tema.Merah),
            },
        });
        var simpan = Rakit.Tombol("Simpan Pengaturan", async () => await SimpanAsync(), utama: true);
        var isi = new StackPanel { Children = { toko, nota, aturan, cab, info } };
        Content = Rakit.Halaman("Pengaturan", simpan, new ScrollViewer { Content = isi, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, Status);
    }

    protected override async Task MuatAsync()
    {
        var repo = new PengaturanRepository(K.Db);
        var p = await repo.SemuaAsync(null);
        string T(string kunci, string d = "") => PengaturanRepository.Teks(p, kunci, d);
        _nama.Text = T("nama_toko"); _npwp.Text = T("npwp"); _ppn.Text = T("ppn_persen", "11"); _bulat.Text = T("pembulatan_total", "0");
        _kakiStruk.Text = T("catatan_kaki_struk"); _kakiFaktur.Text = T("catatan_kaki_faktur"); _rekening.Text = T("rekening_bank");
        _pkp.IsChecked = PengaturanRepository.Bool(p, "pkp", true);
        _hpp.IsChecked = !PengaturanRepository.Bool(p, "boleh_jual_dibawah_hpp", false);
        _minus.IsChecked = !PengaturanRepository.Bool(p, "stok_boleh_minus", false);
        _limit.IsChecked = PengaturanRepository.Bool(p, "limit_kredit_wajib", true);
        _cabang.Children.Clear(); _perCabang.Clear();
        foreach (var c in K.Cabang)
        {
            var pc = await repo.SemuaAsync(c.Id);
            var alamat = Rakit.Kotak(PengaturanRepository.Teks(pc, "alamat_toko")); var telp = Rakit.Kotak(PengaturanRepository.Teks(pc, "telp_toko"));
            _perCabang[c.Id] = (alamat, telp);
            _cabang.Children.Add(Rakit.Form(Rakit.Isian("Cabang", Rakit.Teks($"{c.Kode} · {c.Nama}", 13, true), 200),
                                            Rakit.Isian("Alamat (… , Kota)", alamat, 420), Rakit.Isian("Telp / WA", telp, 180)));
        }
    }

    private async Task SimpanAsync()
    {
        await Aman(async () =>
        {
            var repo = new PengaturanRepository(K.Db);
            var id = K.Pengguna.Id;
            if (!Angka.TryParse(_ppn.Text, out var ppn) || ppn < 0) throw new AturanBisnisException("Tarif PPN tidak valid");
            if (!Angka.TryParse(_bulat.Text, out var bulat) || bulat < 0) throw new AturanBisnisException("Pembulatan tidak valid");
            await repo.SimpanAsync("nama_toko", null, _nama.Text.Trim(), id);
            await repo.SimpanAsync("npwp", null, _npwp.Text.Trim(), id);
            await repo.SimpanAsync("ppn_persen", null, ppn, id);
            await repo.SimpanAsync("pembulatan_total", null, bulat, id);
            await repo.SimpanAsync("pkp", null, _pkp.IsChecked == true, id);
            await repo.SimpanAsync("catatan_kaki_struk", null, _kakiStruk.Text.Trim(), id);
            await repo.SimpanAsync("catatan_kaki_faktur", null, _kakiFaktur.Text.Trim(), id);
            await repo.SimpanAsync("rekening_bank", null, _rekening.Text.Trim(), id);
            await repo.SimpanAsync("boleh_jual_dibawah_hpp", null, _hpp.IsChecked != true, id);
            await repo.SimpanAsync("stok_boleh_minus", null, _minus.IsChecked != true, id);
            await repo.SimpanAsync("limit_kredit_wajib", null, _limit.IsChecked == true, id);
            foreach (var (c, (alamat, telp)) in _perCabang)
            {
                await repo.SimpanAsync("alamat_toko", c, alamat.Text.Trim(), id);
                await repo.SimpanAsync("telp_toko", c, telp.Text.Trim(), id);
            }
            await new LogRepository(K.Db).CatatAsync(id, null, "PST", "UBAH_PENGATURAN", null);
            await K.MuatPengaturanAsync();
        }, "Pengaturan tersimpan. Berlaku di toko setelah sinkron (kasir: login ulang).");
    }
}
