<#
  updates.ps1 - check vendor firmware/driver feeds without vendor apps.

  Default: CHECK ONLY. Reads small public metadata files, compares with what is installed, prints a table.
  -Download <name>: downloads one official Corsair firmware package into .\downloads and verifies its
                    sha512 against the vendor feed. It never flashes anything.

  Sources (all public, no account, nothing about this PC is sent):
    Corsair : https://www.corsair.com/firmware-storage/firmware/public/mapping.json  (feed behind Corsair's web updater)
    Lenovo  : https://download.lenovo.com/catalog/<MachineType>_Win11.xml            (same catalog Lenovo's tools use)
    Logitech LIGHTSPEED, Bose NC 700, Razer BlackShark V2: no open feed exists (see notes printed at the end).
#>
param([string] $Download)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$ua = @{ 'User-Agent' = 'perifericious-update-check/0.1' }
function Get-Json($u) { Invoke-RestMethod -Uri $u -Headers $ua -TimeoutSec 20 }
function Get-Xml($u) {
    # Decode bytes ourselves: PowerShell 5 mis-decodes Lenovo's UTF-8 byte-order mark.
    $bytes = (Invoke-WebRequest -Uri $u -Headers $ua -TimeoutSec 20 -UseBasicParsing).RawContentStream.ToArray()
    [xml]([Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF))
}
function Compare-Ver($a, $b) { try { ([version]$a).CompareTo([version]$b) } catch { [string]::Compare($a, $b) } }

$rows = New-Object System.Collections.Generic.List[object]
function Add-Row($vendor, $device, $installed, $latest, $note) {
    $status = if (-not $installed -or -not $latest) { '?' } elseif ((Compare-Ver $installed $latest) -ge 0) { 'up to date' } else { 'UPDATE AVAILABLE' }
    $rows.Add([pscustomobject]@{ Vendor = $vendor; Device = $device; Installed = $installed; Latest = $latest; Status = $status; Note = $note })
}

# ---------------- Corsair ----------------
$corsairBase = 'https://www.corsair.com/firmware-storage/firmware/public'
$present = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue | Where-Object InstanceId -match '^USB\\VID_1B1C&PID_([0-9A-F]{4})$' |
    ForEach-Object { [Convert]::ToInt32($Matches[1], 16) }

# Installed versions: ask the device first, else fall back to the newest line in iCUE's log.
$installed = @{}
if (-not ('Bragi' -as [type])) { Add-Type -Path "$here\Bragi.cs" }
foreach ($r in @(@{ pid = 10760; ifc = 'pid_2a08&mi_04&col01'; addr = 8 }, @{ pid = 10761; ifc = 'pid_2a09&mi_01&col01'; addr = 8 }, @{ pid = 10761; ifc = 'pid_2a08&mi_04&col01'; addr = 9 })) {
    if ($installed[$r.pid]) { continue }
    $d = [Bragi]::Open('vid_1b1c', [string[]]@($r.ifc), [byte[]]@($r.addr), [string[]]@('probe'))
    if ($d) { try { $f = $d.Get(0x13); if ($f -and $f[0] -eq 0) { $installed[$r.pid] = '{0}.{1}.{2}' -f $f[2], $f[3], ($f[4] -bor ($f[5] -shl 8)) } } finally { $d.Dispose() } }
}
$log = Get-ChildItem "$env:LOCALAPPDATA\Corsair\Logs\CUE5\*.log" -ErrorAction SilentlyContinue | Sort-Object LastWriteTime -Descending
# iCUE logs versions as a header line followed by 'Application: "x"' / 'Application-Dongle: "y"' lines.
foreach ($l in $log) {
    if ($installed[10760] -and $installed[10761]) { break }
    $fromLog = @{}; $hdr = $null
    # iCUE keeps its current log open, so read with shared access.
    $fs = New-Object IO.FileStream($l.FullName, 'Open', 'Read', 'ReadWrite')
    $text = try { (New-Object IO.StreamReader($fs)).ReadToEnd() } finally { $fs.Dispose() }
    foreach ($line in ($text -split "`r?`n")) {
        if ($line -match 'VOID WIRELESS V2( DONGLE)? firmware versions:') { $hdr = if ($Matches[1]) { 'dongle' } else { 'headset' }; continue }
        if ($hdr -and $line -match '^Application(-Dongle)?: "([\d.]+)"') {
            $pid_ = if ($Matches[1] -or $hdr -eq 'dongle') { 10760 } else { 10761 }
            $fromLog[$pid_] = $Matches[2]; continue
        }
        $hdr = $null
    }
    foreach ($k in $fromLog.Keys) { if (-not $installed[$k]) { $installed[$k] = $fromLog[$k] + ' (iCUE log)' } }
}

