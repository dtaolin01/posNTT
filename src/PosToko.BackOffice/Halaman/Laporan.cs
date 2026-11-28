using System.Windows;
using System.Windows.Controls;
using PosToko.Core;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Printing;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>
/// Laporan (mockup BO-Laporan). Toko: tanpa laba/HPP. Pusat: + Laba Rugi, Nilai Persediaan, Hutang Supplier.
/// Semua tabel bisa diekspor CSV (dibuka di Excel), laporan teks bisa dicetak.
/// </summary>
public sealed class LaporanHalaman : HalamanDasar
{
    private sealed record Jenis(string Kelompok, string Nama, bool HanyaPusat, Func<LaporanHalaman, Task> Jalankan);

    private static readonly Jenis[] Semua =
    [
        new("PENJUALAN", "Laporan Harian", false, h => h.HarianAsync()),
        new("PENJUALAN", "Penjualan per Barang", false, h => h.PerBarangAsync()),
        new("PENJUALAN", "Shift Kasir & Selisih", false, h => h.ShiftAsync()),
        new("PENJUALAN", "Laba Rugi", true, h => h.LabaRugiAsync()),
        new("STOK", "Saldo Stok", false, h => h.StokAsync(false)),
        new("STOK", "Stok Menipis", false, h => h.StokAsync(true)),
        new("STOK", "Nilai Persediaan", true, h => h.NilaiAsync()),
        new("KEUANGAN", "Umur Piutang", false, h => h.PiutangAsync()),
        new("KEUANGAN", "Hutang Supplier", true, h => h.HutangAsync()),
    ];

