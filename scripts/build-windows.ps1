param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipDriver
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot

Write-Host "=== 1. Building Native C++20 Audio Engine (ScamBluetooth.AudioEngine.dll) ===" -ForegroundColor Cyan
msbuild "$Root\native\ScamBluetooth.AudioEngine\ScamBluetooth.AudioEngine.vcxproj" `
    /p:Configuration=$Configuration /p:Platform=x64 /m

if (-not $SkipDriver) {
    Write-Host "=== 2. Building WDM/KS Virtual Audio Driver (ScamBluetooth.SysVAD.sys) ===" -ForegroundColor Cyan
    msbuild "$Root\driver\ScamBluetooth.SysVAD\ScamBluetooth.SysVAD.vcxproj" `
        /p:Configuration=$Configuration /p:Platform=x64 /m
}

Write-Host "=== 3. Publishing .NET 8 Service, AudioHost, and WinUI 3 App ===" -ForegroundColor Cyan
$PublishRoot = "$Root\artifacts\publish\$Configuration"
dotnet publish "$Root\src\ScamBluetooth.Service\ScamBluetooth.Service.csproj" -c $Configuration -r win-x64 --self-contained true -o "$PublishRoot\Service"
dotnet publish "$Root\src\ScamBluetooth.AudioHost\ScamBluetooth.AudioHost.csproj" -c $Configuration -r win-x64 --self-contained true -o "$PublishRoot\Host"
dotnet publish "$Root\src\ScamBluetooth.App\ScamBluetooth.App.csproj" -c $Configuration -r win-x64 --self-contained true -o "$PublishRoot\App"

Copy-Item "$Root\native\ScamBluetooth.AudioEngine\x64\$Configuration\ScamBluetooth.AudioEngine.dll" "$PublishRoot\Host\" -Force

Write-Host "=== 4. Building WiX v4 MSI Installer ===" -ForegroundColor Cyan
$DriverOut = "$Root\driver\ScamBluetooth.SysVAD\x64\$Configuration\ScamBluetooth.SysVAD"
dotnet build "$Root\installer\ScamBluetooth.Installer\ScamBluetooth.Installer.wixproj" `
    -c $Configuration `
    -p:PublishAppDir="$PublishRoot\App\\" `
    -p:PublishHostDir="$PublishRoot\Host\\" `
    -p:PublishServiceDir="$PublishRoot\Service\\" `
    -p:NativeEngineOutDir="$Root\native\ScamBluetooth.AudioEngine\x64\$Configuration\\" `
    -p:DriverOutDir="$DriverOut\\"

Write-Host "Build abgeschlossen. MSI liegt unter installer\ScamBluetooth.Installer\bin\$Configuration\" -ForegroundColor Green
