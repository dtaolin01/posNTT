#Requires -RunAsAdministrator
<#
  PosToko - Atur IP tetap untuk kabel LAN antara komputer DEPAN (kasir) dan BELAKANG (server).

  Kabel LAN langsung (atau lewat switch kecil) TANPA router:
    komputer BELAKANG : 192.168.10.1 / 24   (internet tetap lewat WiFi / modem / kabel lain miliknya)
    komputer DEPAN    : 192.168.10.2 / 24   (tidak perlu internet)
  Gateway & DNS di kartu LAN ini SENGAJA dikosongkan supaya internet komputer belakang tidak terganggu.

  Contoh:  powershell -ExecutionPolicy Bypass -File Atur-IpLan.ps1 -Peran belakang
#>
param(
    [ValidateSet("belakang", "depan")][string]$Peran = "",
    [string]$Adapter = "",
    [string]$IpBelakang = "192.168.10.1",
    [string]$IpDepan = "192.168.10.2"
)
$ErrorActionPreference = "Stop"
if (-not $Peran) { $Peran = Read-Host "Komputer ini 'belakang' (server) atau 'depan' (kasir)?" }
$ip = if ($Peran -eq "belakang") { $IpBelakang } else { $IpDepan }

$kartu = @(Get-NetAdapter -Physical | Where-Object { $_.Status -ne "Disabled" } | Sort-Object Name)
if (-not $Adapter) {
    Write-Host "Kartu jaringan di komputer ini:"
    for ($i = 0; $i -lt $kartu.Count; $i++) {
        $a = $kartu[$i]
        Write-Host ("  [{0}] {1}  ({2}, {3})" -f ($i + 1), $a.Name, $a.InterfaceDescription, $a.Status)
    }
    $n = Read-Host "Nomor kartu yang tersambung KABEL ke komputer $(if ($Peran -eq 'belakang') { 'depan' } else { 'belakang' })"
    $Adapter = $kartu[[int]$n - 1].Name
}
Write-Host "Mengatur $Adapter = $ip/24 (tanpa gateway)" -ForegroundColor Cyan
Set-NetIPInterface -InterfaceAlias $Adapter -Dhcp Disabled
Get-NetIPAddress -InterfaceAlias $Adapter -AddressFamily IPv4 -ErrorAction SilentlyContinue | Remove-NetIPAddress -Confirm:$false
Get-NetRoute -InterfaceAlias $Adapter -DestinationPrefix "0.0.0.0/0" -ErrorAction SilentlyContinue | Remove-NetRoute -Confirm:$false
New-NetIPAddress -InterfaceAlias $Adapter -IPAddress $ip -PrefixLength 24 | Out-Null
Set-DnsClientServerAddress -InterfaceAlias $Adapter -ResetServerAddresses
Set-NetConnectionProfile -InterfaceAlias $Adapter -NetworkCategory Private -ErrorAction SilentlyContinue
# izinkan ping dari LAN supaya mudah dicek
if (-not (Get-NetFirewallRule -DisplayName "PosToko Ping LAN" -ErrorAction SilentlyContinue)) {
    New-NetFirewallRule -DisplayName "PosToko Ping LAN" -Protocol ICMPv4 -IcmpType 8 -RemoteAddress 192.168.10.0/24 -Action Allow -Direction Inbound | Out-Null
}
Write-Host "Selesai. Coba dari komputer lain: ping $ip" -ForegroundColor Green
