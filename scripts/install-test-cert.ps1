# Creates a local Test-Signing certificate for ScamBluetooth.SysVAD.sys during development/testing.
# Requires Administrator privileges. For production distribution, sign with an EV Code Signing / WHQL certificate.
param(
    [string]$DriverDir = "$PSScriptRoot\..\driver\ScamBluetooth.SysVAD\x64\Release\ScamBluetooth.SysVAD"
)

$ErrorActionPreference = "Stop"

Write-Host "Erstelle lokales Test-Zertifikat für ScamBluetooth.SysVAD..." -ForegroundColor Cyan
$cert = New-SelfSignedCertificate `
    -Type CodeSigningCert `
    -Subject "CN=ScamBluetooth Test Driver Signing" `
    -CertStoreLocation "Cert:\LocalMachine\My" `
    -NotAfter (Get-Date).AddYears(3)

Export-Certificate -Cert $cert -FilePath "$env:TEMP\ScamTestCert.cer" | Out-Null
Import-Certificate -FilePath "$env:TEMP\ScamTestCert.cer" -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
Import-Certificate -FilePath "$env:TEMP\ScamTestCert.cer" -CertStoreLocation "Cert:\LocalMachine\TrustedPublisher" | Out-Null

$sysFile = Join-Path $DriverDir "ScamBluetooth.SysVAD.sys"
$catFile = Join-Path $DriverDir "ScamBluetooth.SysVAD.cat"

if (Test-Path $sysFile) {
    Set-AuthenticodeSignature -FilePath $sysFile -Certificate $cert | Out-Null
}
if (Test-Path $catFile) {
    Set-AuthenticodeSignature -FilePath $catFile -Certificate $cert | Out-Null
}

Write-Host "Hinweis: Aktiviere für unsignierte/testsignierte Kernel-Treiber in einer Admin-Konsole:" -ForegroundColor Yellow
Write-Host "  bcdedit /set testsigning on" -ForegroundColor Yellow
Write-Host "Anschließend Windows neu starten und die virtuelle Hardware mit 'pnputil /add-driver ScamBluetooth.SysVAD.inf /install' registrieren." -ForegroundColor Yellow
