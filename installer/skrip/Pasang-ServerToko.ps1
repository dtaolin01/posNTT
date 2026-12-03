#Requires -RunAsAdministrator
<#
  PosToko - Pemasangan SERVER TOKO (komputer BELAKANG Betun / Kupang)

  Yang dikerjakan skrip ini (aman dijalankan ulang):
    1. Pasang PostgreSQL 18 (lewat winget) jika belum ada
    2. Buat database "postoko", jalankan semua file SQL, set identitas server (KPG / BTN)
    3. Buat password acak untuk user database (disimpan di C:\PosToko\rahasia, hanya Administrator)
    4. Izinkan PC kasir (kabel LAN) tersambung: listen_addresses, pg_hba.conf, Windows Firewall
    5. Jadikan komputer ini sumber jam untuk PC kasir (NTP), karena PC kasir tidak punya internet
    6. Tulis appsettings.Local.json untuk Back Office & Sync, pasang layanan "PosToko Sync"
    7. Jadwalkan backup database harian (21.00) ke C:\PosToko\backup
    8. -MasaUji : isi data master (cabang, user, pengaturan) di server ini karena VPS belum siap

  Contoh:
    powershell -ExecutionPolicy Bypass -File C:\PosToko\skrip\Pasang-ServerToko.ps1 -Cabang KPG -MasaUji -DataContoh
#>
param(
    [string]$Cabang = "",
    [string]$SubnetLan = "192.168.10.0/24",
    [switch]$MasaUji,
    [switch]$DataContoh,
    [string]$Vps = "",
    [string]$PasswordSyncVps = ""
)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$Rahasia = Join-Path $Root "rahasia"
$Db = "postoko"

function Info($t) { Write-Host "==> $t" -ForegroundColor Cyan }
function Ok($t) { Write-Host "    OK  $t" -ForegroundColor Green }
function Peringatan($t) { Write-Host "    !!  $t" -ForegroundColor Yellow }
function Acak([int]$n = 24) { -join ((48..57) + (65..90) + (97..122) | Get-Random -Count $n | ForEach-Object { [char]$_ }) }

if (-not $Cabang) { $Cabang = Read-Host "Kode cabang server ini (KPG = Kupang, BTN = Betun)" }
$Cabang = $Cabang.Trim().ToUpper()
if ($Cabang -notin @("KPG", "BTN")) { throw "Kode cabang harus KPG atau BTN" }
if (-not $PSBoundParameters.ContainsKey("MasaUji")) {
    $jawab = Read-Host "VPS pusat SUDAH siap dan sudah berisi data master? (y = ya, n = belum / masa uji)"
    $MasaUji = $jawab -notmatch '^[yY]'
    if ($MasaUji -and -not $PSBoundParameters.ContainsKey("DataContoh")) {
        $DataContoh = (Read-Host "Isi data CONTOH barang (cat, kuas, thinner) untuk latihan? (y/n)") -match '^[yY]'
    }
}

