<#
  voidctl - tiny open controller for the CORSAIR VOID WIRELESS v2 (no iCUE needed)

  voidctl status                 battery, charging, firmware, sidetone, sleep timer, mic boom
  voidctl sidetone <0-100>       0 = off
  voidctl sleep <0-90>           auto-off minutes, 0 = never
  voidctl eq list                EQ presets found in iCUE's library (for migrating off iCUE)
  voidctl eq apply <preset|g1,g2,...,g10>
                                 write a 10-band EQ (32 Hz..16 kHz, -12..+12 dB) to Equalizer APO
  voidctl eq off                 flat EQ
  voidctl updates                check vendor firmware feeds (read-only, see updates.ps1)

  Quit iCUE before using write commands: both programs talking to the headset at once will fight.
#>
param([Parameter(Position = 0)] [string] $Command = 'status',
      [Parameter(Position = 1, ValueFromRemainingArguments)] [string[]] $Rest)

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
if (-not ('Bragi' -as [type])) { Add-Type -Path "$here\Bragi.cs" }
$spec = Get-Content "$here\devices\corsair-void-wireless-v2.json" -Raw | ConvertFrom-Json
function P([string] $name) { [byte][Convert]::ToInt32($spec.properties.$name.id, 16) }

function Open-Headset {
    $d = [Bragi]::Open($spec.vid, [string[]]$spec.routes.interface, [byte[]]$spec.routes.addr, [string[]]$spec.routes.name)
    if (-not $d) {
        # Distinguish "receiver plugged in, headset off/asleep" from "nothing connected".
        $rx = [Bragi]::Open($spec.vid, [string[]]@($spec.routes[0].interface), [byte[]]@(8), [string[]]@('receiver'))
        if ($rx) { $rx.Dispose(); throw 'Receiver connected, but the headset is not answering: turn it on (it may have auto-slept), then try again.' }
        throw 'VOID WIRELESS v2 not found. Plug in the receiver (and turn the headset on) or connect the USB cable.'
    }
    $d
}

function Read-Prop($d, [string] $name) {
    $r = $d.Get((P $name))
    if (-not $r -or $r[0] -ne 0) { return $null }
    $r
}

function Enter-SoftwareMode($d) {
    # Writes require software mode (HeadsetControl does the same: receiver, then headset).
    $mode = Read-Prop $d 'mode'
    if ($mode -and $mode[1] -eq 2) { return }
    if ($d.Addr -eq 9) { [void]$d.Set((P 'mode'), [byte[]]@(2), 8) }
    [void]$d.Set((P 'mode'), [byte[]]@(2))
}

function Assert-Ok($r, [string] $what) {
    if (-not $r) { throw "$what : no reply from headset" }
    if ($r[0] -ne 0) { throw ("{0} : headset returned status 0x{1:X2}" -f $what, $r[0]) }
}

function Show-Status {
    $d = Open-Headset
    try {
        $bat = Read-Prop $d 'battery'; $chg = Read-Prop $d 'charge_state'; $fw = Read-Prop $d 'firmware'
        $stm = Read-Prop $d 'sidetone_mute'; $stl = Read-Prop $d 'sidetone_level'
        $slp = Read-Prop $d 'sleep_enabled'; $slt = Read-Prop $d 'sleep_timeout'; $mic = Read-Prop $d 'mic_boom_up'
        $mode = Read-Prop $d 'mode'
        [ordered]@{
            Device    = "$($spec.name) via $($d.Route)"
            Battery   = if ($bat) { '{0:N1}%' -f ($bat[1] / 10) } else { 'n/a' }
            Charging  = if ($chg) { if ($chg[1] -eq 1) { 'yes' } else { "no (state $($chg[1]))" } } else { 'n/a' }
            Firmware  = if ($fw) { '{0}.{1}.{2}' -f $fw[2], $fw[3], ($fw[4] -bor ($fw[5] -shl 8)) } else { 'n/a' }
            Sidetone  = if ($stm -and $stl) { if ($stm[1] -eq 0) { '{0}%' -f [int]($stl[1] / 10) } else { 'off' } } else { 'n/a' }
            AutoOff   = if ($slp -and $slt) { if ($slp[1] -eq 1) { '{0} min' -f [int]($slt[1] / 60000) } else { 'never' } } else { 'n/a' }
            Mic       = if ($mic) { if ($mic[1] -eq 1) { 'boom up (muted)' } else { 'boom down (live)' } } else { 'n/a' }
            Mode      = if ($mode) { $spec.properties.mode.values."$($mode[1])" } else { 'n/a' }
        }
    } finally { $d.Dispose() }
}

