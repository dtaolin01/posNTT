#Requires -RunAsAdministrator
<#
  PosToko - Pemasangan PC KASIR (komputer DEPAN)
  PC kasir TIDAK butuh internet. Ia hanya tersambung ke komputer belakang lewat kabel LAN.

  Yang dikerjakan:
    1. Cek koneksi ke server toko (komputer belakang) port 5432
    2. Tulis C:\PosToko\Kasir\appsettings.Local.json (server, password, cabang, terminal, printer struk)
    3. Ambil jam dari komputer belakang (NTP), supaya jam nota benar walau tanpa internet
    4. Shortcut "Kasir" di desktop + jalan otomatis saat Windows menyala

  Contoh:
    powershell -ExecutionPolicy Bypass -File C:\PosToko\skrip\Pasang-Kasir.ps1 -Server 192.168.10.1 -Cabang KPG
#>
param(
    [string]$Server = "",
    [string]$Cabang = "",
    [string]$Terminal = "T01",
    [string]$PasswordKasir = "",
    [string]$Printer = "",
    [switch]$Kertas58mm
)
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
function Info($t) { Write-Host "==> $t" -ForegroundColor Cyan }
function Ok($t) { Write-Host "    OK  $t" -ForegroundColor Green }

if (-not $Server) { $Server = Read-Host "IP komputer belakang (server toko), mis. 192.168.10.1" }
if (-not $Cabang) { $Cabang = Read-Host "Kode cabang (KPG / BTN)" }
$Cabang = $Cabang.Trim().ToUpper()
if (-not $PasswordKasir) { $PasswordKasir = Read-Host "Password kasir (lihat file untuk-PC-kasir.txt di komputer belakang)" }

Info "Cek koneksi ke server toko $Server"
$tes = Test-NetConnection -ComputerName $Server -Port 5432 -WarningAction SilentlyContinue
if (-not $tes.TcpTestSucceeded) {
    throw "Tidak bisa tersambung ke $Server port 5432. Periksa: kabel LAN, IP (Atur-IpLan.ps1), komputer belakang menyala, firewall."
}
Ok "Server toko terjangkau"

Info "Memilih printer struk"
$daftar = @(Get-Printer | Select-Object -ExpandProperty Name)
if (-not $Printer) {
    for ($i = 0; $i -lt $daftar.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $daftar[$i]) }
    $p = Read-Host "Nomor printer struk thermal (kosong = atur nanti)"
    if ($p -match '^\d+$' -and [int]$p -ge 1 -and [int]$p -le $daftar.Count) { $Printer = $daftar[[int]$p - 1] }
}
Ok "Printer struk: $(if ($Printer) { $Printer } else { '(belum diatur)' })"

Info "Menulis konfigurasi kasir"
$kasirDir = Join-Path $Root "Kasir"
@{
    Database = @{ ConnectionString = "Host=$Server;Port=5432;Database=postoko;Username=app_kasir;Password=$PasswordKasir;Timeout=5" }
    Toko = @{ CabangKode = $Cabang; TerminalKode = $Terminal }
    Printer = @{ NamaPrinterStruk = $Printer; Kertas80mm = (-not $Kertas58mm); BukaLaci = $true }
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $kasirDir "appsettings.Local.json") -Encoding UTF8
Ok "appsettings.Local.json dibuat"

Info "Mengambil jam dari komputer belakang"
Set-Service W32Time -StartupType Automatic
Start-Service W32Time -ErrorAction SilentlyContinue
w32tm /config /manualpeerlist:"$Server,0x8" /syncfromflags:manual /reliable:no /update | Out-Null
Restart-Service W32Time
w32tm /resync /force | Out-Null
Ok "Jam disamakan dengan $Server"

$shell = New-Object -ComObject WScript.Shell
$exe = Join-Path $kasirDir "Kasir.exe"
foreach ($folder in @([Environment]::GetFolderPath("CommonDesktopDirectory"), [Environment]::GetFolderPath("CommonStartup"))) {
    $s = $shell.CreateShortcut((Join-Path $folder "Kasir.lnk"))
    $s.TargetPath = $exe; $s.WorkingDirectory = $kasirDir; $s.Save()
}
Ok "Shortcut Kasir di desktop & Startup"
Write-Host ""
Write-Host "SELESAI. Klik dua kali 'Kasir' di desktop. Login kasir Kupang awal: yanti / PIN 4444 (ganti di BO Pusat)." -ForegroundColor Green
