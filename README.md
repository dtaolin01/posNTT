# PosToko — Aplikasi Kasir & Back Office (Betun · Kupang · Surabaya)

Aplikasi desktop Windows untuk toko eceran + grosir dengan **banyak satuan** (KLG / CRT / DZ),
**banyak cabang** (Betun, Kupang), dan kantor pusat di **Surabaya**. Tampilan mengikuti mockup di canvas
"Mockup Aplikasi Kasir & Back Office".

| Bagian | Teknologi |
|---|---|
| Bahasa | C# .NET 10 (LTS) |
| Tampilan | WPF (aplikasi Windows) |
| Database | PostgreSQL 18 (16 ke atas bisa) — sama di toko & VPS |
| Server pusat | VPS Ubuntu (Hostinger) |
| Installer | Inno Setup + skrip PowerShell (dibuat otomatis di GitHub Actions) |
| Tempat develop | MacBook (kode, tes, build exe) + Windows untuk mencoba tampilan |

**Mulai pasang di toko Kupang → [docs/PANDUAN-PASANG-KUPANG.md](docs/PANDUAN-PASANG-KUPANG.md)**

**Daftar isi**

1. [Gambaran sistem](#1-gambaran-sistem)
2. [Fitur & status](#2-fitur--status)
3. [Isi folder](#3-isi-folder)
4. [Tutorial A — Menyiapkan MacBook untuk develop](#tutorial-a--menyiapkan-macbook-untuk-develop)
5. [Tutorial B — Membuat .exe & installer](#tutorial-b--membuat-exe--installer)
6. [Tutorial C — Pemasangan VPS, toko, dan Surabaya](#tutorial-c--pemasangan-vps-toko-dan-surabaya)
7. [Tutorial D — Cara memakai aplikasi](#tutorial-d--cara-memakai-aplikasi)
8. [Masalah umum & solusinya](#masalah-umum--solusinya)
9. [Catatan teknis untuk belajar](#catatan-teknis-untuk-belajar)

---

## 1. Gambaran sistem

```
  BETUN                                        KUPANG
  ┌────────────────────────────────┐           ┌────────────────────────────────┐
  │ DEPAN 192.168.10.2 : Kasir.exe │           │ DEPAN 192.168.10.2 : Kasir.exe │
  │        │ kabel LAN             │           │        │ kabel LAN             │
  │ BELAKANG 192.168.10.1:         │           │ BELAKANG 192.168.10.1:         │
  │   PostgreSQL (server toko)     │           │   PostgreSQL (server toko)     │
  │   PosToko Sync (service)       │           │   PosToko Sync (service)       │
  │   BackOffice.exe (mode TOKO)   │           │   BackOffice.exe (mode TOKO)   │
  └───────────────┬────────────────┘           └───────────────┬────────────────┘
                  └──────── internet ──► VPS (PostgreSQL pusat) ◄┘
                                           │
                SURABAYA: BackOffice.exe (mode PUSAT) — lihat & atur semua cabang
                Synology : backup harian database VPS
```

| Lokasi | Komputer | Yang dipasang |
|---|---|---|
| Betun / Kupang | DEPAN (tanpa internet) | `Kasir.exe` + printer struk + laci + scanner |
| Betun / Kupang | BELAKANG (internet) | PostgreSQL + `PosToko.Sync.exe` (Windows Service) + `BackOffice.exe` mode TOKO + printer dot matrix + backup harian |
| Surabaya | PC kantor | `BackOffice.exe` mode PUSAT, tersambung ke VPS |
| Internet | VPS Ubuntu | PostgreSQL pusat |

**Pembagian Back Office**

| | BO Toko (Betun/Kupang) | BO Pusat (Surabaya) |
|---|---|---|
| Barang & harga | lihat saja | tambah / ubah barang, satuan, barcode, harga 3 level, harga per cabang, harga bertingkat |
| Faktur grosir + surat jalan, retur, terima piutang | ✓ cabangnya sendiri | lihat semua cabang; catat pembayaran transfer |
| Penerimaan barang (dari PO Pusat), mutasi kirim/terima, hitung opname | ✓ | lihat; **setujui opname** |
| PO ke supplier, supplier & hutang, bayar hutang | — | ✓ |
| HPP, harga beli, laba kotor, **laba rugi**, nilai persediaan | **ditolak database** | ✓ per cabang & gabungan |
| User, hak akses, pengaturan | — | ✓ |

**Aturan kepemilikan data** (kunci supaya sinkron tidak bentrok):
* Data master (barang, harga, user, hak akses, PO, persetujuan) milik `PST` → hanya diubah dari **BO Pusat**.
* Transaksi (nota, stok, faktur, mutasi, opname) milik cabang yang membuatnya (`BTN`, `KPG`).
* **Stok hanya bisa diubah di server cabangnya.** Server tahu identitasnya (`07_identitas_server.sql`), jadi VPS menolak
  mengubah stok Kupang. Persetujuan opname dari Owner turun ke toko lalu diposting di server toko.
* Kasir **tidak butuh internet**; ia hanya ke komputer belakang lewat LAN. Jam nota memakai jam komputer belakang.

---

## 2. Fitur & status

Semua fitur di bawah sudah dibuat, di-compile, dan logikanya dites otomatis dengan PostgreSQL 18
(`tests/`). Tampilan WPF di-compile tetapi **belum pernah dibuka di Windows** — uji pertama di Kupang
(docs/PANDUAN-PASANG-KUPANG.md bagian 4) adalah kesempatan pertama melihat layarnya.

| Aplikasi | Fitur | Status |
|---|---|---|
| **Kasir** | login PIN, buka shift + modal, lanjutkan shift yang belum ditutup | ✅ |
| | scan barcode satuan (kaleng/karton), `3*kode`, F2 cari (←→ satuan), F3 qty, F9 satuan | ✅ |
| | harga 3 level (Eceran/Grosir A/B), harga khusus cabang, harga bertingkat, F7 pelanggan | ✅ |
| | F4 diskon & Del hapus dengan **PIN supervisor**, F5 tunda / F6 panggil nota | ✅ |
| | bayar campur (tunai + debit/kredit/QRIS/transfer), nominal cepat, kredit/piutang + uang muka | ✅ |
| | struk thermal 80/58 mm + buka laci, Ctrl+P cetak ulang, F8 retur (uang kembali / potong piutang) | ✅ |
| | Ctrl+K kas laci, F11 tutup shift per pecahan + selisih + laporan shift | ✅ |
| | harga baru dari Pusat langsung terpakai (LISTEN `harga_berubah`) | ✅ |
| **BO Toko** | Beranda, Barang (lihat), Stok & kartu stok | ✅ |
| | Faktur grosir (harga + PPN 11%, diskon %, kredit, jatuh tempo) + cetak faktur & surat jalan | ✅ |
| | Pelanggan & piutang: umur piutang, kartu piutang, terima pembayaran FIFO + kwitansi | ✅ |
| | Penerimaan barang dari PO (tanpa melihat harga beli) + bukti terima | ✅ |
| | Mutasi kirim / terima (selisih per baris) + surat jalan mutasi | ✅ |
| | Stok opname (hitung campur satuan "11 CRT + 1 KLG"), ajukan ke Owner | ✅ |
| | Kas masuk / keluar, Laporan harian, penjualan per barang, shift & selisih kasir, umur piutang | ✅ |
| **BO Pusat** | semua di atas (lihat semua cabang) + master barang & harga + riwayat harga + HPP per cabang | ✅ |
| | supplier, PO + cetak PO, hutang & bayar hutang, setujui/tolak opname | ✅ |
| | laba rugi (penjualan − retur − HPP + selisih stok/mutasi − biaya), nilai persediaan | ✅ |
| | user & PIN, matriks hak akses (YA / SPV / TIDAK), log aktivitas, pengaturan toko/pajak/nota | ✅ |
| **Sync** | toko ↔ VPS tiap 15 detik, tahan internet putus, `kirim-master` untuk VPS baru | ✅ |
| **Installer** | PosToko-Setup.exe (3 jenis komputer), skrip server toko, kasir, IP LAN, backup harian | ✅ ditulis, belum dicoba di Windows |
| Menyusul | impor master barang dari POSX, cetak label barcode, export pajak (Coretax), pesanan penjualan (SO), retur pembelian, update otomatis | ⏳ |

---

## 3. Isi folder

```
database/                       SQL (diuji di PostgreSQL 18)
  01_schema.sql                 semua tabel
  02_functions.sql              posting stok, HPP, nomor dokumen, harga, PO, opname, persetujuan, view laporan
  03_roles.sql                  user database: app_kasir, app_bo_toko (tanpa HPP), app_backoffice, app_sync
  04_seed_referensi.sql         satuan, level harga, peran & izin           (SEMUA server)
  05_seed_pusat.sql             cabang, gudang, terminal, user + PIN awal    (HANYA sumber master)
  05b_contoh_barang.sql         contoh barang & harga (opsional)
  06_contoh_saldo_awal_toko.sql contoh stok awal (latihan)
  07_identitas_server.sql       identitas server: PST / BTN / KPG           (SEMUA server)
  08_impor_saldo_awal.sql       impor stok awal dari CSV (kode;qty;hpp)
  99_uji_coba.sql, uji_sinkron.py   uji manual dengan psql / Python
src/
  PosToko.Core/        aturan bisnis: satuan, harga, nota, PPN, diskon, PIN, terbilang, hitung shift
  PosToko.Data/        semua akses PostgreSQL (repository per modul)
  PosToko.Printing/    struk thermal ESC/POS, laci, dokumen dot matrix (faktur, SJ, PO, BPB, kwitansi, retur)
  PosToko.Ui/          tampilan bersama Kasir & BO: warna, dialog, pratinjau cetak
  PosToko.Kasir/       aplikasi kasir (WPF)
  PosToko.BackOffice/  aplikasi back office (WPF) mode TOKO / PUSAT
  PosToko.Sync/        layanan sinkron toko ↔ VPS
tests/
  PosToko.Core.Tests/  tes hitungan (tanpa database)
  PosToko.Data.Tests/  tes integrasi PostgreSQL: kasir, BO toko/pusat, hak akses, sinkron 3 database
installer/
  PosToko.iss          installer Inno Setup
  skrip/               Pasang-ServerToko.ps1, Pasang-Kasir.ps1, Atur-IpLan.ps1, Cadangkan.ps1
docs/PANDUAN-PASANG-KUPANG.md   langkah pasang komputer depan & belakang + daftar uji
.github/workflows/build-exe.yml tes (Ubuntu + PostgreSQL 18) lalu .exe + installer (Windows)
```

---

## Tutorial A — Menyiapkan MacBook untuk develop

> **Penting:** WPF (tampilan Kasir & Back Office) **hanya bisa dijalankan di Windows**.
> Di MacBook Anda bisa: menulis semua kode, menjalankan tes, menjalankan database & Sync, dan **membuat .exe**.
> Untuk *melihat & mencoba tampilan*, pakai Windows (Parallels di Mac, atau PC Windows di toko/kantor) — lihat langkah A9.

### A1. Pasang Homebrew (pengelola aplikasi untuk Mac)
Buka **Terminal**, tempel:
```bash
/bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"
```
Ikuti petunjuk di layar (termasuk 2 baris `echo ... >> ~/.zprofile` yang diminta di akhir).

### A2. Pasang .NET 10 SDK
```bash
brew install --cask dotnet-sdk
dotnet --version        # harus muncul 10.x.x
```
Jika yang terpasang bukan versi 10, unduh installer **.NET 10 SDK (macOS Arm64 untuk M1/M2/M3/M4)** dari
https://dotnet.microsoft.com/download lalu jalankan.

### A3. Pasang editor: Visual Studio Code
```bash
brew install --cask visual-studio-code
```
Buka VS Code → menu Extensions (ikon kotak di kiri) → pasang **C# Dev Kit** (dari Microsoft).

### A4. Pasang PostgreSQL di Mac
Cara paling mudah: **Postgres.app**
1. Unduh dari https://postgresapp.com → pindahkan ke folder Applications → buka → klik **Initialize**.
2. Supaya perintah `psql` bisa dipakai di Terminal:
   ```bash
   sudo mkdir -p /etc/paths.d && echo /Applications/Postgres.app/Contents/Versions/latest/bin | sudo tee /etc/paths.d/postgresapp
   ```
   Tutup & buka lagi Terminal. Cek: `psql --version`.
3. (Opsional) Pasang **pgAdmin** untuk melihat isi tabel dengan tampilan: `brew install --cask pgadmin4`.

### A5. Ambil kode dari GitHub
Repo ini *private*, jadi login GitHub dulu:
```bash
brew install gh
gh auth login                    # pilih GitHub.com > HTTPS > login lewat browser
cd ~/Documents
gh repo clone dtaolin01/posNTT
cd posNTT
code .                           # buka di VS Code
```

### A6. Buat database percobaan & isi
```bash
createdb postoko
psql -d postoko -f database/01_schema.sql
psql -d postoko -f database/02_functions.sql
psql -d postoko -f database/03_roles.sql
psql -d postoko -f database/04_seed_referensi.sql
psql -d postoko -f database/05_seed_pusat.sql
psql -d postoko -f database/05b_contoh_barang.sql
psql -d postoko -v cabang=BTN -f database/06_contoh_saldo_awal_toko.sql
psql -d postoko -v cabang=KPG -f database/06_contoh_saldo_awal_toko.sql
```
(Di laptop percobaan semua file dijalankan di satu database. Di pemasangan sungguhan dipisah — lihat Tutorial C.)

### A7. Uji database
```bash
psql -d postoko -f database/99_uji_coba.sql
```
Baris terakhir harus **`SEMUA UJI SELESAI`**. Di tengahnya ada `OK ditolak: Stok tidak cukup...` — itu memang
disengaja (menguji penolakan stok kurang).

Uji sinkron 3 database (opsional, butuh Python 3 yang sudah ada di Mac):
```bash
# ubah baris PSQL di database/uji_sinkron.py: '-h','localhost','-p','5432','-U', NAMA_USER_MAC_ANDA
python3 database/uji_sinkron.py
```

### A8. Build & tes kode
```bash
dotnet build PosToko.slnx          # SEMUA proyek, termasuk Kasir & BackOffice (WPF bisa di-compile di Mac)
export POSTOKO_TEST_PG="Host=localhost;Port=5432;Username=$(whoami);Password="
dotnet test PosToko.slnx
```
Semua tes harus **Passed**: ±40 tes Core (hitungan nota, PPN, diskon, PIN, struk) dan tes integrasi yang
membuat database PostgreSQL sementara lalu menjalankan alur kasir, back office toko & pusat, hak akses HPP,
dan **sinkron 3 database** (VPS, Betun, Kupang). Tanpa PostgreSQL, tes integrasi otomatis *Skipped*.
`POSTOKO_TEST_PG` = koneksi user admin PostgreSQL (Postgres.app: user Mac Anda tanpa password).

Coba jalankan layanan sinkron di Mac (berjalan sebagai aplikasi console):
```bash
dotnet run --project src/PosToko.Sync
```
(Isi dulu `src/PosToko.Sync/appsettings.json` → `Lokal` dan `Pusat`. Untuk coba-coba boleh dua database di Mac.
`dotnet run --project src/PosToko.Sync -- sekali` = satu putaran lalu keluar.)

### A9. Mencoba tampilan Kasir & Back Office (butuh Windows)
Pilih salah satu:
* **Parallels Desktop** di Mac (berbayar, ada trial) → pasang Windows 11 (ARM). Aplikasi `.exe` x64 tetap berjalan.
  Di dalam Windows: jalankan installer seperti komputer belakang toko (docs/PANDUAN-PASANG-KUPANG.md) — kasir & back office
  boleh di satu komputer untuk mencoba (isi `Host=localhost` di `Kasir\appsettings.Local.json`).
* **PC Windows** di toko/kantor → kirim .exe hasil Tutorial B, coba di sana (bisa diremote dengan AnyDesk).

### A10. Alur kerja sehari-hari saat develop
```
ubah kode di Mac → dotnet test → git add . → git commit -m "pesan" → git push
      → GitHub otomatis membuat .exe (Tutorial B) → unduh → coba di Windows
```

---

## Tutorial B — Membuat .exe & installer

Hasil akhirnya:
```
PosToko-Setup-x.y.z.exe        installer untuk semua komputer (pilih: BELAKANG / DEPAN / PUSAT)
PosToko-win-x64-x.y.z.zip      isi yang sama tanpa installer:
  Kasir/Kasir.exe  BackOffice/BackOffice.exe  Sync/PosToko.Sync.exe  database/*.sql  skrip/*.ps1  docs/
```
Setiap .exe sudah **membawa .NET di dalamnya** (self-contained) → komputer toko **tidak perlu install .NET**.

### Cara 1 (disarankan): otomatis di GitHub
1. Push kode ke branch `main` (`git push`).
2. Buka https://github.com/dtaolin01/posNTT → tab **Actions** → **Build EXE** paling atas.
3. Job **tes** (Ubuntu + PostgreSQL 18) harus hijau dulu, lalu job **windows** membuat .exe & installer (±10 menit).
4. Gulir ke bawah, bagian **Artifacts** → unduh **PosToko-x.y.z** → ekstrak.

**Membuat versi resmi (Release):**
```bash
git tag v0.2.0
git push origin v0.2.0
```
Installer & zip otomatis muncul di halaman **Releases**. Naikkan angka versi setiap rilis.

### Cara 2: dari Terminal Mac
```bash
for p in Kasir BackOffice Sync; do
  dotnet publish src/PosToko.$p -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true -o publish/$p
done
```
Hasil di `publish/`. Installer (Inno Setup) hanya bisa dibuat di Windows — pakai Cara 1.

### Memperbarui versi di toko
Jalankan installer versi baru di komputer yang sama → pilih jenis yang sama. Konfigurasi (`appsettings.Local.json`),
database, dan backup **tidak ditimpa**. Layanan Sync dihentikan & dijalankan lagi otomatis. Jika ada perubahan
database di versi baru, catatan rilis akan menyebut file SQL yang perlu dijalankan.

### Saat .exe pertama kali dibuka di Windows
Muncul **"Windows protected your PC"** karena aplikasinya belum ditandatangani (code signing).
Klik **More info → Run anyway**. Ini normal untuk aplikasi buatan sendiri.

---

## Tutorial C — Pemasangan VPS, toko, dan Surabaya

Urutan yang direncanakan: **Kupang dulu (masa uji tanpa VPS)** → VPS → Surabaya → Betun.

### C0. Toko (komputer depan & belakang)
Ikuti **[docs/PANDUAN-PASANG-KUPANG.md](docs/PANDUAN-PASANG-KUPANG.md)**. Ringkasnya, di komputer belakang
installer menjalankan `skrip/Pasang-ServerToko.ps1` (PostgreSQL 18, database, password acak, firewall LAN, NTP, Sync,
backup), dan di komputer depan `skrip/Pasang-Kasir.ps1`. IP kabel LAN diatur `skrip/Atur-IpLan.ps1`
(belakang `192.168.10.1`, depan `192.168.10.2`, tanpa gateway).

### C1. VPS (Ubuntu 26.04 / 24.04)
1. Masuk ke VPS: `ssh root@IP-VPS`
2. Pasang PostgreSQL 18 dari repo resmi PostgreSQL:
   ```bash
   apt update && apt install -y curl ca-certificates ufw
   install -d /usr/share/postgresql-common/pgdg
   curl -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc --fail https://www.postgresql.org/media/keys/ACCC4CF8.asc
   . /etc/os-release
   echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt $VERSION_CODENAME-pgdg main" \
     > /etc/apt/sources.list.d/pgdg.list
   apt update && apt install -y postgresql-18
   ```
3. Kirim file SQL dari Mac (di Terminal **Mac**): `scp -r database root@IP-VPS:/root/`
4. Buat database (di VPS):
   ```bash
   sudo -u postgres createdb postoko
   cd /root/database
   for f in 01_schema.sql 02_functions.sql 03_roles.sql 04_seed_referensi.sql; do
     sudo -u postgres psql -d postoko -v ON_ERROR_STOP=1 -f $f; done
   sudo -u postgres psql -d postoko -v cabang=PST -f 07_identitas_server.sql
   ```
   * **Kupang sudah dipakai lebih dulu (masa uji)** → JANGAN jalankan 05; master dikirim dari Kupang dengan
     `PosToko.Sync.exe kirim-master` (PANDUAN bagian 7).
   * **VPS sebagai sumber master sejak awal** → jalankan juga `05_seed_pusat.sql` (dan `05b_contoh_barang.sql` bila mau contoh).
5. **Password** user database (simpan di tempat aman):
   ```bash
   sudo -u postgres psql -c "ALTER ROLE app_sync PASSWORD 'password-panjang-1'"
   sudo -u postgres psql -c "ALTER ROLE app_backoffice PASSWORD 'password-panjang-2'"
   sudo -u postgres psql -c "ALTER ROLE app_kasir NOLOGIN"       # kasir tidak pernah ke VPS
   sudo -u postgres psql -c "ALTER ROLE app_bo_toko NOLOGIN"     # BO toko memakai server toko
   ```
6. Izinkan koneksi dari luar. `/etc/postgresql/18/main/postgresql.conf`: `listen_addresses = '*'` (SSL aktif bawaan).
   Tambahkan di akhir `/etc/postgresql/18/main/pg_hba.conf`:
   ```
   hostssl postoko app_sync        0.0.0.0/0        scram-sha-256    # toko (IP internet toko berubah-ubah)
   hostssl postoko app_backoffice  IP-SURABAYA/32   scram-sha-256
   ```
   Jika IP toko tetap, ganti `0.0.0.0/0` dengan IP-nya. Dengan `0.0.0.0/0` pastikan password sangat panjang + fail2ban.
7. Firewall & restart:
   ```bash
   ufw allow OpenSSH
   ufw allow 5432/tcp
   ufw enable
   systemctl restart postgresql
   ```

### C2. Surabaya (BO Pusat)
1. Jalankan installer → **"Kantor Pusat Surabaya"**.
2. Buat `C:\PosToko\BackOffice\appsettings.Local.json` (contoh lengkap: `appsettings.Pusat.contoh.json`):
   ```json
   { "Mode": "PUSAT",
     "Database": { "ConnectionString": "Host=IP-VPS;Port=5432;Database=postoko;Username=app_backoffice;Password=password-panjang-2;SSL Mode=Require;Trust Server Certificate=true;Timeout=10" } }
   ```
3. Login **owner**. Pastikan IP internet kantor diizinkan di VPS (C1 langkah 6).

### C3. Backup harian VPS ke Synology
Di VPS, backup otomatis setiap jam 02.00:
```bash
mkdir -p /var/backups/postoko
crontab -e
# tambahkan baris ini:
0 2 * * * sudo -u postgres pg_dump -Fc postoko > /var/backups/postoko/postoko-$(date +\%F).dump && find /var/backups/postoko -mtime +14 -delete
```
Di Synology: **Control Panel → Task Scheduler → Create → Scheduled Task → User-defined script**, jam 03.00:
```bash
rsync -az -e "ssh -i /volume1/homes/admin/.ssh/id_vps" root@IP-VPS:/var/backups/postoko/ /volume1/Backup/postoko/
```
Memulihkan: `pg_restore -d postoko_baru postoko-2026-12-01.dump`.
Server toko juga punya backup harian sendiri (`C:\PosToko\backup`, jam 21.00).

---

## Tutorial D — Cara memakai aplikasi

### D1. Kasir — tombol

| Tombol | Fungsi |
|---|---|
| Scan / ketik kode + **Enter** | tambah barang. Barcode **karton** → 1 CRT; barcode **kaleng** → 1 KLG |
| `3*kode` + Enter | tambah langsung 3 |
| **Enter** di kolom kosong | bayar (sama dengan F12) |
| **↑ / ↓** | pilih baris |
| **F2** | cari barang dengan nama: ↑↓ pilih barang, ←→ pilih satuan, ketik jumlah, Enter |
| ketik angka lalu **F3** | ubah jumlah baris terpilih |
| **F9** | ganti satuan baris (KLG → CRT → DZ); harga ikut berubah |
| **F4** | diskon baris: `5000`, `10%`, atau `3%+1%` (kasir butuh PIN supervisor) |
| **Del** | hapus baris (kasir butuh PIN supervisor) |
| **F5 / F6** | tunda nota / panggil nota tunda |
| **F7** | pilih / daftarkan pelanggan → harga ikut level (Eceran / Grosir A / Grosir B) |
| **F8** | retur: ketik nomor nota dari struk, isi qty yang dikembalikan |
| **F11** | tutup shift |
| **F12** | bayar |
| **Ctrl+P** | cetak ulang struk (kosong = nota terakhir) |
| **Ctrl+K** | kas laci masuk/keluar (bensin, bongkar muat, ...) |
| **Ctrl+L** | buka laci tanpa transaksi (tercatat di log) |
| **Esc** | kosongkan kolom scan |

Layar bayar: **F1** Tunai · **F2** Debit · **F3** Kartu Kredit · **F4** QRIS · **F5** Transfer · **F6** Kredit (piutang) ·
ketik jumlah + **Enter** = tambah pembayaran · **Enter** di kolom kosong = uang pas / selesai · **Del** hapus pembayaran
terakhir · **Esc** kembali. Non-tunai tidak bisa melebihi total (tidak ada kembalian dari kartu/QRIS).

### D2. Kasir — contoh transaksi
1. Buka Kasir → pilih user → PIN → shift → modal awal laci → **Buka Shift**.
2. Scan barcode **karton** cat tembok → **1 CRT Rp 375.000**; scan barcode **kaleng** → **1 KLG Rp 95.000**.
3. Scan kuas → ketik `2` → **F3**.
4. **F12** → ketik `600000` → **Enter** → **Enter** → struk tercetak, laci terbuka, kembalian Rp 32.000.
5. Akhir shift: **F11** → isi jumlah lembar tiap pecahan → selisih tampil → **Tutup Shift & Keluar** → laporan shift tercetak.

**Pesan yang mungkin muncul**

| Pesan | Artinya | Yang dilakukan |
|---|---|---|
| *Stok tidak cukup untuk ...* | stok di sistem kurang | cek fisik; jika ada, minta admin opname |
| *... belum punya harga jual* | harga satuan/level itu belum diisi | minta Pusat mengisi harga |
| *Harga ... di bawah modal (HPP)* | harga jual (tanpa PPN) < HPP | periksa harga / diskon |
| *Melebihi limit kredit pelanggan* | piutang + nota ini > limit | bayar sebagian / minta Owner menaikkan limit |
| *Nota ... tersimpan TAPI struk gagal dicetak* | transaksi sudah masuk | cek printer, lalu **Ctrl+P**; jangan input ulang |

### D3. Back office toko (Betun / Kupang)

| Pekerjaan | Langkah singkat |
|---|---|
| Lihat barang, harga & stok | **Barang & Harga** / **Stok & Kartu Stok** |
| Faktur grosir | **Faktur Penjualan** → F2 pelanggan → ketik kode + Enter → ubah satuan/qty/harga/disc di tabel → **F10** → cetak faktur + surat jalan |
| Batal / cetak ulang faktur | **Faktur Penjualan → Daftar** → pilih → *Lihat / Cetak* atau *Batalkan* |
| Terima pembayaran piutang | **Pelanggan & Piutang** → pilih pelanggan → **Terima Pembayaran** → kwitansi |
| Penerimaan barang | **Penerimaan Barang** → pilih PO → isi kolom *Terima* → **F10** → bukti terima |
| Kirim mutasi | **Mutasi → + Mutasi Keluar Baru** → tujuan, barang, satuan, qty, truk & sopir → **Kirim Sekarang** → surat jalan |
| Terima mutasi | **Mutasi** → pilih yang *Dikirim* ke cabang ini → **Konfirmasi Terima** → isi jumlah datang & keterangan selisih |
| Stok opname | **Stok Opname → + Opname Baru** → *Cetak Lembar Hitung* → isi *Hitung fisik* (`11 CRT + 1 KLG`) → **Ajukan ke Owner** → setelah disetujui & sinkron, stok berubah otomatis |
| Biaya | **Kas Masuk / Keluar** → kategori → jumlah → Simpan |
| Laporan | **Laporan** → Harian / Penjualan per Barang / Shift & Selisih / Umur Piutang / Stok → Cetak / CSV |

### D4. Back office Surabaya (Pusat)

| Pekerjaan | Langkah singkat |
|---|---|
| Barang baru / ubah | **Barang & Harga → + Barang Baru** → Info, Satuan & Harga (CRT isi 4, barcode, Eceran/Grosir A/B), Harga Cabang & Bertingkat → **F10** |
| Harga sampai ke kasir | ±15 detik setelah sinkron toko berjalan (selama internet toko nyala) |
| PO ke supplier | **Pesanan Beli (PO)** → cabang tujuan, supplier → barang, satuan beli, qty, harga → **F10** → cetak PO |
| Hutang | **Supplier & Hutang** → pilih supplier → **Bayar Hutang** |
| Opname | **Stok Opname** → pilih yang *DIAJUKAN* → periksa nilai selisih → **Setujui** / **Tolak** |
| Laba rugi | **Laporan → Laba Rugi** → periode → cabang (bar atas) atau semua |
| User & hak akses | **User & Hak Akses** → user, PIN, peran, cabang; matriks YA / SPV / TIDAK |
| Pantau toko | **Beranda** → *Per cabang hari ini* → kolom *Data terakhir masuk* |

### D5. Rutinitas yang disarankan

| Kapan | Toko | Surabaya |
|---|---|---|
| Setiap hari | buka shift → jualan → tutup shift → setor | cek omzet & data masuk Betun/Kupang |
| Setiap minggu | terima barang, catat biaya, salin backup ke flashdisk | cek jatuh tempo piutang & hutang, stok menipis → PO |
| Setiap bulan | stok opname | setujui opname, laba rugi per cabang, cek backup Synology |

---

## Masalah umum & solusinya

| Masalah | Penyebab umum | Solusi |
|---|---|---|
| Kasir tidak bisa konek | komputer belakang mati, kabel, IP | `ping 192.168.10.1` dari komputer depan; jalankan `skrip\Atur-IpLan.ps1`; Services → postgresql harus Running |
| Data toko tidak muncul di Surabaya | internet toko putus / Sync berhenti | komputer belakang: Services → **PosToko Sync** → Start. Data tertunda terkirim otomatis. Cek: `C:\PosToko\Sync\PosToko.Sync.exe sekali` |
| Harga baru belum muncul | sinkron belum jalan | tunggu ±15 detik; kasir login ulang |
| Struk tidak keluar | nama printer beda | samakan `NamaPrinterStruk` di `Kasir\appsettings.Local.json` dengan nama di *Printers & scanners* |
| *Akses ditolak database* di BO toko | menu/laporan khusus Pusat | normal: HPP & laba hanya di BO Pusat |
| *Stok cabang KPG hanya boleh diubah dari server cabang KPG* | mencoba posting stok toko dari VPS | lakukan dari BO toko tersebut |
| *Windows protected your PC* | .exe belum ditandatangani | More info → Run anyway |

---

## Catatan teknis untuk belajar

Urutan membaca kode yang disarankan:
1. `database/01_schema.sql` — tabel `barang`, `barang_satuan`, `harga_jual`, `stok`, `penjualan`.
2. `database/02_functions.sql` — `fn_posting_stok` & `fn_selesaikan_penjualan` (jantung sistem), `fn_terima_dari_po`, opname & persetujuan.
3. `database/03_roles.sql` — cara HPP disembunyikan dari toko: izin SELECT **per kolom** + fungsi `SECURITY DEFINER`.
4. `src/PosToko.Core/Models/Nota.cs` + `tests/PosToko.Core.Tests` — total, PPN, diskon, pembulatan.
5. `src/PosToko.Data/PenjualanRepository.cs` — nota disimpan dalam satu transaksi.
6. `tests/PosToko.Data.Tests/KasirTests.cs` — membaca tes = membaca alur kasir dari awal sampai tutup shift.
7. `src/PosToko.Kasir/ViewModels/PenjualanViewModel.cs` — apa yang terjadi saat scan & tombol F.
8. `src/PosToko.Sync/Sinkronisasi.cs` + `tests/PosToko.Data.Tests/SinkronTests.cs` — cara data sampai ke Surabaya.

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
  penjualan ||--o{ retur : ""
  pesanan_beli ||--o{ pembelian : "PO -> penerimaan"
  supplier ||--o{ pembelian : ""
  pembelian ||--o{ pembelian_detail : ""
  mutasi ||--o{ mutasi_detail : ""
  mutasi ||--o| mutasi_terima : "dibuat penerima"
  opname ||--o| persetujuan : "keputusan Owner"
  pembayaran ||--o{ pembayaran_alokasi : "lunasi faktur"
```

Aturan emas:
* **Stok selalu dalam satuan dasar.** 1 CRT = 4 KLG hanya konversi.
* **Stok hanya berubah lewat `fn_posting_stok`**, dan hanya di server cabang pemiliknya → kartu stok selalu cocok dengan saldo.
* **Tidak ada DELETE.** Data dihapus dengan mengisi `dihapus_pada`; nota dibatalkan dengan status `BATAL`.
* **Struk & faktur dicetak dari data yang sudah tersimpan**, bukan dari layar → cetak ulang selalu sama.
