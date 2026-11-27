# PosToko — Aplikasi Kasir & Back Office (Betun · Kupang · Surabaya)

Aplikasi desktop Windows untuk toko eceran + grosir dengan **banyak satuan** (KLG / CRT / DZ),
**banyak cabang** (Betun, Kupang), dan kantor pusat di **Surabaya**. Tampilan mengikuti mockup di canvas
"Mockup Aplikasi Kasir & Back Office".

| Bagian | Teknologi |
|---|---|
| Bahasa | C# .NET 10 (LTS) |
| Tampilan | WPF (aplikasi Windows) |
| Database | PostgreSQL 16 ke atas (sama di toko & VPS) |
| Server pusat | VPS Ubuntu (Rumahweb / Hostinger) |
| Tempat develop | MacBook (kode, tes, build exe) + Windows untuk mencoba tampilan |

**Daftar isi**

1. [Gambaran sistem](#1-gambaran-sistem)
2. [Isi folder & status](#2-isi-folder--status)
3. [Tutorial A — Menyiapkan MacBook untuk develop](#tutorial-a--menyiapkan-macbook-untuk-develop)
4. [Tutorial B — Membuat file .exe](#tutorial-b--membuat-file-exe)
5. [Tutorial C — Pemasangan di VPS, toko, dan Surabaya](#tutorial-c--pemasangan-di-vps-toko-dan-surabaya)
6. [Tutorial D — Cara memakai aplikasi](#tutorial-d--cara-memakai-aplikasi)
7. [Masalah umum & solusinya](#masalah-umum--solusinya)
8. [Catatan teknis untuk belajar](#catatan-teknis-untuk-belajar)

---

## 1. Gambaran sistem

```
  BETUN                                   KUPANG
  ┌───────────────────────────┐           ┌───────────────────────────┐
  │ PC depan  : Kasir.exe     │           │ PC depan  : Kasir.exe     │
  │ PC belakang:              │           │ PC belakang:              │
  │   PostgreSQL (server toko)│           │   PostgreSQL (server toko)│
  │   PosToko.Sync (service)  │           │   PosToko.Sync (service)  │
  │   BackOffice.exe (TOKO)   │           │   BackOffice.exe (TOKO)   │
  └────────────┬──────────────┘           └─────────────┬─────────────┘
               └──────── internet ──► VPS (PostgreSQL pusat) ◄┘
                                        │
                     SURABAYA: BackOffice.exe (PUSAT) — lihat & atur semua cabang
                     Synology : backup harian database VPS
```

| Lokasi | Komputer | Yang dipasang |
|---|---|---|
| Betun / Kupang | PC depan | `Kasir.exe` + printer struk + laci + scanner |
| Betun / Kupang | PC belakang | PostgreSQL + `PosToko.Sync.exe` + `BackOffice.exe` (mode TOKO) + printer dot matrix |
| Surabaya | PC kantor | `BackOffice.exe` (mode PUSAT), tersambung ke VPS |
| Internet | VPS Ubuntu | PostgreSQL pusat |

**Pembagian Back Office**

| | BO Toko (Betun/Kupang) | BO Pusat (Surabaya) |
|---|---|---|
| Barang & harga | lihat saja | tambah / ubah barang, satuan, barcode, harga, harga per cabang |
| Faktur grosir, terima pembayaran, retur | ✓ cabangnya sendiri | lihat semua cabang |
| Penerimaan barang, mutasi, hitung opname | ✓ | lihat; **posting opname** hanya di pusat |
| PO ke supplier, supplier & hutang | — | ✓ |
| HPP, laba kotor, **laba rugi**, nilai persediaan | **tidak bisa dilihat** | ✓ per cabang & gabungan |
| User, hak akses, pengaturan | — | ✓ |

**Aturan kepemilikan data** (kunci supaya sinkron tidak bentrok):
* Data master (barang, harga, user, gudang) milik `PST` → hanya diubah dari **BO Surabaya (VPS)**.
* Transaksi (nota, stok, faktur, mutasi) milik cabang yang membuatnya (`BTN`, `KPG`).
* Kasir **tidak butuh internet**; ia hanya ke PC belakang lewat LAN.

---

## 2. Isi folder & status

```
database/                     SQL (sudah diuji di PostgreSQL 16)
  01_schema.sql               semua tabel
  02_functions.sql            posting stok, HPP, nomor dokumen, harga, laporan, notifikasi
  03_roles.sql                user database: app_kasir, app_backoffice, app_sync
  04_seed_referensi.sql       satuan, level harga, peran & izin   (SEMUA server)
  05_seed_pusat.sql           cabang, gudang, user, contoh barang  (HANYA VPS)
  06_contoh_saldo_awal_toko.sql  contoh stok awal                 (server toko)
  99_uji_coba.sql             uji alur mockup di satu database
  uji_sinkron.py              uji sinkron 3 database (vps, btn, kpg)
src/
  PosToko.Core/        aturan bisnis: satuan, harga, total, PPN, terbilang
  PosToko.Data/        akses PostgreSQL
  PosToko.Printing/    struk thermal, laci uang, printer Windows
  PosToko.Kasir/       aplikasi kasir (WPF)
  PosToko.BackOffice/  aplikasi back office (WPF)
  PosToko.Sync/        layanan sinkron toko ↔ VPS
tests/PosToko.Core.Tests/   tes otomatis (angka sama dengan mockup)
.github/workflows/build-exe.yml   pembuat .exe otomatis di GitHub
```

| Bagian | Status |
|---|---|
| Database lengkap + posting stok, HPP, multi-satuan, harga cabang/bertingkat, mutasi | ✅ diuji |
| Sinkron toko ↔ VPS | ✅ diuji (`uji_sinkron.py`), versi C# di `PosToko.Sync` |
| Kasir: scan, F3 qty, F9 satuan, Del, F12 bayar, simpan, struk, laci | ✅ ditulis |
| Back office: menu samping + Barang & Harga | ✅ ditulis |
| Kasir: login & buka shift, F2 cari, tunda, diskon PIN SPV, retur, tutup shift | ⏳ berikutnya |
| Back office: form barang, faktur, penerimaan, mutasi, opname, laporan & laba rugi, user | ⏳ berikutnya |
| Mode TOKO/PUSAT di back office + user `app_bo_toko` tanpa akses HPP/laba | ⏳ berikutnya |
| Installer + update otomatis (Velopack) | ⏳ berikutnya |

> Kode C# ditulis tanpa di-compile di lingkungan pembuatnya. Bagian database & sinkron sudah benar-benar
> dijalankan. Jika `dotnet build` pertama kali memunculkan error kecil, perbaiki sesuai pesannya.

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
dotnet build PosToko.slnx
dotnet test
```
Semua tes harus **Passed**. Kalau `dotnet build` gagal di proyek Kasir/BackOffice tapi Core/Data/Sync berhasil,
tidak masalah — buat .exe-nya lewat GitHub (Tutorial B, cara 1).

Coba jalankan layanan sinkron di Mac (berjalan sebagai aplikasi console):
```bash
dotnet run --project src/PosToko.Sync
```
(Isi dulu `src/PosToko.Sync/appsettings.json` → `Lokal` dan `Pusat`. Untuk coba-coba boleh dua database di Mac.)

### A9. Mencoba tampilan Kasir & Back Office (butuh Windows)
Pilih salah satu:
* **Parallels Desktop** di Mac (berbayar, ada trial) → pasang Windows 11 (ARM). Aplikasi `.exe` x64 tetap berjalan.
  Di dalam Windows: pasang PostgreSQL untuk Windows, jalankan langkah A6 di sana, lalu jalankan `Kasir.exe`.
* **PC Windows** di toko/kantor → kirim .exe hasil Tutorial B, coba di sana (bisa diremote dengan AnyDesk).

### A10. Alur kerja sehari-hari saat develop
```
ubah kode di Mac → dotnet test → git add . → git commit -m "pesan" → git push
      → GitHub otomatis membuat .exe (Tutorial B) → unduh → coba di Windows
```

---

## Tutorial B — Membuat file .exe

Hasil akhirnya satu zip berisi:
```
Kasir/Kasir.exe            + appsettings.json
BackOffice/BackOffice.exe  + appsettings.json
Sync/PosToko.Sync.exe      + appsettings.json
database/*.sql
```
Setiap .exe sudah **membawa .NET di dalamnya** (self-contained) → komputer toko **tidak perlu install apa-apa**.

### Cara 1 (disarankan): otomatis di GitHub
1. Push kode ke branch `main` (`git push`).
2. Buka https://github.com/dtaolin01/posNTT → tab **Actions** → klik proses **Build EXE** paling atas.
3. Tunggu sampai centang hijau (±5–10 menit).
4. Gulir ke bawah, bagian **Artifacts** → unduh **PosToko-win-x64** → ekstrak.

Bisa juga dijalankan manual: tab Actions → **Build EXE** → tombol **Run workflow**.

**Membuat versi resmi (Release):**
```bash
git tag v0.1.0
git push origin v0.1.0
```
Zip-nya otomatis muncul di halaman **Releases** repo dengan nama versi tersebut. Naikkan angka versi
setiap rilis (v0.1.1, v0.2.0, …) supaya mudah dilacak toko mana memakai versi apa.

### Cara 2: dari Terminal Mac
```bash
dotnet publish src/PosToko.Kasir      -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/Kasir
dotnet publish src/PosToko.BackOffice -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/BackOffice
dotnet publish src/PosToko.Sync       -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish/Sync
```
Hasil ada di folder `publish/`. Jika proyek WPF gagal di-publish dari Mac, pakai Cara 1.

### Saat .exe pertama kali dibuka di Windows
Muncul layar biru **"Windows protected your PC"** karena aplikasinya belum ditandatangani (code signing).
Klik **More info → Run anyway**. Ini normal untuk aplikasi buatan sendiri.

---

## Tutorial C — Pemasangan di VPS, toko, dan Surabaya

Urutan pemasangan: **C1 VPS → C2 server toko → C3 Sync → C4 kasir → C5 BO toko → C6 BO Surabaya → C7 backup**.

### C1. VPS (Ubuntu 24.04)
1. Masuk ke VPS dari Terminal Mac: `ssh root@IP-VPS`
2. Pasang PostgreSQL:
   ```bash
   apt update && apt upgrade -y
   apt install -y postgresql ufw
   ```
3. Kirim file SQL dari Mac (jalankan di Terminal **Mac**, bukan di VPS):
   ```bash
   scp -r database root@IP-VPS:/root/
   ```
4. Buat database & isi (di VPS):
   ```bash
   sudo -u postgres createdb postoko
   cd /root/database
   for f in 01_schema.sql 02_functions.sql 03_roles.sql 04_seed_referensi.sql 05_seed_pusat.sql; do
     sudo -u postgres psql -d postoko -v ON_ERROR_STOP=1 -f $f; done
   ```
5. **Ganti password** user database (simpan di tempat aman):
   ```bash
   sudo -u postgres psql -c "ALTER ROLE app_sync PASSWORD 'password-panjang-1'"
   sudo -u postgres psql -c "ALTER ROLE app_backoffice PASSWORD 'password-panjang-2'"
   sudo -u postgres psql -c "ALTER ROLE app_kasir NOLOGIN"     # kasir tidak pernah ke VPS
   ```
6. Izinkan koneksi dari luar. Edit `/etc/postgresql/16/main/postgresql.conf` (angka 16 sesuai versi):
   `listen_addresses = '*'` (SSL sudah aktif bawaan Ubuntu).
   Tambahkan di akhir `/etc/postgresql/16/main/pg_hba.conf` (ganti dengan IP publik toko & kantor):
   ```
   hostssl postoko app_sync        IP-BETUN/32     scram-sha-256
   hostssl postoko app_sync        IP-KUPANG/32    scram-sha-256
   hostssl postoko app_backoffice  IP-SURABAYA/32  scram-sha-256
   ```
   Jika IP toko/kantor berubah-ubah, pakai `0.0.0.0/0` **hanya** dengan password yang sangat panjang + fail2ban.
7. Firewall:
   ```bash
   ufw allow OpenSSH
   ufw allow from IP-BETUN to any port 5432
   ufw allow from IP-KUPANG to any port 5432
   ufw allow from IP-SURABAYA to any port 5432
   ufw enable
   systemctl restart postgresql
   ```

### C2. Server toko (PC belakang Betun / Kupang, Windows)
1. **IP tetap**: Settings → Network → Ethernet → Edit IP → Manual, mis. `192.168.1.10`.
2. Pasang **PostgreSQL untuk Windows** (installer EDB, https://www.postgresql.org/download/windows/).
   Password user `postgres` **hanya dipegang owner**.
3. Salin folder `database` ke `C:\PosToko\database`. Buka **SQL Shell (psql)** dari menu Start, lalu:
   ```
   CREATE DATABASE postoko;
   \c postoko
   \i 'C:/PosToko/database/01_schema.sql'
   \i 'C:/PosToko/database/02_functions.sql'
   \i 'C:/PosToko/database/03_roles.sql'
   \i 'C:/PosToko/database/04_seed_referensi.sql'
   ALTER ROLE app_kasir PASSWORD 'password-kasir';
   ALTER ROLE app_backoffice PASSWORD 'password-bo-toko';
   ALTER ROLE app_sync PASSWORD 'password-sync-lokal';
   ```
   (**Jangan** jalankan `05_seed_pusat.sql` di toko — data master datang dari VPS lewat sinkron.)
4. Izinkan PC kasir terhubung. Edit `C:\Program Files\PostgreSQL\<versi>\data\postgresql.conf`:
   `listen_addresses = '*'`. Tambahkan di `pg_hba.conf`:
   ```
   host  postoko  app_kasir,app_backoffice  192.168.1.0/24  scram-sha-256
   ```
   Restart: Start → Services → **postgresql-x64-…** → Restart.
5. Windows Firewall → Inbound Rules → New Rule → Port TCP 5432 → Allow → Scope: hanya `192.168.1.0/24`.
6. Pasang **UPS**. Settings → Windows Update → **Active hours** = jam buka toko (supaya tidak restart sendiri).
7. Akun Windows untuk staf dibuat sebagai **Standard user** (bukan Administrator).

### C3. Layanan sinkron (PC belakang)
1. Salin folder `Sync` hasil Tutorial B ke `C:\PosToko\Sync`.
2. Edit `C:\PosToko\Sync\appsettings.json`:
   ```json
   "KodeCabang": "BTN",
   "Lokal": "Host=localhost;Port=5432;Database=postoko;Username=app_sync;Password=password-sync-lokal",
   "Pusat": "Host=IP-VPS;Port=5432;Database=postoko;Username=app_sync;Password=password-panjang-1;SSL Mode=Require;Trust Server Certificate=true"
   ```
3. Coba jalankan sekali: klik dua kali `PosToko.Sync.exe`. Harus muncul `Sinkron: terima ... baris`
   (data master turun dari VPS). Tutup jendelanya.
4. Pasang sebagai Windows Service — buka **Command Prompt (Run as administrator)**:
   ```
   sc create PosTokoSync binPath= "C:\PosToko\Sync\PosToko.Sync.exe" start= auto
   sc failure PosTokoSync reset= 0 actions= restart/60000
   sc start PosTokoSync
   ```
5. **Stok awal**: setelah data master turun, isi stok awal (sementara pakai contoh `06_contoh_saldo_awal_toko.sql`
   atau input lewat opname; fitur impor dari POSX/Excel menyusul).

### C4. PC kasir (PC depan)
1. Salin folder `Kasir` ke `C:\PosToko\Kasir`.
2. Ambil ID toko — di PC belakang, buka SQL Shell:
   ```sql
   SELECT c.id AS cabang_id, g.id AS gudang_id, t.id AS terminal_id
     FROM pos.cabang c JOIN pos.gudang g ON g.cabang_id = c.id JOIN pos.terminal t ON t.cabang_id = c.id
    WHERE c.kode = 'BTN';
   ```
3. Edit `C:\PosToko\Kasir\appsettings.json`:
   * `ConnectionString` → `Host=192.168.1.10;...;Username=app_kasir;Password=password-kasir;Search Path=pos`
   * `Toko` → isi `CabangId`, `GudangId`, `TerminalId` dari langkah 2, `CabangKode` = `BTN`, `TerminalKode` = `T01`
   * `Kop` → nama toko, alamat, telp, NPWP
   * `Printer` → `NamaPrinterStruk` **persis sama** dengan nama di Control Panel → Devices and Printers;
     `Kertas80mm` = `true` (80 mm) atau `false` (58 mm)
4. Klik kanan `Kasir.exe` → Send to → Desktop (create shortcut). Ganti nama shortcut jadi "Kasir".
5. Scanner barcode cukup dicolok (mode keyboard). Laci uang dicolok ke port RJ11 di printer struk.

### C5. Back office toko (PC belakang)
1. Salin folder `BackOffice` ke `C:\PosToko\BackOffice`.
2. Edit `appsettings.json` → `Host=localhost` (server ada di PC yang sama), `Username=app_backoffice`.
3. Buat shortcut di desktop.
   (Mode TOKO & pembatasan HPP/laba di sisi database: ⏳ versi berikutnya.)

### C6. Back office Surabaya
1. Salin folder `BackOffice` ke PC kantor.
2. Edit `appsettings.json` → `Host=IP-VPS`, `Username=app_backoffice`, password VPS, `SSL Mode=Require`.
3. Buat shortcut. Pastikan IP internet kantor sudah diizinkan di VPS (C1 langkah 6–7).

### C7. Backup harian ke Synology
Di VPS, buat backup otomatis setiap jam 02.00:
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
(Buat kunci SSH di Synology sekali, lalu salin kunci publiknya ke `/root/.ssh/authorized_keys` di VPS.)
Cara memulihkan: `pg_restore -d postoko_baru postoko-2026-12-01.dump`.

---

## Tutorial D — Cara memakai aplikasi

Tanda: ✅ sudah ada di versi ini · ⏳ sudah dirancang di mockup, menyusul.

### D1. Kasir — tombol

| Tombol | Fungsi | |
|---|---|---|
| Scan / ketik kode + **Enter** | Tambah barang. Scan barcode **karton** → otomatis 1 CRT; barcode **kaleng** → 1 KLG | ✅ |
| `3*kode` + Enter | Tambah langsung 3 | ✅ |
| **↑ / ↓** | Pilih baris | ✅ |
| Ketik angka lalu **F3** | Ubah jumlah baris terpilih | ✅ |
| **F9** | Ganti satuan baris terpilih (KLG → CRT → DZ → KLG); harga ikut berubah | ✅ |
| **Del** | Hapus baris terpilih | ✅ |
| **F12** | Bayar | ✅ |
| **F2** | Cari barang berdasarkan nama | ⏳ |
| **F4** | Diskon (butuh PIN supervisor) | ⏳ |
| **F5 / F6** | Tunda nota / panggil nota | ⏳ |
| **F7** | Pilih pelanggan (harga ikut level: Eceran / Grosir) | ⏳ |
| **F8** | Retur | ⏳ |
| **F11** | Tutup shift | ⏳ |

Di layar bayar: **F1** Tunai · **F2** Debit · **F3** Kartu Kredit · **F4** QRIS · **F5** Transfer ·
ketik jumlah uang · **Enter** selesai (kosongkan lalu Enter = uang pas) · **Esc** kembali.

### D2. Kasir — contoh transaksi
1. ⏳ Buka Kasir → login → isi modal awal laci → **Buka Shift**. *(versi ini langsung masuk layar jualan)*
2. Scan barcode **karton** cat tembok → masuk **1 CRT Rp 375.000**.
3. Scan barcode **kaleng** cat yang sama → baris baru **1 KLG Rp 95.000**.
4. Scan kuas → ketik `2` → **F3** → jumlah kuas jadi 2.
5. Salah satuan? Pilih barisnya dengan ↑/↓ → **F9** sampai satuan benar.
6. **F12** → ketik `600000` → lihat kembalian → **Enter**.
7. Struk tercetak, laci terbuka, layar kosong siap pelanggan berikutnya. Nomor nota tampil di bawah layar.
8. ⏳ Akhir shift: **F11** → hitung uang per pecahan → sistem menunjukkan selisih → **Tutup Shift**.

**Pesan yang mungkin muncul**

| Pesan | Artinya | Yang dilakukan |
|---|---|---|
| *Stok tidak cukup untuk ...* | stok di sistem kurang | cek fisik barang; jika ada, lapor admin untuk opname |
| *... belum punya harga jual* | harga satuan itu belum diisi | minta Surabaya mengisi harga |
| *Harga ... di bawah modal* | harga jual < HPP | minta Surabaya memeriksa harga |
| *Pembayaran kurang ...* | uang kurang dari total | tambah jumlah bayar |
| *Nota ... TERSIMPAN, tapi struk gagal dicetak* | transaksi sudah masuk, printer bermasalah | cek kertas/kabel printer; jangan input ulang notanya |

### D3. Back office toko (Betun / Kupang)

| Pekerjaan | Kapan | Langkah singkat | |
|---|---|---|---|
| Lihat barang, harga & stok | kapan saja | menu **Barang & Harga** → cari → kolom stok per cabang | ✅ |
| Faktur grosir | ada pembeli grosir | **Faktur Penjualan** → pilih pelanggan (F2) → isi barang, pilih satuan per baris (F9) → **Simpan F10** → cetak faktur + surat jalan | ⏳ |
| Terima pembayaran piutang | pelanggan bayar | **Terima Pembayaran** → pilih pelanggan → centang faktur → jumlah → cetak kwitansi | ⏳ |
| Penerimaan barang | barang supplier datang | **Penerimaan Barang** → ambil dari PO → isi jumlah diterima per baris → **Simpan** → stok bertambah | ⏳ |
| Kirim mutasi ke cabang lain | kirim barang | **Mutasi** → tujuan, barang, satuan, jumlah, truk & sopir → **Kirim** → cetak surat jalan mutasi | ⏳ |
| Terima mutasi | barang dari cabang lain sampai | **Mutasi** → pilih mutasi berstatus Dikirim → isi jumlah diterima (catat selisih) → **Konfirmasi Terima** | ⏳ |
| Stok opname | bulanan | **Stok Opname** → cetak lembar hitung → isi hitungan (boleh CRT + KLG) → **Ajukan ke Owner** | ⏳ |
| Kas keluar (biaya) | ada pengeluaran | **Kas Masuk/Keluar** → pilih kategori biaya (gaji, listrik, transport…) | ⏳ |

### D4. Back office Surabaya (pusat)

| Pekerjaan | Langkah singkat | |
|---|---|---|
| Tambah barang baru | **Barang & Harga → + Barang Baru** → kode, nama, satuan dasar → tab Satuan & Harga: tambah CRT/DZ + isi + barcode + harga Eceran/Grosir A/B → **Simpan** | ⏳ |
| Ubah harga | buka barang → ubah harga → Simpan. **Sampai ke kasir toko ±15 detik** setelah sinkron (selama internet toko nyala) | ⏳ |
| Harga khusus Kupang | buka barang → *Harga khusus cabang* → Kupang, level, satuan, harga | ⏳ |
| Harga bertingkat | buka barang → *Harga bertingkat* → mis. beli ≥ 6 KLG = Rp 92.000/KLG | ⏳ |
| PO ke supplier | **Pesanan Beli** → supplier, cabang tujuan, barang → cetak/kirim PO | ⏳ |
| Setujui opname | **Stok Opname** → pilih yang diajukan → periksa selisih → **Posting** | ⏳ |
| Laporan & laba rugi | **Laporan** → pilih jenis → periode → cabang (atau semua) → Tampilkan → PDF/Excel | ⏳ |
| User & hak akses | **User & Hak Akses** → tambah user → peran → cabang | ⏳ |
| Pantau sinkron | **Beranda** → tabel *Per cabang hari ini* → jam sinkron terakhir tiap toko | ⏳ |

### D5. Rutinitas yang disarankan

| Kapan | Toko | Surabaya |
|---|---|---|
| Setiap hari | buka shift → jualan → tutup shift → setor uang | cek omzet & status sinkron Betun/Kupang |
| Setiap minggu | terima barang, catat biaya | cek jatuh tempo piutang & hutang, stok menipis → buat PO |
| Setiap bulan | hitung stok opname | posting opname, lihat laba rugi per cabang, cek file backup di Synology |

---

## Masalah umum & solusinya

| Masalah | Penyebab umum | Solusi |
|---|---|---|
| Kasir: *gagal dibuka / tidak bisa konek* | PC belakang mati, IP berubah, firewall | nyalakan PC belakang; cek IP masih `192.168.1.10`; cek aturan firewall port 5432 |
| Data toko tidak muncul di Surabaya | internet toko putus / layanan Sync berhenti | di PC belakang: Start → **Services** → *PosTokoSync* → Start. Data yang tertunda terkirim otomatis |
| Harga baru belum muncul di kasir | sinkron belum jalan | tunggu ±15 detik; tutup & buka lagi Kasir |
| Struk tidak keluar | nama printer di `appsettings.json` beda | samakan persis dengan nama di *Devices and Printers*; cek kertas |
| *Windows protected your PC* | .exe belum ditandatangani | More info → Run anyway |
| Build gagal di Mac untuk Kasir/BackOffice | WPF butuh Windows | buat .exe lewat GitHub Actions (Tutorial B cara 1) |

---

## Catatan teknis untuk belajar

Urutan membaca kode yang disarankan:
1. `database/01_schema.sql` — tabel `barang`, `barang_satuan`, `harga_jual`, `stok`, `penjualan`.
2. `database/02_functions.sql` — `fn_posting_stok` & `fn_selesaikan_penjualan` (jantung sistem).
3. Jalankan `99_uji_coba.sql`, ubah angkanya, jalankan lagi.
4. `src/PosToko.Core/Models/Nota.cs` + `tests/PosToko.Core.Tests/NotaTests.cs` — total & PPN.
5. `src/PosToko.Data/PenjualanRepository.cs` — nota disimpan dalam satu transaksi.
6. `src/PosToko.Kasir/ViewModels/PenjualanViewModel.cs` — apa yang terjadi saat scan & tombol F.
7. `src/PosToko.Sync/Sinkronisasi.cs` + `database/uji_sinkron.py` — cara data sampai ke Surabaya.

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