# ------------------------------------------------------------------ 1. PostgreSQL
Info "Memeriksa PostgreSQL"
function Cari-Psql {
    Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\psql.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.FullName -replace '.*PostgreSQL\\(\d+)\\.*', '$1') } -Descending | Select-Object -First 1
}
New-Item -ItemType Directory -Force -Path $Rahasia | Out-Null
icacls $Rahasia /inheritance:r /grant:r "Administrators:(OI)(CI)F" "SYSTEM:(OI)(CI)F" | Out-Null
$fileSuper = Join-Path $Rahasia "postgres-superuser.txt"
$psql = Cari-Psql
if (-not $psql) {
    $pwSuper = Acak 20
    Set-Content -Path $fileSuper -Value $pwSuper -Encoding ASCII
    Info "PostgreSQL belum ada. Memasang PostgreSQL 18 lewat winget (butuh internet, 5-10 menit)..."
    winget install --id PostgreSQL.PostgreSQL.18 -e --silent --accept-package-agreements --accept-source-agreements `
        --override "--mode unattended --unattendedmodeui minimal --superpassword $pwSuper --serverport 5432 --locale C"
    $psql = Cari-Psql
    if (-not $psql) {
        throw "PostgreSQL gagal dipasang otomatis. Pasang manual dari https://www.postgresql.org/download/windows/ (versi 18), " +
              "simpan password user 'postgres' di $fileSuper (satu baris), lalu jalankan skrip ini lagi."
    }
    Ok "PostgreSQL terpasang: $($psql.FullName)"
} else {
    Ok "Sudah ada: $($psql.FullName)"
    if (-not (Test-Path $fileSuper)) {
        $pw = Read-Host "Password user 'postgres' (yang dibuat saat memasang PostgreSQL)" -AsSecureString
        Set-Content -Path $fileSuper -Value ([Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($pw))) -Encoding ASCII
    }
}
$env:PGPASSWORD = (Get-Content $fileSuper -Raw).Trim()
$env:PGCLIENTENCODING = "UTF8"
$psqlExe = $psql.FullName

function Psql([string]$database, [string[]]$argumen) {
    & $psqlExe -h localhost -p 5432 -U postgres -d $database -v ON_ERROR_STOP=1 -q @argumen
    if ($LASTEXITCODE -ne 0) { throw "psql gagal: $($argumen -join ' ')" }
}
function PsqlNilai([string]$database, [string]$sql) {
    $hasil = & $psqlExe -h localhost -p 5432 -U postgres -d $database -At -c $sql
    if ($LASTEXITCODE -ne 0) { throw "psql gagal: $sql" }
    return ($hasil | Out-String).Trim()
}

# ------------------------------------------------------------------ 2. Database
Info "Menyiapkan database $Db"
$ada = PsqlNilai "postgres" "SELECT 1 FROM pg_database WHERE datname = '$Db'"
$sqlDir = Join-Path $Root "database"
if ($ada -ne "1") {
    Psql "postgres" @("-c", "CREATE DATABASE $Db ENCODING 'UTF8' TEMPLATE template0")
    foreach ($f in @("01_schema.sql", "02_functions.sql", "03_roles.sql", "04_seed_referensi.sql")) {
        Psql $Db @("-f", (Join-Path $sqlDir $f)); Ok $f
    }
    if ($MasaUji) {
        Psql $Db @("-f", (Join-Path $sqlDir "05_seed_pusat.sql")); Ok "05_seed_pusat.sql (data master masa uji)"
        if ($DataContoh) { Psql $Db @("-f", (Join-Path $sqlDir "05b_contoh_barang.sql")); Ok "05b_contoh_barang.sql" }
    }
    Psql $Db @("-v", "cabang=$Cabang", "-f", (Join-Path $sqlDir "07_identitas_server.sql")); Ok "Identitas server: $Cabang"
} else {
    Ok "Database sudah ada (tidak diubah). Untuk memasang ulang, hapus dulu database $Db."
    Psql $Db @("-f", (Join-Path $sqlDir "03_roles.sql"))   # pastikan hak akses terbaru
}
# Pembaruan database (aman diulang): harga khusus cabang dari BO toko
foreach ($f in @("09_harga_cabang.sql")) { Psql $Db @("-f", (Join-Path $sqlDir $f)); Ok $f }

# ------------------------------------------------------------------ 3. Password user aplikasi
Info "Mengatur password user database"
$filePw = Join-Path $Rahasia "password-database.txt"
$pw = @{}
if (Test-Path $filePw) { Get-Content $filePw | ForEach-Object { $k, $v = $_ -split '=', 2; if ($k) { $pw[$k] = $v } } }
foreach ($r in @("app_kasir", "app_bo_toko", "app_backoffice", "app_sync")) {
    if (-not $pw[$r]) { $pw[$r] = Acak 24 }
    Psql $Db @("-c", "ALTER ROLE $r PASSWORD '$($pw[$r])'")
}
$pw.GetEnumerator() | Sort-Object Name | ForEach-Object { "$($_.Name)=$($_.Value)" } | Set-Content $filePw -Encoding ASCII
Ok "Tersimpan di $filePw"

# ------------------------------------------------------------------ 4. Koneksi dari PC kasir
Info "Mengizinkan PC kasir tersambung lewat LAN ($SubnetLan)"
Psql $Db @("-c", "ALTER SYSTEM SET listen_addresses = '*'")
$hba = PsqlNilai $Db "SHOW hba_file"
$baris = "host    $Db    app_kasir,app_bo_toko    $SubnetLan    scram-sha-256    # PosToko: PC kasir di LAN"
if (-not (Select-String -Path $hba -SimpleMatch "PosToko: PC kasir" -Quiet)) { Add-Content -Path $hba -Value $baris; Ok "pg_hba.conf ditambah" } else { Ok "pg_hba.conf sudah ada" }
$layanan = Get-Service -Name "postgresql*" | Select-Object -First 1
Restart-Service $layanan.Name
Ok "Layanan $($layanan.Name) di-restart"
if (-not (Get-NetFirewallRule -DisplayName "PosToko PostgreSQL LAN" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "PosToko PostgreSQL LAN" -Direction Inbound -Protocol TCP -LocalPort 5432 -RemoteAddress $SubnetLan -Action Allow -Profile Any | Out-Null
}
Ok "Firewall: port 5432 hanya dari $SubnetLan"

# ------------------------------------------------------------------ 5. Sumber jam untuk PC kasir (tanpa internet)
Info "Menjadikan komputer ini sumber jam (NTP) untuk PC kasir"
Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\W32Time\TimeProviders\NtpServer" -Name Enabled -Value 1
Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\W32Time\Config" -Name AnnounceFlags -Value 5
Set-Service W32Time -StartupType Automatic
Restart-Service W32Time
if (-not (Get-NetFirewallRule -DisplayName "PosToko NTP LAN" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "PosToko NTP LAN" -Direction Inbound -Protocol UDP -LocalPort 123 -RemoteAddress $SubnetLan -Action Allow -Profile Any | Out-Null
}
Ok "NTP aktif"

# ------------------------------------------------------------------ 6. Back Office & Sync
Info "Menulis konfigurasi Back Office & Sync"
$boDir = Join-Path $Root "BackOffice"; $syncDir = Join-Path $Root "Sync"
@{
    Mode = "TOKO"
    Database = @{ ConnectionString = "Host=localhost;Port=5432;Database=$Db;Username=app_bo_toko;Password=$($pw['app_bo_toko']);Timeout=5" }
    Toko = @{ CabangKode = $Cabang }
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $boDir "appsettings.Local.json") -Encoding UTF8
@{
    Mode = "PUSAT"
    Database = @{ ConnectionString = "Host=localhost;Port=5432;Database=$Db;Username=app_backoffice;Password=$($pw['app_backoffice']);Timeout=5" }
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $boDir "appsettings.PusatLokal.json") -Encoding UTF8
icacls (Join-Path $boDir "appsettings.PusatLokal.json") /inheritance:r /grant:r "Administrators:F" "SYSTEM:F" | Out-Null

if (-not $Vps -and -not $MasaUji) { $Vps = Read-Host "IP / nama VPS pusat (kosongkan jika belum ada)" }
if ($Vps -and -not $PasswordSyncVps) {
    # disamarkan (****) supaya password tidak terlihat di layar / foto / rekaman remote
    $ss = Read-Host "Password user app_sync di VPS (tidak tampil saat diketik)" -AsSecureString
    $PasswordSyncVps = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($ss))
}
$pusat = if ($Vps) { "Host=$Vps;Port=5432;Database=$Db;Username=app_sync;Password=$PasswordSyncVps;SSL Mode=Require;Trust Server Certificate=true;Timeout=15" } else { "Host=BELUM-ADA-VPS;Port=5432;Database=$Db;Username=app_sync;Password=-" }
@{
    Sinkron = @{
        KodeCabang = $Cabang
        Lokal = "Host=localhost;Port=5432;Database=$Db;Username=app_sync;Password=$($pw['app_sync'])"
        Pusat = $pusat
        IntervalDetik = 15
        UkuranBatch = 500
    }
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $syncDir "appsettings.Local.json") -Encoding UTF8
foreach ($f in @((Join-Path $boDir "appsettings.Local.json"), (Join-Path $syncDir "appsettings.Local.json"))) {
    icacls $f /inheritance:r /grant:r "Administrators:F" "SYSTEM:F" "Users:R" | Out-Null
}
Ok "appsettings.Local.json dibuat"

$exe = Join-Path $syncDir "PosToko.Sync.exe"
if (-not (Get-Service -Name "PosTokoSync" -ErrorAction SilentlyContinue)) {
    sc.exe create PosTokoSync binPath= "`"$exe`"" start= delayed-auto DisplayName= "PosToko Sync" | Out-Null
    sc.exe description PosTokoSync "Sinkron data toko $Cabang dengan VPS pusat (PosToko)" | Out-Null
    sc.exe failure PosTokoSync reset= 86400 actions= restart/60000/restart/60000/restart/300000 | Out-Null
}
if ($Vps) { sc.exe config PosTokoSync start= delayed-auto | Out-Null; Restart-Service PosTokoSync -ErrorAction SilentlyContinue; Start-Service PosTokoSync; Ok "Layanan PosToko Sync berjalan" }
else { Set-Service PosTokoSync -StartupType Manual; Peringatan "VPS belum ada: layanan Sync dipasang tapi TIDAK dijalankan. Lihat panduan bagian 'Saat VPS siap'." }