    private readonly ListBox _jenis = new() { Width = 220, FontSize = 13.5 };
    private readonly DatePicker _dari = Rakit.Tanggal(new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1)), _sampai = Rakit.Tanggal();
    private readonly ContentControl _hasil = new();
    private readonly TextBlock _judul = Rakit.Judul("", 16);
    private DataGrid? _grid;
    private List<string>? _teks;

    public LaporanHalaman(KonteksBo k) : base(k)
    {
        foreach (var j in Semua.Where(j => !j.HanyaPusat || k.BolehLihatHpp))
            _jenis.Items.Add(new ListBoxItem { Content = $"{j.Nama}", Tag = j, Padding = new Thickness(8, 6, 8, 6), ToolTip = j.Kelompok });
        _jenis.SelectionChanged += async (_, _) => await TampilkanAsync();
        var alat = Rakit.Baris(Rakit.Teks("Dari "), _dari, Rakit.Teks(" s/d "), _sampai, Rakit.Tombol("Tampilkan", async () => await TampilkanAsync(), utama: true),
                               Rakit.Tombol("Cetak", Cetak), Rakit.Tombol("Ekspor CSV (Excel)", () => { if (_grid is not null) Bantu.EksporCsv(Jendela, _judul.Text, _grid); }));
        var kanan = Bantu.Tumpuk(new StackPanel { Children = { alat, _judul } }, _hasil);
        var d = new DockPanel();
        var kiri = Rakit.Kartu(_jenis, 6);
        kiri.Margin = new Thickness(0, 0, 14, 0);
        DockPanel.SetDock(kiri, Dock.Left);
        d.Children.Add(kiri); d.Children.Add(kanan);
        Content = Rakit.Halaman("Laporan", null, d, Status);
        Loaded += (_, _) => { if (_jenis.SelectedIndex < 0) _jenis.SelectedIndex = 0; };
    }

    private DateTime Dari => _dari.SelectedDate ?? DateTime.Today;
    private DateTime Sampai => _sampai.SelectedDate ?? DateTime.Today;
    private string Periode => Dari.Date == Sampai.Date ? Dari.ToString("dd MMM yyyy", Format.Indonesia) : $"{Dari:dd MMM yyyy} – {Sampai:dd MMM yyyy}";

    protected override Task MuatAsync() => TampilkanAsync();

    private async Task TampilkanAsync()
    {
        if ((_jenis.SelectedItem as ListBoxItem)?.Tag is not Jenis j) return;
        _grid = null; _teks = null;
        _judul.Text = $"{j.Nama} · {Periode} · {NamaCabang(K.FilterCabang)}";
        await Aman(() => j.Jalankan(this));
    }

    private DataGrid Grid()
    {
        _grid = Rakit.Tabel();
        _hasil.Content = _grid;
        return _grid;
    }

    private void Teks(List<string> baris)
    {
        _teks = baris;
        _hasil.Content = new TextBox
        {
            Text = DokumenTeks.Gabung(baris), FontFamily = Tema.Mono, FontSize = 13, IsReadOnly = true, Padding = new Thickness(14),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderBrush = Tema.Garis,
        };
    }

    private void Cetak()
    {
        var baris = _teks;
        if (baris is null && _grid?.ItemsSource is System.Collections.IEnumerable isi)
        {
            var kolom = _grid.Columns.OfType<DataGridBoundColumn>().ToList();
            baris = [_judul.Text, new string('=', 80), string.Join(" | ", kolom.Select(c => c.Header))];
            foreach (var r in isi)
                baris.Add(string.Join(" | ", kolom.Select(c =>
                {
                    var p = (c.Binding as System.Windows.Data.Binding)?.Path.Path;
                    var v = p is null ? null : r?.GetType().GetProperty(p)?.GetValue(r);
                    return v is decimal d ? Format.Angka(d) : v is DateTime t ? t.ToString("dd-MM-yy") : v?.ToString() ?? "";
                })));
        }
        if (baris is not null) PratinjauWindow.Tampil(Jendela, _judul.Text, baris, new PengaturanPrinter { FakturDotMatrix = false, NamaPrinterFaktur = "" });
    }

    // ------------------------------------------------------------------ laporan

    private async Task HarianAsync()
    {
        var cabang = K.FilterCabang ?? CabangWajib();
        var o = new List<string>();
        for (var t = Dari.Date; t <= Sampai.Date; t = t.AddDays(1))
        {
            var h = await new LaporanRepository(K.Db).HarianAsync(cabang, t);
            o.Add($"LAPORAN HARIAN {NamaCabang(cabang).ToUpperInvariant()} — {t:dddd, dd MMMM yyyy}".Replace(t.ToString("dddd"), t.ToString("dddd", Format.Indonesia)));
            o.Add(new string('=', 64));
            void B(string a, decimal v) => o.Add(Teks2.KiriKanan(a, Format.Angka(v), 64));
            o.Add(Teks2.KiriKanan("Nota kasir", h.NotaKasir.ToString(), 64)); B("  Omzet kasir", h.OmzetKasir);
            o.Add(Teks2.KiriKanan("Faktur grosir", h.Faktur.ToString(), 64)); B("  Omzet faktur", h.OmzetFaktur);
            B("TOTAL OMZET", h.Omzet);
            if (h.Batal > 0) o.Add(Teks2.KiriKanan("Nota/faktur batal", h.Batal.ToString(), 64));
            B("Retur penjualan", h.Retur);
            o.Add(""); o.Add("PENERIMAAN UANG PENJUALAN");
            foreach (var (m, j) in h.PerMetode) B("  " + Core.Models.Pembayaran.NamaMetode(m), j);
            B("  Penjualan kredit (piutang baru)", h.PiutangBaru);
            B("Terima pembayaran piutang", h.TerimaPiutang);
            o.Add(""); B("Kas masuk", h.KasMasuk); B("Kas keluar (biaya)", h.KasKeluar);
            var shift = await new ShiftRepository(K.Db, K.TokoAtauKosong).DaftarAsync(cabang, t);
            if (shift.Count > 0)
            {
                o.Add(""); o.Add("SHIFT KASIR");
                foreach (var s in shift)
                {
                    var r = await new ShiftRepository(K.Db, K.TokoAtauKosong).RingkasanAsync(s.Id);
                    o.Add($"  {s.Terminal} {s.NamaShift,-8} {s.Kasir,-12} {s.Jam,-15} nota {r.JumlahNota,3}  " +
                          (r.Selisih is { } sel ? $"selisih {Format.Angka(sel)}" : "belum ditutup"));
                }
            }
            o.Add(""); o.Add("");
        }
        Teks(o);
    }

    private async Task PerBarangAsync()
    {
        var g = Grid();
        g.Kolom("Kode", nameof(LaporanRepository.PerBarang.Kode), 110);
        g.Kolom("Barang", nameof(LaporanRepository.PerBarang.Nama));
        g.Kolom("Qty (sat. dasar)", nameof(LaporanRepository.PerBarang.QtyTeks), 130, true);
        if (K.FilterCabang is null) { g.Kolom("BTN", nameof(LaporanRepository.PerBarang.OmzetBtn), 110, true, format: "#,0"); g.Kolom("KPG", nameof(LaporanRepository.PerBarang.OmzetKpg), 110, true, format: "#,0"); }
        g.Kolom("Omzet", nameof(LaporanRepository.PerBarang.Omzet), 130, true, format: "#,0");
        if (K.BolehLihatHpp) g.Kolom("Laba kotor", nameof(LaporanRepository.PerBarang.Laba), 130, true, format: "#,0");
        var d = await new LaporanRepository(K.Db).PenjualanPerBarangAsync(Dari, Sampai, K.FilterCabang, K.BolehLihatHpp);
        g.ItemsSource = d;
        Status.Pesan($"{d.Count} barang · omzet {Format.Rupiah(d.Sum(x => x.Omzet))}" + (K.BolehLihatHpp ? $" · laba kotor {Format.Rupiah(d.Sum(x => x.Laba))}" : ""));
    }

    private sealed class BarisShift
    {
        public DateTime Tanggal { get; set; }
        public string Kasir { get; set; } = "";
        public string Shift { get; set; } = "";
        public string Jam { get; set; } = "";
        public int Nota { get; set; }
        public decimal Penjualan { get; set; }
        public decimal Seharusnya { get; set; }
        public decimal? Fisik { get; set; }
        public decimal? Selisih { get; set; }
    }

    private async Task ShiftAsync()
    {
        var cabang = K.FilterCabang ?? CabangWajib();
        var g = Grid();
        g.Kolom("Tanggal", nameof(BarisShift.Tanggal), 90, format: "dd-MM-yy");
        g.Kolom("Kasir", nameof(BarisShift.Kasir), 120);
        g.Kolom("Shift", nameof(BarisShift.Shift), 80);
        g.Kolom("Jam", nameof(BarisShift.Jam), 110);
        g.Kolom("Nota", nameof(BarisShift.Nota), 60, true);
        g.Kolom("Penjualan", nameof(BarisShift.Penjualan), 120, true, format: "#,0");
        g.Kolom("Seharusnya di laci", nameof(BarisShift.Seharusnya), 140, true, format: "#,0");
        g.Kolom("Uang fisik", nameof(BarisShift.Fisik), 120, true, format: "#,0");
        g.Kolom("Selisih", nameof(BarisShift.Selisih), 110, true, format: "#,0");
        var hasil = new List<BarisShift>();
        var repo = new ShiftRepository(K.Db, K.TokoAtauKosong);
        for (var t = Dari.Date; t <= Sampai.Date; t = t.AddDays(1))
            foreach (var s in await repo.DaftarAsync(cabang, t))
            {
                var r = await repo.RingkasanAsync(s.Id);
                hasil.Add(new BarisShift { Tanggal = t, Kasir = s.Kasir, Shift = s.NamaShift, Jam = s.Jam, Nota = r.JumlahNota, Penjualan = r.PenjualanBersih,
                                           Seharusnya = r.SeharusnyaDiLaci, Fisik = r.UangFisik, Selisih = r.Selisih });
            }
        g.ItemsSource = hasil;
        Status.Pesan($"{hasil.Count} shift · total selisih {Format.Rupiah(hasil.Sum(h => h.Selisih ?? 0))}");
    }

    private async Task LabaRugiAsync()
    {
        var lr = await new LaporanRepository(K.Db).LabaRugiAsync(Dari, Sampai, K.FilterCabang);
        const int L = 64;
        var o = new List<string> { $"LAPORAN LABA RUGI — {NamaCabang(K.FilterCabang).ToUpperInvariant()}", $"Periode {Periode}", new string('=', L) };
        void B(string a, decimal v, bool garis = false) { if (garis) o.Add(Teks2.Kanan(new string('-', 18), L)); o.Add(Teks2.KiriKanan(a, Format.Angka(v), L)); }
        B("Penjualan (tanpa PPN)", lr.PenjualanKotor);
        B("Retur penjualan", -lr.Retur);
        B("PENJUALAN BERSIH", lr.PenjualanBersih, true);
        o.Add("");
        B("HPP barang terjual", lr.Hpp);
        B("HPP barang retur (kembali ke stok)", -lr.HppRetur);
        B("HPP BERSIH", lr.HppBersih, true);
        o.Add("");
        B($"LABA KOTOR  (margin {lr.MarginKotorPersen:0.#}%)", lr.LabaKotor);
        o.Add("");
        B("Selisih stok opname", lr.SelisihStok);
        B("Barang rusak/hilang di perjalanan (mutasi)", lr.SelisihMutasi);
        o.Add(""); o.Add("BIAYA OPERASIONAL (kas keluar)");
        foreach (var (k, v) in lr.Biaya) B("  " + k, -v);
        B("Total biaya", -lr.TotalBiaya, true);
        o.Add(new string('=', L));
        B("LABA BERSIH", lr.LabaBersih);
        o.Add(""); o.Add("Catatan: HPP memakai rata-rata bergerak per cabang. Setoran ke bank / pusat tidak dihitung sebagai biaya.");
        Teks(o);
    }

    private async Task StokAsync(bool menipis)
    {
        var g = Grid();
        g.Kolom("Kode", nameof(LaporanRepository.BarisStok.Kode), 110);
        g.Kolom("Nama", nameof(LaporanRepository.BarisStok.Nama));
        g.Kolom("Cabang", nameof(LaporanRepository.BarisStok.Cabang), 70);
        g.Kolom("Qty (sat. dasar)", nameof(LaporanRepository.BarisStok.Qty), 120, true, format: "#,0.###");
        g.Kolom("Stok", nameof(LaporanRepository.BarisStok.StokTeks), 150, true);
        var d = await new LaporanRepository(K.Db).StokAsync(K.FilterCabang, null, menipis);
        g.ItemsSource = d;
        Status.Pesan($"{d.Count} baris");
    }

    private async Task NilaiAsync()
    {
        var g = Grid();
        g.Kolom("Cabang", nameof(LaporanRepository.NilaiPersediaan.Cabang), 100);
        g.Kolom("Jumlah barang ada stok", nameof(LaporanRepository.NilaiPersediaan.JumlahBarang), 180, true);
        g.Kolom("Nilai persediaan (HPP)", nameof(LaporanRepository.NilaiPersediaan.Nilai), 200, true, format: "#,0");
        var d = await new LaporanRepository(K.Db).NilaiPersediaanAsync();
        g.ItemsSource = d;
        Status.Pesan($"Total nilai persediaan {Format.Rupiah(d.Sum(x => x.Nilai))} (per hari ini)");
    }

    private async Task PiutangAsync()
    {
        var g = Grid();
        g.Kolom("Pelanggan", nameof(PelangganRepository.BarisPiutang.Pelanggan));
        g.Kolom("Faktur", nameof(PelangganRepository.BarisPiutang.No), 160);
        g.Kolom("Cab", nameof(PelangganRepository.BarisPiutang.Cabang), 50);
        g.Kolom("Tanggal", nameof(PelangganRepository.BarisPiutang.Tanggal), 90, format: "dd-MM-yy");
        g.Kolom("Jatuh tempo", nameof(PelangganRepository.BarisPiutang.JatuhTempoTeks), 100);
        g.Kolom("Total", nameof(PelangganRepository.BarisPiutang.Total), 110, true, format: "#,0");
        g.Kolom("Sisa", nameof(PelangganRepository.BarisPiutang.Sisa), 110, true, format: "#,0");
        g.Kolom("Lewat (hari)", nameof(PelangganRepository.BarisPiutang.HariLewat), 90, true);
        var d = await new PelangganRepository(K.Db).PiutangAsync(null, K.FilterCabang);
        g.ItemsSource = d;
        var u = await new PelangganRepository(K.Db).UmurAsync(null, K.FilterCabang);
        Status.Pesan($"Total {Format.Rupiah(d.Sum(x => x.Sisa))} · belum jatuh tempo {Format.Angka(u.BelumJatuhTempo)} · 1–30 hr {Format.Angka(u.Hari1_30)} · " +
                     $"31–60 hr {Format.Angka(u.Hari31_60)} · >60 hr {Format.Angka(u.Lebih60)}");
    }

    private async Task HutangAsync()
    {
        var g = Grid();
        g.Kolom("Supplier", nameof(SupplierRepository.BarisHutang.Supplier));
        g.Kolom("Penerimaan", nameof(SupplierRepository.BarisHutang.No), 160);
        g.Kolom("Cab", nameof(SupplierRepository.BarisHutang.Cabang), 50);
        g.Kolom("Faktur supplier", nameof(SupplierRepository.BarisHutang.NoFakturSupplier), 130);
        g.Kolom("Jatuh tempo", nameof(SupplierRepository.BarisHutang.JatuhTempo), 100, format: "dd-MM-yy");
        g.Kolom("Total", nameof(SupplierRepository.BarisHutang.Total), 110, true, format: "#,0");
        g.Kolom("Sisa", nameof(SupplierRepository.BarisHutang.Sisa), 110, true, format: "#,0");
        g.Kolom("Lewat", nameof(SupplierRepository.BarisHutang.HariLewat), 70, true);
        var d = await new SupplierRepository(K.Db).HutangAsync(null);
        g.ItemsSource = d;
        Status.Pesan($"Total hutang {Format.Rupiah(d.Sum(x => x.Sisa))}");
    }
}
