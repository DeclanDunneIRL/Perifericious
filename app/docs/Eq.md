# EQ and Boost (Equalizer APO) + presets

Files: `src/Audio/Eq.cs` (engine, endpoints, Boost math, install checks) and `src/Audio/EqPresets.cs` (presets).
Test: `build.ps1 -Test eq -Src Audio\Eq.cs,Audio\EqPresets.cs`, then run `bin\test-eq.exe`. It writes only to temp folders and only reads the registry.

Perifericious does not process audio itself. It writes text files for **Equalizer APO**, a free, open-source (GPL-2.0+) system-wide audio processing object, so the EQ works on **any Windows playback device**, not just Corsair ones.
Perifericious never downloads, installs, starts or configures Equalizer APO. It only:
- writes into APO's config folder. The installer makes that folder writable by Users: `Setup.nsi` runs `AccessControl::GrantOnFile "$INSTDIR\config" "(S-1-5-32-545)" "FullAccess"`;
- reads the registry.

All calls are fast file and registry I/O, so they are fine on the thread pool.

## Sources

Equalizer APO source: SourceForge `equalizerapo` trunk, read through the GitHub mirror `github.com/mirror/equalizerapo` at commit `53d885f7` (version 1.4).

- Wiki, "Configuration reference": https://sourceforge.net/p/equalizerapo/wiki/Configuration%20reference/ . It covers the syntax of Preamp, Filter (PK/LSC/HSC with Q since 1.2.1), GraphicEQ (since 1.0), Device (since 0.7), Include, Channel and Stage.
- `FilterEngine.cpp`:
  - Reads `config.txt` from HKLM `SOFTWARE\EqualizerAPO` `ConfigPath`.
  - Each line is `Key: value`. The key is trimmed and **case-sensitive**.
  - Files are read as UTF-8, with an ANSI fallback. A BOM would become part of the first key, so Perifericious never writes one.
  - The config folder **and its subfolders** are watched (`FindFirstChangeNotificationW(configPath, true, ...)`), so changes apply instantly, with no restart.
- `filters/IncludeFilterFactory.cpp`: a relative `Include:` path is resolved against the folder of the file that contains it.
- `filters/DeviceFilterFactory.cpp`, `matchDevice`. Perifericious's port is `EqualizerApo.MatchDevice`.
  - A pattern is space-separated words, and `;` separates alternatives.
  - **All** words of one alternative must be found, as case-insensitive substrings, in `"<connection> <device> <guid>"`.
  - A word containing `{` is compared with the string *with* the GUID. Other words are compared with the string without it.
  - `all` matches every device.
  - At the end of an included file the match state goes back to true (`endOfFile`), so the `Device:` lines in our files never affect the user's own lines.
- `DeviceAPOInfo.cpp` (Configurator / Device Selector):
  - Endpoints live under `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render\{guid}`.
  - Connection name: `Properties\{a45c254e-df1c-4efd-8020-67d146a850e0},2`. Device name: `Properties\{b3f8fa53-0004-438e-9003-51a46e139bfc},6`.
  - `getDeviceString()` = connection + " " + device + " " + guid. The Editor's Device dialog writes exactly this (`Editor/guis/DeviceFilterGUIDialog.cpp`).
  - The Configurator marks a device by writing an APO CLSID into its `FxProperties` value `{d04e05a6-594b-4fb6-a80d-01af5eed7d1d},N`, where N = 1/2/5/6/7 (LFX/GFX/SFX/MFX/EFX).
  - The CLSIDs are in `helpers/RegistryHelper.h`: pre-mix `{EACD2258-FCAC-4FF4-B36D-419E924A6D79}`, post-mix `{EC1CC9CE-FAED-4822-828A-82A81A6F018F}`.
  - Windows "Disable all enhancements" is `FxProperties\{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5` != 0.
  - `DeviceState` 0x10000000 also means disabled.
- `filters/BiQuadFilterFactory.cpp` and `filters/BiQuad.cpp`:
  - Line format: `ON <type> Fc <f> Hz Gain <g> dB Q <q>`.
  - Coefficients are the RBJ cookbook ones. `EqMath.BandDb` uses the same formulas.
  - **Quirk:** a frequency written with exactly 3 decimals (for example `12.345`) is read as a thousands separator (Room EQ Wizard compatibility), so it becomes 12345. Perifericious writes at most 2 decimals.
- `filters/PreampFilterFactory.cpp`: `Preamp: <x> dB`. Several preamps add up.
- `filters/GraphicEQFilterFactory.cpp`: `GraphicEQ: f g; f g; ...`.
- `Setup/Setup.nsi`:
  - Registry `ConfigPath`/`InstallPath`.
  - The Configurator is now `DeviceSelector.exe`. Older versions used `Configurator.exe`; Setup.nsi deletes it.
  - At the end of setup, Setup.nsi runs `DeviceSelector.exe /i`.
  - It creates `VSTPlugins` **empty**: no plug-ins are bundled.

