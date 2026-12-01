param(
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$SkipDriver
)

$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot

Write-Host "=== 1. Building Native C++20 Audio Engine & DriverSetup ===" -ForegroundColor Cyan
msbuild "$Root\native\ScamBluetooth.AudioEngine\ScamBluetooth.AudioEngine.vcxproj" `
    /p:Configuration=$Configuration /p:Platform=x64 /m
msbuild "$Root\native\ScamBluetooth.DriverSetup\ScamBluetooth.DriverSetup.vcxproj" `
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
msbuild "$Root\src\ScamBluetooth.App\ScamBluetooth.App.csproj" /restore /t:Publish /p:Configuration=$Configuration /p:Platform=x64 /p:RuntimeIdentifier=win-x64 /p:SelfContained=true /p:PublishDir="$PublishRoot\App\\" /m

Copy-Item "$Root\native\ScamBluetooth.AudioEngine\x64\$Configuration\ScamBluetooth.AudioEngine.dll" "$PublishRoot\Host\" -Force
Copy-Item "$Root\native\ScamBluetooth.DriverSetup\x64\$Configuration\ScamBluetooth.DriverSetup.exe" "$PublishRoot\App\" -Force

Write-Host "=== 4. Running .NET Core Tests ===" -ForegroundColor Cyan
dotnet test "$Root\tests\ScamBluetooth.Core.Tests\ScamBluetooth.Core.Tests.csproj" -c $Configuration

Write-Host "=== 5. Building WiX v5 MSI Installer ===" -ForegroundColor Cyan
$DriverOut = "$Root\driver\ScamBluetooth.SysVAD\x64\$Configuration\ScamBluetooth.SysVAD"
dotnet build "$Root\installer\ScamBluetooth.Installer\ScamBluetooth.Installer.wixproj" `
    -c $Configuration `
    -p:PublishAppDir="$PublishRoot\App\\" `
    -p:PublishHostDir="$PublishRoot\Host\\" `
    -p:PublishServiceDir="$PublishRoot\Service\\" `
    -p:NativeEngineOutDir="$Root\native\ScamBluetooth.AudioEngine\x64\$Configuration\\" `
    -p:DriverOutDir="$DriverOut\\" `
    -p:DriverSetupOutDir="$Root\native\ScamBluetooth.DriverSetup\x64\$Configuration\\"

Write-Host "Build abgeschlossen. MSI liegt unter installer\ScamBluetooth.Installer\bin\$Configuration\" -ForegroundColor Green