function Set-Sidetone([int] $pct) {
    if ($pct -lt 0 -or $pct -gt 100) { throw 'sidetone must be 0-100' }
    $d = Open-Headset
    try {
        Enter-SoftwareMode $d
        $off = [byte]$(if ($pct -eq 0) { 1 } else { 0 })
        # ANC must be off for sidetone on ANC models; the VOID v2 has no ANC and answers 0x05 (unsupported).
        $anc = $d.Set((P 'anc'), [byte[]]@($off))
        if ($anc -and $anc[0] -ne 0 -and $anc[0] -ne 5) { Assert-Ok $anc 'ANC toggle' }
        Assert-Ok $d.Set((P 'sidetone_mute'), [byte[]]@($off)) 'sidetone toggle'
        if ($pct -gt 0) {
            $level = $pct * 10                                                  # device range 0-1000, steps of 10
            Assert-Ok $d.Set((P 'sidetone_level'), [Bragi]::U16($level)) 'sidetone level'
        }
        $chk = Read-Prop $d 'sidetone_level'
        "Sidetone set to $pct%  (headset now reports level $($chk[1]) / 1000)"
    } finally { $d.Dispose() }
}

function Set-Sleep([int] $min) {
    if ($min -lt 0 -or $min -gt 90) { throw 'sleep must be 0-90 minutes' }
    $d = Open-Headset
    try {
        Enter-SoftwareMode $d
        Assert-Ok $d.Set((P 'sleep_enabled'), [byte[]]@([byte]$(if ($min -eq 0) { 0 } else { 1 }))) 'sleep enable'
        if ($min -gt 0) { Assert-Ok $d.Set((P 'sleep_timeout'), [Bragi]::U32([long]$min * 60000)) 'sleep timeout' }
        if ($min -eq 0) { 'Auto-off disabled' } else { "Auto-off after $min min" }
    } finally { $d.Dispose() }
}

# ---------------- RGB lighting (protocol from OpenLinkHub voidV2W.go) ----------------
$NamedColors = @{ red = 'FF0000'; green = '00FF00'; blue = '0000FF'; white = 'FFFFFF'; cyan = '00FFFF'; magenta = 'FF00FF'
                  yellow = 'FFFF00'; orange = 'FF6000'; purple = '8000FF'; pink = 'FF2080'; off = '000000' }

function ConvertTo-Rgb([string] $c) {
    $hex = if ($NamedColors.ContainsKey($c.ToLower())) { $NamedColors[$c.ToLower()] } else { $c.TrimStart('#') }
    if ($hex -notmatch '^[0-9a-fA-F]{6}$') { throw "Unknown colour '$c'. Use #RRGGBB or: $($NamedColors.Keys -join ', ')" }
    [byte[]]@([Convert]::ToByte($hex.Substring(0, 2), 16), [Convert]::ToByte($hex.Substring(2, 2), 16), [Convert]::ToByte($hex.Substring(4, 2), 16))
}

function Set-Rgb([string[]] $a) {
    if (-not $a -or -not $a[0]) { throw 'usage: voidctl rgb <colour> [bottom-colour] [brightness 0-100]   e.g. rgb red | rgb #00ffff purple | rgb white 30 | rgb off' }
    $bright = 100
    if ($a.Count -gt 1 -and $a[-1] -match '^\d{1,3}$') { $bright = [math]::Min(100, [int]$a[-1]); $a = $a[0..($a.Count - 2)] }
    $top = ConvertTo-Rgb $a[0]
    $bottom = if ($a.Count -gt 1) { ConvertTo-Rgb $a[1] } else { $top }
    $data = New-Object byte[] 20                                 # colour packet: top R,G,B = 0..2, bottom R,G,B = 3..5
    for ($i = 0; $i -lt 3; $i++) { $data[$i] = [byte]($top[$i] * $bright / 100); $data[3 + $i] = [byte]($bottom[$i] * $bright / 100) }
    $d = Open-Headset
    try {
        Enter-SoftwareMode $d
        [void]$d.Raw(0x0D, [byte[]](0x00, 0x22))                 # open lighting endpoint (handle 0); "already open" is fine
        $frame = [byte[]](@(0x00) + [Bragi]::U32($data.Length) + @(0x12, 0x00) + $data)   # handle 0, len, data type 0x0012, colours
        $r = $d.Raw(0x06, $frame)
        Assert-Ok $r 'colour write'
        'Lighting set: top #{0:X2}{1:X2}{2:X2}, bottom #{3:X2}{4:X2}{5:X2} at {6}% (kept until the headset powers off or iCUE takes over)' -f $data[0], $data[1], $data[2], $data[3], $data[4], $data[5], $bright
    } finally { $d.Dispose() }
}

# ---------------- EQ (host-side: the VOID v2 has no on-device EQ) ----------------
$Bands = $spec.eq.bands_hz

function Get-IcuePresets {
    $dir = Join-Path $env:APPDATA 'Corsair\CUE5\eq_presets'
    $out = [ordered]@{}
    # 'limited' is the library iCUE enables for this headset; other libraries fill in missing names.
    $files = @('limitedequalizerpresets', 'unlimitedv3equalizerpresets', 'unlimitedv2equalizerpresets', 'unlimitedequalizerpresets') |
        ForEach-Object { Join-Path $dir "$_.cuelibrary" } | Where-Object { Test-Path $_ }
    foreach ($f in $files) {
        [xml]$x = Get-Content $f -Raw
        foreach ($p in $x.cereal.value0.presets.ChildNodes) {
            if (-not $p.name -or $out.Contains($p.name)) { continue }
            $g = foreach ($s in $p.stages.ChildNodes) { [double]::Parse($s.InnerText, [Globalization.CultureInfo]::InvariantCulture) }
            if ($g.Count -eq 10) { $out[$p.name] = [double[]]$g }
        }
    }
    $out
}

