# build.ps1 - compiles Perifericious (32-bit preferred: smaller footprint; Hid.cs is IntPtr/SafeHandle-clean) with the C# compiler that ships with Windows (.NET Framework 4.x). No SDK needed.
#   .\build.ps1            -> bin\Perifericious.exe (the app)
#   .\build.ps1 -Test X -Src A.cs,B.cs
#                          -> bin\test-X.exe from tests\X.cs + the core + the listed src files (console harness).
#                             The core is always included: Hid.cs, Devices.cs, DeviceException.cs, Json.cs, Core\*.cs.
#                             -Src entries are relative to src\ and may use wildcards (e.g. Drivers\*.cs).
#                             Without -Src: every src\*.cs (recursive) except App.cs/Ui*.cs.
#   .\build.ps1 -Installer -> bin\Perifericious.exe, then bin\Perifericious-Setup.exe (installer with the app embedded)
#   -Out <dir>             -> build into <dir> instead of bin\ (lets several builds run side by side)
# Model packs: every ..\devices\<family>\*.json is embedded as resource "devices/<family>/<file>" (app and test builds).
param([string] $Test, [string[]] $Src, [switch] $Installer, [string] $Out)
# 'powershell -File build.ps1 -Src a.cs,b.cs' delivers one joined string: split it so both call styles work.
if ($Src) { $Src = @($Src | ForEach-Object { $_ -split ',' } | ForEach-Object { $_.Trim() } | Where-Object { $_ }) }
$ErrorActionPreference = 'Stop'
$fw  = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$csc = "$fw\csc.exe"
$bin = if ($Out) { $Out } else { Join-Path $PSScriptRoot 'bin' }; New-Item -ItemType Directory -Force $bin | Out-Null
$srcDir = Join-Path $PSScriptRoot 'src'
$refs = @("$wpf\PresentationCore.dll", "$wpf\PresentationFramework.dll", "$wpf\WindowsBase.dll",
          "$fw\System.Xaml.dll", "$fw\System.Xml.dll", "$fw\System.Net.Http.dll", "$fw\System.Drawing.dll",
          "$fw\System.Windows.Forms.dll", "$fw\System.Core.dll", "$fw\Microsoft.CSharp.dll") | ForEach-Object { "/r:$_" }
$allSrc = Get-ChildItem $srcDir -Filter *.cs -Recurse | ForEach-Object FullName

# Model packs -> embedded resources (only files inside a family folder; loose files in devices\ are reference notes).
$packRoot = Join-Path (Split-Path $PSScriptRoot -Parent) 'devices'
$packs = @()
if (Test-Path $packRoot) {
    $packs = @(Get-ChildItem $packRoot -Directory | ForEach-Object {
        $fam = $_.Name
        Get-ChildItem $_.FullName -Filter *.json -File | ForEach-Object { "/resource:$($_.FullName),devices/$fam/$($_.Name)" }
    })
}

if ($Test) {
    if ($Src) {
        $core = @('Hid.cs', 'Devices.cs', 'DeviceException.cs', 'Json.cs') | ForEach-Object { Join-Path $srcDir $_ }
        $core += @(Get-ChildItem (Join-Path $srcDir 'Core') -Filter *.cs | ForEach-Object FullName)
        $listed = @($Src | ForEach-Object {
            $p = Join-Path $srcDir $_
            $hits = @(Get-ChildItem $p -ErrorAction SilentlyContinue | ForEach-Object FullName)
            if ($hits.Count -eq 0) { throw "No source file matches src\$_" }
            $hits
        })
        $files = @($core + $listed) | Select-Object -Unique
    } else {
        $files = @($allSrc | Where-Object { (Split-Path $_ -Leaf) -notmatch '^(App|Ui.*)\.cs$' })
    }
    $files = @($files) + (Join-Path $PSScriptRoot "tests\$Test.cs")
    & $csc /nologo /optimize+ /target:exe /platform:anycpu32bitpreferred "/out:$bin\test-$Test.exe" @refs @packs @files
} else {
    $icon = Join-Path $PSScriptRoot 'assets\app.ico'
    $iconArg = @(if (Test-Path $icon) { "/win32icon:$icon" })   # @(...) keeps it an array: splatting a lone string passed '/' to csc
    & $csc /nologo /optimize+ /target:winexe /platform:anycpu32bitpreferred "/out:$bin\Perifericious.exe" @iconArg @refs @packs @allSrc
    if ($LASTEXITCODE -eq 0 -and $Installer) {
        "Built Perifericious.exe ({0:N0} KB)" -f ((Get-Item "$bin\Perifericious.exe").Length / 1KB)
        $setupSrc = Join-Path $PSScriptRoot 'installer\Setup.cs'
        # the installer writes its own Version to Apps & features: it must be the app's version
        $verRx = 'public const string Version = "([^"]+)"'
        $appVer = [regex]::Match((Get-Content -Raw (Join-Path $srcDir 'UiMainWindow.cs')), $verRx).Groups[1].Value
        $setupVer = [regex]::Match((Get-Content -Raw $setupSrc), $verRx).Groups[1].Value
        if (-not $appVer -or $appVer -ne $setupVer) { throw "Version mismatch: UiMainWindow.cs has '$appVer', installer\Setup.cs has '$setupVer'" }
        # ... and the file version both exes show in Explorer (AssemblyInformationalVersion)
        $infoRx = 'AssemblyInformationalVersion\("([^"]+)"\)'
        $asmVer = [regex]::Match((Get-Content -Raw (Join-Path $srcDir 'AssemblyInfo.cs')), $infoRx).Groups[1].Value
        $setupInfo = [regex]::Match((Get-Content -Raw $setupSrc), $infoRx).Groups[1].Value
        if ($asmVer -ne $appVer -or $setupInfo -ne $appVer) { throw "Version mismatch: UiMainWindow.cs has '$appVer', AssemblyInfo.cs '$asmVer', installer\Setup.cs assembly info '$setupInfo'" }
        # ... the numeric file / assembly version (Explorer's "File version") of both exes: <version>.0
        foreach ($f in @((Join-Path $srcDir 'AssemblyInfo.cs'), $setupSrc)) {
            $txt = Get-Content -Raw $f
            foreach ($attr in 'AssemblyVersion', 'AssemblyFileVersion') {
                $v = [regex]::Match($txt, $attr + '\("([^"]+)"\)').Groups[1].Value
                if ($v -ne "$appVer.0") { throw "Version mismatch: $(Split-Path $f -Leaf) has $attr '$v', expected '$appVer.0' (UiMainWindow.cs: '$appVer')" }
            }
        }
        # ... and the User-Agent of the update check
        $ua = [regex]::Match((Get-Content -Raw (Join-Path $srcDir 'Updates.cs')), 'UserAgent = "Perifericious-update-check/([^"]+)"').Groups[1].Value
        if ($ua -ne $appVer) { throw "Version mismatch: Updates.cs UserAgent has '$ua', UiMainWindow.cs has '$appVer'" }
        & $csc /nologo /optimize+ /target:winexe /platform:anycpu32bitpreferred "/out:$bin\Perifericious-Setup.exe" `
            "/resource:$bin\Perifericious.exe,Perifericious.exe" @iconArg @refs $setupSrc
    }
}
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Get-Item "$bin\*.exe" | Sort-Object LastWriteTime -Descending | Select-Object -First 1 | ForEach-Object { "Built {0} ({1:N0} KB)" -f $_.Name, ($_.Length / 1KB) }
