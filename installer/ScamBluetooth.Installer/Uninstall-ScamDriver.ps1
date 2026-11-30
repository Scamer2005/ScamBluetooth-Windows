# Cleanly locates and removes ScamBluetooth.SysVAD from Windows Driver Store & PnP devices
$ErrorActionPreference = "SilentlyContinue"

$drivers = pnputil /enum-drivers | Out-String
$blocks = $drivers -split "(\r?\n){2,}"
foreach ($block in $blocks) {
    if ($block -match "ScamBluetooth\.SysVAD\.inf") {
        if ($block -match "Published Name\s*:\s*(oem\d+\.inf)" -or $block -match "Veröffentlichter Name\s*:\s*(oem\d+\.inf)") {
            $oemInf = $Matches[1]
            Write-Output "Removing ScamBluetooth driver package $oemInf..."
            pnputil /delete-driver $oemInf /uninstall /force | Out-Null
        }
    }
}

$devices = pnputil /enum-devices /class MEDIA | Out-String
$devBlocks = $devices -split "(\r?\n){2,}"
foreach ($db in $devBlocks) {
    if ($db -match "ROOT\\ScamBluetoothAudio") {
        if ($db -match "Instance ID\s*:\s*(.+)" -or $db -match "Instanz-ID\s*:\s*(.+)") {
            $instId = $Matches[1].Trim()
            pnputil /remove-device "$instId" | Out-Null
        }
    }
}