## Files Perifericious owns

All paths are inside APO's config folder. Everything else there belongs to the user and is never changed.

| File | Content |
|---|---|
| `config.txt` (user's) | Only one line is added: `Include: perifericious.txt`, appended once. All other bytes stay exactly as they were, including BOM, ANSI and LF line ends. If the file does not end with a newline, a CRLF is added before our line. If `config.txt` is missing, it is created with just that line. An existing line differing only in spacing or case, like `Include:PERIFERICIOUS.TXT`, is accepted as ours. |
| `perifericious.txt` | Index, regenerated from the folder: a 2-line header, then one `Include: perifericious\<stem>.txt` per device, sorted by file name. If a `perifericious.txt` that Perifericious did not write exists, writes fail with `DeviceException`. |
| `perifericious\<stem>.txt` | One file per device, shown below. `<stem>` = `<device>-<connection>-<first 8 GUID digits>` for an endpoint, e.g. `bose-nc-700-hp-headphones-cb8d6a53`, or the slug of a pack name, e.g. `corsair-void-wireless-v2`. |

Per-device file. Lines end in CRLF, the encoding is UTF-8 without BOM, and the text is ASCII except for device and preset names:
```
# Perifericious EQ - generated file, changes here are overwritten
# preset: Bass Boost
# boost: 2 dB (headroom 6 dB)
Device: Headphones Bose NC 700 HP {cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}
Preamp: -4 dB
GraphicEQ: 32 6; 64 5; 125 4; 250 2; 500 0; 1000 0; 2000 0; 4000 0; 8000 0; 16000 0
Filter: ON PK Fc 1000 Hz Gain 3 dB Q 1.41
Filter: ON LSC Fc 105 Hz Gain -4.5 dB Q 0.71
```
- The `Device:` value for an endpoint is APO's own device string: connection, device and `{GUID}`. The GUID word makes the match exact even when two devices share a name. `;` and control characters become spaces; every word is still a substring, so the match still works.
- A model-pack name target (`eq_device`, e.g. `CORSAIR VOID WIRELESS v2`) is written as given and matches by words.
- **One EQ per device.** Writing a device deletes our other files that point at the same device: either the same pattern, or a known endpoint (`ListOutputs(true)`) that both patterns match. A pack-name file and an endpoint file for the same headset therefore never stack.
- **Migration from OpenPeriph (0.1 / 0.2).** Before 0.3 the app was called OpenPeriph and used other names. Reads understand
  every old layout until the next write or remove (`MigrateOld`, under the same lock), which moves it to the current one:
  - 0.2: `Include: openperiph.txt`, the index `openperiph.txt` (header `# OpenPeriph EQ index ...`), device files
    `openperiph\<stem>.txt` (header `# OpenPeriph EQ ...`) and `openperiph\config-state`;
  - 0.1: `openperiph.txt` holding the VOID EQ itself (also what `voidctl.ps1` writes), `openperiph-<slug>.txt` files and
    their own `Include: openperiph-*.txt` lines in `config.txt`.

  Order, so APO goes straight from the old files to the new ones: every old EQ is copied to `perifericious\<stem>.txt` (same
  stem, same text apart from the header; a file already there wins) and `config-state` with it; the index is rebuilt; then
  config.txt is rewritten once (temp file + `File.Replace`, retried): `Include: openperiph.txt` becomes
  `Include: perifericious.txt` **in the same place with the same line ending** (dropped if ours is already there), and the
  0.1 per-device Include lines go. Only then are the old files deleted. A file in `openperiph\` that 0.2 did not write stays.
  An `openperiph.txt` without "OpenPeriph" in it is not ours: it and its Include line are never touched.
  `RemoveAll()` also removes every old file and line, so `config.txt` goes back to the user's bytes whichever version wrote it.
- **A known limit.** If the user's `config.txt` has a `Device: X` line (not `all`) *above* our Include line, APO only follows our include for X. `CheckConfig()` reports this; Perifericious never edits the user's lines.

## API

### Endpoints and status (read-only)
| Member | Notes |
|---|---|
| `List<ApoEndpoint> EqualizerApo.ListOutputs(bool includeAbsent)` | Playback endpoints from the registry. Order: default first, then active, then by name. The default comes from `IMMDeviceEnumerator.GetDefaultAudioEndpoint(eRender, eConsole)` through `[ComImport]`, with no new references. About 15 ms. |
| `ApoEndpoint` | `Guid`, `ConnectionName`, `DeviceName`, `State`, `IsPresent`, `IsActive`, `IsDefault`, `ApoEnabled`, `EnhancementsDisabled`, `DeviceString`, `DisplayName` ("Headphones (Bose NC 700 HP)"). |
| `FindOutputs(pattern, includeAbsent)` / `MatchDevice(deviceString, pattern)` | APO's matching rules. |
| `bool IsInstalled`, `string ConfigDir`, `string ConfiguratorPath` | `ConfigPath` value plus folder exists. `ConfiguratorPath` is display only; Perifericious never starts it, because it needs admin rights. |
| `ApoStatus StatusFor(ApoEndpoint)` / `StatusFor(string pattern)` | `NotInstalled`, `DeviceNotFound`, `NotEnabledOnDevice`, `EnhancementsDisabled`, `Ready`. `Ready` = installed + ticked + enhancements on. APO is only loaded after the reboot the Configurator asks for, and the registry cannot show whether that reboot has happened. |
| `string Describe(ApoStatus, label)` | One user-facing sentence. |
| `ConfigReport CheckConfig()` | `Included`; `GatedByDevice` (a user `Device:` line above our Include); `OtherPreampDb` (the user's ungated `Preamp:` sum, e.g. APO's default `-6 dB`, which cancels part of Boost); `Notes`. |

### Install guide (`ApoSetupGuide`)
- `DownloadUrl` = `https://sourceforge.net/projects/equalizerapo/`, the official project page. Downloads are hosted there.
- `Steps(deviceLabel)` returns the 4 steps:
  1. Download and install.
  2. In the Configurator / Device Selector, tick the device under Playback devices and press OK.
  3. Restart Windows.
  4. Come back and press "Check again".
- `Recheck(endpoint)` / `Recheck(pattern)` returns a fresh `ApoStatus`. It only reads the registry, so it is cheap enough for a button.

### Apply / read / remove
| Member | Notes |
|---|---|
| `Apply(EqSettings, ApoEndpoint)` | Writes the device file, the index and the Include line. Throws `DeviceException` (not installed / no permission / foreign `perifericious.txt`) or `ArgumentException` (not 10 gains). |
| `EqSettings Read(ApoEndpoint)` | Reads the endpoint's own file, or else a pack-name file whose pattern matches it. Returns null if there is none. |
| `Remove(ApoEndpoint)` | Deletes the matching files of ours and rewrites the index. |
| `RemoveAll()` | Takes Perifericious out completely: our files, our folder and our Include line. `config.txt` goes back byte-for-byte: our Include line, the newline we added before it, and a `config.txt` we created (now empty) are removed (`perifericious\config-state`). All writes are serialised by one lock and retry briefly on sharing violations. |
| `ApplyFor(EqSettings, pattern)`, `ReadFor(pattern)`, `RemoveFor(pattern)` | The same by pack name (`IHostEq.AudioDeviceName`). |
| `ApplyFor(gains, label, pattern)`, `ReadCurrentFor`, `ReadCurrentLabelFor`, `Apply(gains,label)`, `ReadCurrent()`, `ReadCurrentLabel()` | The old API used by today's EQ card. Unchanged. Gains-only writes **keep** the device's Boost and parametric bands. |
| `FileFor(pattern)` / `FileFor(endpoint)` | Path relative to the config folder, e.g. `perifericious\corsair-void-wireless-v2.txt`. |
| `BuildDeviceFile(pattern, settings)` | The exact file text, useful for a preview. |

`EqSettings`: `Gains` (10 values, dB, -12..+12, at `Bands` = 32, 64, 125, 250, 500, 1k, 2k, 4k, 8k, 16k Hz), `Bands` (`List<EqBand>`), `BoostDb` (0..12, **default 0**) and `Label`.
`EqBand`: `Type`, written as `Peak`/`LowShelf`/`HighShelf` and read as PK/LSC/HSC; `FreqHz` 20..20000; `GainDb` -12..+12; `Q` 0.1..10; at most 10 bands.
Writes clamp values to these limits. Preset files are validated strictly instead.

### Boost and headroom (`EqMath`)
```
curve(f)  = graphic(f) + sum of parametric bands(f)
            graphic: linear in dB on a log-frequency axis between the 10 nodes, held at the edge values outside them
            bands:   APO's RBJ biquads, evaluated at 48 kHz
peak      = max(0, max of curve(f) over 20 Hz..20 kHz)
            241 log-spaced points + the 10 nodes + every band's Fc, rounded UP to 0.01 dB
headroom  = peak
Preamp    = Boost - headroom        (the "Preamp:" line)
net peak  = Preamp + peak = Boost   (the loudest frequency, relative to the original signal)
```
- With Boost 0, the EQ alone can never push a full-scale signal past 0 dBFS. This is the task's `boost - max(positive EQ gain)`, extended to the true curve peak so that overlapping graphic and parametric boosts are counted.
- For example, graphic +4 dB and PK +4 dB at 1 kHz need 8 dB of headroom, not 4.
- Shelves with Q above 0.707 overshoot slightly, and the overshoot is counted.
- `Analyze(settings)` returns `EqHeadroom { PeakDb, HeadroomDb, BoostDb, PreampDb, NetPeakDb, Risk, Summary }`.
- `ClipRisk(boost)`, for the clipping-risk indicator:

  | Boost | Risk | Meaning |
  |---|---|---|
  | 0 | `None` | |
  | up to +3 dB | `Low` | loud peaks may distort |
  | above +3 dB | `High` | loud audio will distort |

- The user's own `Preamp:` lines are not part of the result. See `CheckConfig().OtherPreampDb`.
- **Labels the UI must show:** `EqualizerApo.BoostWarning`, which says Boost can distort and that high volume can damage hearing. Boost defaults to 0.
- **No limiter.** Equalizer APO has no limiter or compressor command; the wiki command list has none. It bundles no plug-ins: Setup.nsi creates an empty `VSTPlugins` folder. A limiter would need a third-party VST that Perifericious cannot ship or install, so none is offered. `EqualizerApo.NoLimiterNote` says so.

## Presets (`EqPresets`, `IcuePresets`)
- `EqPreset { Name; double[] Gains; string Source ("Built-in" | "iCUE" | "User"); List<EqBand> Bands }`.
- `EqPresets.BuiltIn` returns copies of: Flat, Bass Boost, Bass Reduce, Vocal / Clear Chat, FPS Footsteps, Treble Boost, Loudness, Podcast. All are graphic-only and within +-12 dB.
- `EqPresets.LoadAll(problems)` returns built-ins, then iCUE, then user presets. If two have the same name, the first one wins.
- `IcuePresets.Load()` returns the iCUE presets from `%APPDATA%\Corsair\CUE5\eq_presets\*.cuelibrary`:
  - the limited library comes first, then unlimited v3/v2/v1;
  - duplicates and damaged files are skipped;
  - gains are clamped to +-12 dB;
  - if there are no iCUE presets, it returns the built-ins instead.
- User presets live in `%APPDATA%\Perifericious\eq\<slug>.json` (copied from `%APPDATA%\OpenPeriph\eq` on the first start of 0.3,
  see `Core\AppPaths.cs`). A slug collision gets `-2`, `-3`, and so on.

  | Call | Behaviour |
  |---|---|
  | `SaveUser(p, overwrite)` | A built-in name is refused. A duplicate name is refused unless `overwrite`. |
  | `RenameUser(old, new)` | Changes the name and the file. |
  | `DeleteUser(name)` | Deletes the file. |
  | `Export(p, path)` | Any preset, built-in or iCUE included. |
  | `Import(path)` | Validates and saves. A taken name becomes " (2)", " (3)", ... |

  All of them throw `DeviceException` with a short reason.
- `LoadUser(problems)` skips malformed files and adds `EqPresetProblem { File, Reason }` for each. It never throws. The reasons it reports:
  - invalid JSON;
  - not an object;
  - missing or unsupported version;
  - missing name;
  - not 10 gains;
  - gain out of range;
  - bad `bands_hz`;
  - bad band type, frequency, gain or Q;
  - duplicate name.

Preset file format (ASCII, non-ASCII escaped as `\uXXXX`; a BOM is tolerated when reading):
```json
{
  "perifericious_eq_preset": 1,
  "name": "My preset",
  "bands_hz": [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000],
  "gains_db": [6, 5.5, 4.5, 2.5, 0.5, 0, 0, 0, 0, 0],
  "parametric": [
    { "type": "PK", "freq_hz": 3000, "gain_db": 2, "q": 1.41 }
  ]
}
```
`bands_hz` and `parametric` are optional. Files saved by OpenPeriph (0.1/0.2) use the key `"openperiph_eq_preset"`: they still load, and saving one writes the new key.

## Caveats
- An EQ only sounds once the device is ticked in APO's Configurator and Windows has restarted.
- On this PC the VOID endpoint ("Headset Earphone (CORSAIR VOID WIRELESS v2 Gaming Headset)") has **Disable all enhancements** set. `StatusFor` therefore returns `EnhancementsDisabled` for it after APO is installed and ticked, and the UI should point the user to the device's Sound properties.
- Bluetooth hands-free endpoints ("Headset (... Hands-Free)") are separate endpoints from the stereo "Headphones (...)" ones, so each needs its own EQ.
- Equalizer APO versions older than 1.2.1 ignore `Q` on LSC/HSC and use their default slope instead.
