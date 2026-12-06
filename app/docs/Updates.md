# Updates module (src\Updates.cs)

Checks vendor feeds and can download + checksum-verify a package. **Never flashes, runs or installs anything.**
Build deps: `Hid.cs` (not used, always compiled), `DeviceException.cs`, `Updates.cs`, `Json.cs` (the shared JSON reader, moved out of Updates.cs; `build.ps1 -Test updates -Src DeviceException.cs,Updates.cs` adds it automatically together with the rest of the core). Refs already in build.ps1 (System.Net.Http, System.Xml, System.Core). No WMI, no PowerShell.

## API (namespace Perifericious)

```csharp
static class UpdateChecker
  Task<List<UpdateItem>> CheckAsync(IDictionary<string,string> installedOverrides, IProgress<string> progress)
  Task<string> DownloadAsync(UpdateItem item, string folder, IProgress<double> progress)
  bool  VerifyFile(string path, string sha512Base64, string sha256Hex)
  void  VerifyOrDelete(string path, string sha512Base64, string sha256Hex)
  const string UserAgent = "Perifericious-update-check/0.3.0"

enum UpdateStatus { UpToDate, UpdateAvailable, Unknown, NoFeed }

class UpdateItem   // plain fields
  string Vendor, Device, Installed /*null=unknown*/, Latest /*null*/, Note /*null*/
  UpdateStatus Status
  DateTime? ReleaseDate        // vendor release date (date only)
  string DownloadUrl           // null if none; only set when a checksum is also set
  string Sha512Base64          // Corsair
  string Sha256Hex             // Lenovo
  long   DownloadSize          // bytes, 0 = unknown
  string VendorPageUrl         // never null; open in browser
```

- **CheckAsync** - runs Corsair, Lenovo and local scans concurrently (~1.3 s measured, all network). Never throws for network/feed failures; they become `Unknown` rows with a `Note`. Returns rows sorted: UpdateAvailable, UpToDate, Unknown, NoFeed, then vendor, device. Safe to call from any thread; `progress` (may be null) gets short status strings on thread-pool threads - marshal to UI.
  - `installedOverrides` (may be null): versions read live from devices. Keys `"corsair:10760"` (VOID WIRELESS V2 receiver, 0x2A08) and `"corsair:10761"` (headset, 0x2A09), value like `"0.17.319"`. Missing keys fall back to the newest iCUE log (`%LOCALAPPDATA%\Corsair\Logs\CUE5`, read with shared access); such rows get Note "installed version from iCUE log (device not reachable now)".
  - Always contains NoFeed rows for Logitech G305 LIGHTSPEED, Bose NC 700, Razer BlackShark V2 HyperSpeed (with VendorPageUrl).
  - Lenovo rows only on Lenovo PCs. Packages that don't apply to this hardware/OS are omitted.
- **DownloadAsync** - streams `DownloadUrl` into `folder` (created if missing) as `<name>.part`, verifies sha512/sha256, renames to the URL's file name and returns the full path. `progress` 0..1. Throws `DeviceException` (file deleted) on: no URL, no checksum, HTTP error, checksum mismatch. Overwrites an existing file of the same name. Ask the user before calling it (it is a download of vendor firmware/driver installers; show `DownloadSize` first - driver packages can be hundreds of MB).
- **VerifyFile** - true if the file matches every hash given (`sha512-` prefix accepted; sha256 hex case-insensitive); false if no hash given.
- **VerifyOrDelete** - VerifyFile, else delete + throw `DeviceException("Checksum mismatch - the downloaded file was deleted")`.

## How status is decided (soundness)
- Corsair: numeric dotted compare of installed vs feed `provides.application`. Unknown if either is missing.
- Lenovo: each package descriptor's `DetectInstall` and `Dependencies` trees (And/Or/Not, `_Driver`, `_PnPID`, `_Bios`, `_OS`, `_WindowsBuildVersion`, `_CPUAddressWidth`, `_RegistryKey`, `_RegistryKeyValue`) are evaluated three-valued (true/false/unknown) against present PnP devices (SetupAPI hardware IDs + `DEVPKEY_Device_DriverVersion`), the BIOS version and the registry (64- and 32-bit views). Version specs: `A^` = A or newer, `A^B` = range, `A` = exact.
  - DetectInstall true -> UpToDate. Dependencies false -> row omitted (BIOS: Unknown).
  - **UpdateAvailable only** when DetectInstall is false, Dependencies are true, AND a present device / the BIOS / a registry version is provably older than required. Everything else -> Unknown with a Note (e.g. `_ExternalDetection` packages that Lenovo checks with its own exe).
- Live result on this PC: 15 of 19 applicable Lenovo packages compared (prototype: 3), 4 Unknown, 0 false UpdateAvailable.

## Caveats
- Lenovo catalog URL uses the first 4 chars of `SystemProductName` (machine type, "82WR") and `_Win11`/`_Win10` by build.
- Logitech/Bose/Razer have no public feed: the UI should show a "Open vendor page" button for NoFeed rows.
- Version strings in `Latest` for multi-driver Lenovo packages show the version required for the device actually present.

## Fix pass notes
- Override key `logitech:g305` (live mouse firmware) is shown as the installed version on the G305 no-feed row.
- Result order: UpdateAvailable, Unknown, NoFeed, UpToDate.
- Lenovo `_Bios`: only an installed BIOS provably OLDER than the package level (same 4-char family, numeric build, e.g. KWCN45WW < KWCN54WW)
  counts as evidence for "update available". Newer -> Unknown with note "Installed BIOS is newer than Lenovo's package"; incomparable -> Unknown.
  `internal static int CompareBiosLevels(string bios, IList<string> levels)` -> -1 older / +1 newer-or-equal / 0 can't tell.
- `_RegistryKey` disposes the opened key.