function Get-EqApoConfigDir {
    $k = Get-ItemProperty 'HKLM:\SOFTWARE\EqualizerAPO' -ErrorAction SilentlyContinue
    if ($k -and $k.ConfigPath -and (Test-Path $k.ConfigPath)) { return $k.ConfigPath }
    $null
}

function Set-Eq([double[]] $gains, [string] $label) {
    if ($gains.Count -ne 10) { throw 'need exactly 10 band gains' }
    $gains = $gains | ForEach-Object { [math]::Max(-12, [math]::Min(12, $_)) }
    $cfg = Get-EqApoConfigDir
    if (-not $cfg) {
        throw "Equalizer APO is not installed. It is the open-source system EQ this tool drives (https://sourceforge.net/projects/equalizerapo/). Install it, tick the CORSAIR VOID headset in its Configurator, reboot, then run this again."
    }
    $main = Join-Path $cfg 'config.txt'
    # Once the Perifericious app manages the EQ ('Include: perifericious.txt'), writing the old file as well would run two
    # curves for the same headset (their gains add up). The app owns the EQ from then on.
    if ((Test-Path $main) -and (Select-String -Path $main -SimpleMatch 'Include: perifericious.txt' -Quiet)) {
        throw "The Perifericious app manages the equalizer on this PC now. Change it on its Equalizer page (it has the same presets)."
    }
    $inv = [Globalization.CultureInfo]::InvariantCulture
    $preamp = -[math]::Max(0, ($gains | Measure-Object -Maximum).Maximum)   # headroom so boosts don't clip
    $pairs = for ($i = 0; $i -lt 10; $i++) { '{0} {1}' -f $Bands[$i], $gains[$i].ToString('0.##', $inv) }
    # Kept on purpose: this is the OpenPeriph 0.1 file layout (openperiph.txt + 'Include: openperiph.txt'). The
    # Perifericious app recognises it and copies it into its own layout on its next EQ change, so do not rename it here.
    @(
        "# Written by openperiph voidctl - preset: $label"
        "Device: CORSAIR VOID WIRELESS v2"
        "Preamp: $($preamp.ToString('0.##', $inv)) dB"
        "GraphicEQ: $($pairs -join '; ')"
    ) | Set-Content -Encoding utf8 (Join-Path $cfg 'openperiph.txt')
    if (-not (Test-Path $main) -or -not (Select-String -Path $main -SimpleMatch 'Include: openperiph.txt' -Quiet)) {
        Add-Content -Encoding utf8 $main "`r`nInclude: openperiph.txt"
    }
    "EQ '$label' applied (Equalizer APO reloads it instantly): " + ($pairs -join ', ')
}

function Invoke-Eq([string[]] $a) {
    switch ($a[0]) {
        'list' {
            $p = Get-IcuePresets
            if (-not $p.Count) { return 'No iCUE presets found.' }
            foreach ($n in $p.Keys) { '{0,-16} {1}' -f $n, (($p[$n] | ForEach-Object { $_.ToString('+0.0;-0.0;0', [Globalization.CultureInfo]::InvariantCulture) }) -join ' ') }
        }
        'off' { Set-Eq ([double[]](0, 0, 0, 0, 0, 0, 0, 0, 0, 0)) 'flat' }
        'apply' {
            $arg = ($a | Select-Object -Skip 1) -join ' '
            if ($arg -match '^-?[\d.]+(\s*,\s*-?[\d.]+){9}$') {
                Set-Eq ([double[]]($arg -split '\s*,\s*' | ForEach-Object { [double]::Parse($_, [Globalization.CultureInfo]::InvariantCulture) })) 'custom'
            } else {
                $p = Get-IcuePresets
                $key = $p.Keys | Where-Object { $_ -ieq $arg } | Select-Object -First 1
                if (-not $key) { throw "Unknown preset '$arg'. Try: voidctl eq list" }
                Set-Eq $p[$key] $key
            }
        }
        default { 'usage: voidctl eq list | eq apply <preset|g1,...,g10> | eq off' }
    }
}

switch ($Command) {
    'status'   { Show-Status | Format-Table -HideTableHeaders -AutoSize | Out-String | Write-Output }
    'sidetone' { Set-Sidetone ([int]$Rest[0]) }
    'sleep'    { Set-Sleep ([int]$Rest[0]) }
    'eq'       { Invoke-Eq $Rest }
    'rgb'      { Set-Rgb $Rest }
    'updates'  { & "$here\updates.ps1" }
    default    { Get-Help $PSCommandPath }
}
