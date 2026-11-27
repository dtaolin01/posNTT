# PosToko — Aplikasi Kasir & Back Office (Betun · Kupang · Surabaya)

Aplikasi desktop Windows untuk toko eceran + grosir dengan **banyak satuan** (KLG / CRT / DZ),
**banyak cabang**, dan kantor pusat di Surabaya. Tampilan mengikuti mockup di canvas
"Mockup Aplikasi Kasir & Back Office".

| Bagian | Teknologi |
|---|---|
| Bahasa | C# .NET 10 (LTS) |
| Tampilan | WPF (Windows) |
| Database | PostgreSQL 16 ke atas (sama di toko & VPS) |
| Server pusat | VPS Ubuntu (Rumahweb / Hostinger) |

---

## 1. Gambaran sistem

```
  BETUN (toko)                 KUPANG (toko)
  Kasir ─┐                     Kasir ─┐
  Back office ─┤ LAN           Back office ─┤ LAN
  Server toko (PostgreSQL)     Server toko (PostgreSQL)
  + PosToko.Sync               + PosToko.Sync
        │                            │
        └──── internet ──► VPS (PostgreSQL pusat) ◄──┘
                               │
                    SURABAYA: Back office (lihat semua cabang)
                    Synology: backup harian
```

* Kasir **tidak bergantung internet** — hanya ke server toko lewat LAN.
* `PosToko.Sync` di server toko mengirim transaksi ke VPS dan mengambil data master dari VPS.
* **Aturan kepemilikan** (kunci supaya sinkron tidak bentrok): setiap baris hanya boleh diubah oleh
  cabang pemiliknya (kolom `cabang_asal`).
  * Data master (barang, harga, user, gudang) = milik `PST` → diubah dari back office yang tersambung ke **VPS**.
  * Transaksi (nota, stok, mutasi) = milik cabang yang membuatnya (`BTN`, `KPG`).
  * Mutasi antar cabang: pengirim membuat `mutasi`, penerima membuat `mutasi_terima`.

## 2. Isi folder

```
database/
  01_schema.sql              semua tabel (lihat komentar di dalamnya)
  02_functions.sql           posting stok, HPP, nomor dokumen, harga, view laporan, notifikasi
  03_roles.sql               user database: app_kasir, app_backoffice, app_sync
  04_seed_referensi.sql      satuan, level harga, peran & izin  (jalankan di SEMUA server)
  05_seed_pusat.sql          cabang, gudang, user, contoh barang & harga (HANYA di VPS)
  06_contoh_saldo_awal_toko.sql  contoh stok awal (di server toko, setelah sinkron pertama)
  99_uji_coba.sql            uji alur mockup di satu database percobaan
  uji_sinkron.py             uji sinkron 3 database (vps, btn, kpg)
src/
  PosToko.Core/        aturan bisnis murni: satuan, harga, total nota, PPN, terbilang  ← MULAI BELAJAR DI SINI
  PosToko.Data/        akses PostgreSQL (Npgsql + Dapper)
  PosToko.Printing/    struk thermal ESC/POS, buka laci, kirim ke printer Windows
  PosToko.Kasir/       aplikasi kasir (WPF)
  PosToko.BackOffice/  aplikasi back office (WPF)
  PosToko.Sync/        layanan sinkron toko <-> VPS (Windows Service)
tests/
  PosToko.Core.Tests/  tes otomatis dengan angka yang sama dengan mockup
```

## 3. Status kerangka

| Bagian | Status |
|---|---|
| Skema database lengkap (semua modul di mockup) | ✅ selesai, **sudah diuji** di PostgreSQL 16 (`99_uji_coba.sql`) |
| Posting stok, HPP rata-rata, multi-satuan, harga cabang & bertingkat | ✅ di database, sudah diuji |
| Cek stok kurang, jual di bawah HPP, bayar kurang, limit kredit | ✅ di database, sudah diuji |
| Mutasi antar cabang (kirim di Betun, terima di Kupang) | ✅ sudah diuji lewat sinkron |
| Algoritma sinkron toko ↔ VPS | ✅ sudah diuji (`uji_sinkron.py`); versi C# di `PosToko.Sync` |
| Core: harga, satuan, total & PPN, kembalian, terbilang + tes | ✅ ditulis |
| Kasir: scan barcode/kode, F3 qty, F9 satuan, Del, F12 bayar, simpan, cetak struk | ✅ ditulis |
| Kasir: login & buka shift, cari barang F2, tunda nota, diskon PIN SPV, tutup shift | ⏳ berikutnya |
| Back office: menu samping + halaman Barang & Harga | ✅ ditulis |
| Back office: form barang, faktur, penerimaan, mutasi, opname, laporan, user | ⏳ berikutnya (mockup sudah ada) |