try {
    $map = Get-Json "$corsairBase/mapping.json"
    $wanted = @($present) + @($installed.Keys) | Sort-Object -Unique
    foreach ($e in $map.devices | Where-Object { $wanted -contains $_.'usb-pid' }) {
        $fw = Get-Json ($corsairBase + $e.'firmware-url')
        foreach ($pkg in $fw.packages.PSObject.Properties) {
            $latest = $pkg.Value.provides.application
            $inst = $installed[[int]$e.'usb-pid']
            Add-Row 'Corsair' $e.'model-name' ($inst -replace ' \(iCUE log\)$', '') $latest ("{0} released {1:yyyy-MM-dd}{2}" -f $pkg.Value.source, [datetime]$pkg.Value.'release-date', $(if ($inst -match 'iCUE log') { '; installed version from iCUE log (device not plugged in)' }))
            if ($Download -and $pkg.Value.source -ieq $Download) {
                $dir = New-Item -ItemType Directory -Force (Join-Path $here 'downloads')
                $dest = Join-Path $dir $pkg.Value.source
                Invoke-WebRequest -Uri "$corsairBase/fw/$($pkg.Value.source)" -Headers $ua -OutFile $dest -UseBasicParsing
                $want = ($pkg.Value.integrity -replace '^sha512-', '')
                $sha = [Security.Cryptography.SHA512]::Create()
                $s = [IO.File]::OpenRead($dest); try { $got = [Convert]::ToBase64String($sha.ComputeHash($s)) } finally { $s.Dispose() }
                if ($got -ne $want) { Remove-Item $dest; throw "sha512 mismatch for $($pkg.Value.source) - file deleted" }
                Write-Host "Downloaded and verified (sha512): $dest  [not flashed]"
            }
        }
    }
} catch { Add-Row 'Corsair' 'feed' $null $null "feed check failed: $($_.Exception.Message)" }

# ---------------- Lenovo (BIOS + drivers for this laptop) ----------------
$cs = Get-CimInstance Win32_ComputerSystem
if ($cs.Manufacturer -match 'LENOVO') {
    $mt = ($cs.Model -replace '[^0-9A-Z]', '').Substring(0, 4)
    try {
        $cat = Get-Xml "https://download.lenovo.com/catalog/${mt}_Win11.xml"
        $bios = (Get-CimInstance Win32_BIOS).SMBIOSBIOSVersion
        $drivers = Get-CimInstance Win32_PnPSignedDriver | Where-Object HardWareID
        foreach ($p in $cat.packages.package) {
            try { $x = Get-Xml $p.location } catch { continue }
            $pk = $x.Package; $title = $pk.Title.Desc.'#text'; if (-not $title) { $title = [string]$pk.Title.Desc }
            if ($pk.DetectInstall._Bios) {
                $lvl = @($pk.DetectInstall._Bios.Level)[0] -replace '\*', ''
                Add-Row 'Lenovo' $title $bios $pk.version $null
                $rows[$rows.Count - 1].Status = if ($bios -like "$lvl*") { 'up to date' } else { 'UPDATE AVAILABLE' }
            } elseif ($pk.DetectInstall._Driver) {
                $hw = @($pk.DetectInstall._Driver.HardwareID)[0].'#cdata-section'; if (-not $hw) { $hw = [string]@($pk.DetectInstall._Driver.HardwareID)[0] }
                $want = ([string]$pk.DetectInstall._Driver.Version) -replace '\^', ''
                $have = ($drivers | Where-Object { $_.HardWareID -like "$hw*" } | Select-Object -First 1).DriverVersion
                if ($have) { Add-Row 'Lenovo' $title $have $want $null }
            }
        }
    } catch { Add-Row 'Lenovo' "catalog $mt" $null $null "catalog check failed: $($_.Exception.Message)" }
}

$rows | Sort-Object Vendor, Status, Device | Format-Table Vendor, Device, Installed, Latest, Status -AutoSize -Wrap | Out-String -Width 200
$rows | Where-Object Note | ForEach-Object { "  {0}: {1}" -f $_.Device, $_.Note } | Select-Object -Unique
@'

No open update feed (check these in the vendor's own updater when you want to):
  Logitech LIGHTSPEED receiver 046D:C53F + G mouse : updates only via G HUB; fwupd/LVFS explicitly does not support LIGHTSPEED.
  Bose NC 700                                       : cloud OTA behind the Bose app / btu.bose.com; no static firmware files.
  Razer BlackShark V2 HyperSpeed                   : Razer standalone updater / Synapse; not on LVFS.
'@