# ------------------------------------------------------------------ 7. Backup harian
Info "Menjadwalkan backup harian jam 21.00"
$aksi = New-ScheduledTaskAction -Execute "powershell.exe" -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$Root\skrip\Cadangkan.ps1`""
$pemicu = New-ScheduledTaskTrigger -Daily -At 21:00
Register-ScheduledTask -TaskName "PosToko Backup Harian" -Action $aksi -Trigger $pemicu -User "SYSTEM" -RunLevel Highest -Force | Out-Null
Ok "Backup ke $Root\backup (14 hari terakhir disimpan)"

# ------------------------------------------------------------------ 8. Shortcut
$shell = New-Object -ComObject WScript.Shell
function Shortcut($nama, $target, $argumen = "", [switch]$Admin) {
    $lnk = [IO.Path]::Combine([Environment]::GetFolderPath("CommonDesktopDirectory"), "$nama.lnk")
    $s = $shell.CreateShortcut($lnk)
    $s.TargetPath = $target; $s.Arguments = $argumen; $s.WorkingDirectory = Split-Path $target; $s.Save()
    if ($Admin) {
        # centang "Run as administrator" (bit 0x20 pada byte ke-21 file .lnk):
        # appsettings.PusatLokal.json hanya bisa dibaca Administrator, jadi pegawai biasa tidak bisa membuka mode PUSAT
        $b = [IO.File]::ReadAllBytes($lnk); $b[0x15] = $b[0x15] -bor 0x20; [IO.File]::WriteAllBytes($lnk, $b)
    }
}
Shortcut "Back Office $Cabang" (Join-Path $boDir "BackOffice.exe")
$lamaPusat = [IO.Path]::Combine([Environment]::GetFolderPath("CommonDesktopDirectory"), "Back Office PUSAT (masa uji).lnk")
if (-not $MasaUji) { Remove-Item $lamaPusat, (Join-Path $boDir "appsettings.PusatLokal.json") -ErrorAction SilentlyContinue }
if ($MasaUji) { Shortcut "Back Office PUSAT (masa uji)" (Join-Path $boDir "BackOffice.exe") "--pusat" -Admin }
Ok "Shortcut di desktop"

# ------------------------------------------------------------------ ringkasan
$ip = (Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -like ($SubnetLan.Split('/')[0] -replace '\.0$', '.*') } | Select-Object -First 1).IPAddress
$untukKasir = Join-Path $Rahasia "untuk-PC-kasir.txt"
@"
Untuk memasang PC KASIR (komputer depan), jalankan Pasang-Kasir.ps1 di PC depan dan isi:
  IP server toko   : $(if ($ip) { $ip } else { '(IP kabel LAN komputer belakang, mis. 192.168.10.1)' })
  Kode cabang      : $Cabang
  Password kasir   : $($pw['app_kasir'])
"@ | Set-Content $untukKasir -Encoding ASCII
Write-Host ""
Write-Host "SELESAI. Server toko $Cabang siap." -ForegroundColor Green
Write-Host "Catatan untuk PC kasir ada di: $untukKasir" -ForegroundColor Green
Get-Content $untukKasir
if ($MasaUji) {
    Write-Host ""
    Write-Host "Masa uji: login 'Back Office PUSAT (masa uji)' sebagai owner (PIN awal 1234) untuk mengisi barang & harga," -ForegroundColor Yellow
    Write-Host "lalu GANTI semua PIN awal di menu User & Hak Akses." -ForegroundColor Yellow
}