> **Penting:** kode C# ditulis tanpa bisa di-compile di lingkungan saya (tidak ada .NET SDK).
> Bagian database & sinkron sudah benar-benar dijalankan dan diuji. Saat pertama kali
> `dotnet build`, mungkin ada error kecil (salah ketik/namespace) — perbaiki sesuai pesan errornya.

## 4. Cara menjalankan (komputer percobaan)

1. Pasang **.NET 10 SDK** dan **Visual Studio 2022/2026 Community** (centang *.NET desktop development*).
2. Pasang **PostgreSQL** (installer Windows resmi), buat database `postoko`.
3. Jalankan SQL (pakai pgAdmin atau `psql`):
   ```
   psql -U postgres -d postoko -f database/01_schema.sql
   psql -U postgres -d postoko -f database/02_functions.sql
   psql -U postgres -d postoko -f database/03_roles.sql
   psql -U postgres -d postoko -f database/04_seed_referensi.sql
   psql -U postgres -d postoko -f database/05_seed_pusat.sql
   psql -U postgres -d postoko -v cabang=BTN -f database/06_contoh_saldo_awal_toko.sql
   ```
4. Ambil ID untuk `appsettings.json` kasir:
   ```sql
   SELECT c.id AS cabang_id, g.id AS gudang_id, t.id AS terminal_id
     FROM pos.cabang c JOIN pos.gudang g ON g.cabang_id = c.id JOIN pos.terminal t ON t.cabang_id = c.id
    WHERE c.kode = 'BTN';
   ```
5. Isi `src/PosToko.Kasir/appsettings.json` (connection string + ID di atas + nama printer).
6. `dotnet test` → semua tes Core harus hijau.
7. Jalankan kasir: `dotnet run --project src/PosToko.Kasir`. Coba scan `8991234500042`
   (barcode karton cat) → masuk 1 CRT Rp 375.000. Tekan **F9** → berganti DZ/KLG.

## 5. Pemasangan sungguhan

| Tempat | Yang dipasang | File SQL |
|---|---|---|
| VPS (Ubuntu) | PostgreSQL | 01, 02, 03, 04, 05 |
| Server toko Betun / Kupang (Windows) | PostgreSQL + PosToko.Sync (Windows Service) | 01, 02, 03, 04 → jalankan Sync sekali → 06 atau impor stok awal |
| PC kasir | Kasir.exe | — |
| PC admin toko & Surabaya | BackOffice.exe | — |

Keamanan VPS: buka port 5432 **hanya** untuk IP toko & kantor (firewall `ufw`), wajib SSL,
ganti semua password di `03_roles.sql`, backup harian `pg_dump` ke Synology.

## 6. Urutan belajar yang disarankan

1. `database/01_schema.sql` — pahami tabel `barang`, `barang_satuan`, `harga_jual`, `stok`, `penjualan`.
2. `database/02_functions.sql` — `fn_posting_stok` & `fn_selesaikan_penjualan` (jantung sistem).
3. Jalankan `99_uji_coba.sql`, lihat hasilnya, lalu ubah angkanya dan coba lagi.
4. `src/PosToko.Core/Models/Nota.cs` + `tests/.../NotaTests.cs` — logika total & PPN.
5. `src/PosToko.Data/PenjualanRepository.cs` — cara nota disimpan dalam satu transaksi.
6. `src/PosToko.Kasir/ViewModels/PenjualanViewModel.cs` — apa yang terjadi saat scan & tombol F ditekan.
7. `src/PosToko.Sync/Sinkronisasi.cs` + `database/uji_sinkron.py` — cara data sampai ke Surabaya.

## 7. Struktur data inti (ERD ringkas)

```mermaid
erDiagram
  cabang ||--o{ gudang : punya
  gudang ||--o{ stok : menyimpan
  barang ||--o{ barang_satuan : "KLG/CRT/DZ"
  barang ||--o{ harga_jual : "per satuan, level, cabang"
  barang ||--o{ stok : ""
  stok ||--o{ stok_kartu : "riwayat"
  pelanggan ||--o{ penjualan : ""
  penjualan ||--o{ penjualan_detail : ""
  penjualan ||--o{ penjualan_bayar : ""
  supplier ||--o{ pembelian : ""
  pembelian ||--o{ pembelian_detail : ""
  mutasi ||--o{ mutasi_detail : ""
  mutasi ||--o| mutasi_terima : "dibuat penerima"
  pembayaran ||--o{ pembayaran_alokasi : "lunasi faktur"
```

Aturan emas:
* **Stok selalu dalam satuan dasar.** 1 CRT = 4 KLG hanya konversi.
* **Stok hanya berubah lewat `fn_posting_stok`** → kartu stok selalu cocok dengan saldo.
* **Tidak ada DELETE.** Data dihapus dengan mengisi `dihapus_pada`; nota dibatalkan dengan status `BATAL`.
