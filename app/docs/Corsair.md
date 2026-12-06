# Corsair Bragi headsets - CorsairBragi.cs (+ CorsairVoid.cs shim)

Files: `src/CorsairBragi.cs` (protocol, model table, `CorsairBragiHeadset : IHeadset`), `src/CorsairVoid.cs` (compatibility shim
`CorsairVoidHeadset` for the current UI), `src/Devices.cs`, `src/DeviceException.cs`. Needs `Hid.cs`, WPF `WindowsBase`/`PresentationCore`
(for `System.Windows.Media.Color`). Test: `build.ps1 -Test corsair -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs` (EQ tests live in `tests\eq.cs`).

**Driver framework.** Since the driver refactor this module is reached through the plug-in `CorsairBragiDriver` (`src\Drivers\CorsairBragiDriver.cs`, id `corsair-bragi`) and the device registry (`src\Core\DeviceRegistry.cs`); the UI should use the capability interfaces in `src\Core\Capabilities.cs` (IBattery, IFirmwareInfo, ISidetone, IAutoOff, IMicState, IZoneLighting, IHostEq via `HeadsetDevice`). The model table is no longer in code: it is built from the packs `devices\corsair-bragi\*.json` (one file per model, verified models first, then by file name - so `Models` lists them in that order) plus valid local packs. The static API below still works and is what the driver calls. Test builds with `-Src` always add the core (`Hid.cs`, `Devices.cs`, `DeviceException.cs`, `Json.cs`, `Core\*.cs`). How to add models: `docs\ADDING-DEVICES.md`.

All instance methods lock internally (thread-safe) and block; call them off the UI thread. Errors: `DeviceException` (short, user-facing),
`NotSupportedException` for a capability the model lacks (check `Caps` first), `ArgumentOutOfRangeException` for bad arguments.

## Supported models

Only the VOID WIRELESS v2 is tested on hardware by this project (`VerifiedOnHardware = true`). Every other entry is built from the cited
sources and checked with dry-run frame tests only.

| Model | Receiver PIDs | Cable PIDs | Headset IDs (prop 0x12) | Sidetone | Mic | Lighting | Verified |
|---|---|---|---|---|---|---|---|
| VOID WIRELESS v2 | 2A08 | 2A09 | 2A09 | yes, 0x46: 0 = on; ANC write first | 0xA6 | alt, 20 B: Top, Bottom | **yes** |
| VOID MAX WIRELESS v2 | 2A05, 2A12 | - | 2A07, 2A10 | as VOID v2 | 0xA6 | alt, 20 B: Top, Bottom | no |
| HS80 MAX WIRELESS | 0A97, 2A0F, 2A0C | - | 0A96, 2A0E, 2A0B | 0x46: 0 = on, no ANC | 0xA6 | alt, **8 B**: Logo, Microphone | no |
| VIRTUOSO MAX WIRELESS | 2A02, 2A03 | - | 2A00, 2A01 | 0x46: 0 = on; ANC 0 only when enabling | - | alt, 20 B: 6 zones (Left 1-3, Right 1-3) | no |
| VIRTUOSO RGB WIRELESS XT | 0A64 | 0A62 | 0A62 | **0x46: 1 = on (inverted)** | 0x8E | planar 9 B: Logo, Microphone, Indicator | no |
| VIRTUOSO RGB WIRELESS SE | 0A3E | 0A3D, 0A3F | 0A3D, 0A3F | - | - | planar 9 B | no |
| VIRTUOSO RGB WIRELESS | shared | 0A41, 0A43 | 0A41, 0A43 | - | - | planar 9 B | no |
| HS80 RGB WIRELESS | shared | 0A69 | 0A69, 0A71 | - | 0xA6 | planar 9 B | no |

All models: battery 0x0F (per-mille), charging 0x10 (1 = charging), firmware 0x13, mode 0x03 (1 hardware / 2 software), auto-off
0x0D (enable) + 0x0E (ms). Cable route of XT / SE / Virtuoso additionally writes the timeout to 0x37 (best effort).

Shared receivers (OpenLinkHub "HEADSET DONGLE"): 0A64, 0A6B, 0A44, 0A42, 0A73, 0A3E, 0A40. The paired model is identified from the
headset's prop 0x12 answer; an unknown answer is reported in `Unrecognised` and nothing is written.

Address scheme: receiver route = 0x09 (headset behind the receiver; mode writes also go to 0x08 = the receiver). Cable route = 0x08
(VOID v2: 0x08 only; XT/SE/Virtuoso/HS80 RGB: 0x08, then 0x09 - HeadsetControl: the wired SE answers on 0x09 and refuses 0x08).
Interface: HID collection UsagePage 0xFF42 / Usage 0x01 of the listed PIDs (VOID v2 receiver: `mi_04&col01`).

Lighting layouts (both: raw cmd 0x0D open handle 0, then cmd 0x06 write `[00][len u32][...][packet]`):
- alt (resource 0x22): `0D 00 22`, write `06 00 [len] 12 00 [packet]`, R,G,B interleaved at each zone offset.
- planar (resource 0x01): `0D 00 01`, write `06 00 [len 9] [R0 R1 R2 G0 G1 G2 B0 B1 B2]`; LED 0 = Logo, 1 = Indicator, 2 = Microphone.
Colours are scaled by brightness (`Convert.ToByte(c * b / 100.0)`, half-to-even). Lighting is volatile and cannot be read back.

### Quirks / source conflicts
- **Virtuoso XT sidetone polarity**: HeadsetControl `corsair_virtuoso_xt.hpp` (hardware-verified on an XT) writes 0x46 = 1 to enable;
  OpenLinkHub `virtuosorgbXTW` writes 0 to enable (like the VOID). The code follows HeadsetControl. Unverified here.
- HeadsetControl restores hardware mode after every write on the XT/SE; Perifericious keeps software mode (same policy as the VOID v2,
  needed for host lighting). `ReleaseLighting()` goes back.
- HeadsetControl `corsair_void_v2w.hpp` writes ANC = 1 when turning sidetone off on all its models; Perifericious does that only on the
  VOID v2 family (verified: answers 0x05) and leaves the Virtuoso MAX's ANC mode (0-2) untouched, like OpenLinkHub `virtuosomaxW`.
- Virtuoso SE / Virtuoso / HS80 RGB Wireless sidetone is an audio-driver (ALSA/Windows) control per HeadsetControl README, not Bragi.
- OpenLinkHub forces the planar models' Microphone LED red while muted; Perifericious writes exactly the colours it is given.
- Probe: VOID v2 uses GET 0x12 as the liveness check (verified). Other models also need a GET 0x0F answer (HeadsetControl XT
  `resolveTarget`: a receiver answers identity properties for itself with no headset).

### Not supported
- Legacy (non-Bragi) Corsair headsets in HeadsetControl `corsair_void_rich.hpp` (VOID / VOID PRO / VOID RGB ELITE / HS70 etc., PIDs
  1B1C 1B27 0A14 0A16 0A17 0A1D 0A1A 1B2A 1B23 1B29 0A55 0A51 0A52 0A38 0A4F 0A2B 0A75 0A56): different protocol (`C9 64` battery,
  `FF 0B ...` feature-report sidetone, `C8` lights), per-PID names are not documented and none is attached; left to the `headsetcontrol`
  module. OpenLinkHub `voideliteW` / `voidelitedongle` (VOID ELITE WIRELESS 0A51/0A55) and `hs80rgb` (HS80 RGB USB 0A88) also use the
  legacy `C8/C9/CB` protocol.
- HS55 / HS65 / HS35: not in HeadsetControl or OpenLinkHub as Bragi devices.

## API (CorsairBragiHeadset)
| Member | Notes |
|---|---|
| `static IEnumerable<SupportedModel> Models` | Catalog (8 built-in entries from `devices\corsair-bragi\*.json` + local packs), `Module = Driver = "corsair-bragi"`. |
| `static IEnumerable<BragiModel> Table` | Protocol table (PIDs, zones, quirks). |
| `static List<IHeadset> OpenAll()` | One instance per present and awake headset, receivers first. Caller disposes. |
| `static BragiProbeResult Probe()` | Same, plus `AsleepReceivers` (receiver plugged in, headset off/asleep), `Unrecognised`, `HeadsetAsleep`, `AnyReceiverPresent`. ~40 ms per awake headset; up to ~1.5 s per receiver whose headset sleeps. |
| `static BragiProbeResult LastProbeStatus` | Result of the most recent probe. |
| `static bool IsAnyReceiverPresent` | Enumeration only, no traffic. |
| `SupportedModel Model`, `HeadsetCaps Caps`, `string Route` | Route `"Wireless"` / `"USB cable"`. |
| `BragiModel Protocol`, `int UsbPid`, `byte Address`, `int ReportedHeadsetId` | Diagnostics. |
| `HeadsetStatus ReadStatus()` | Read-only, ~230 ms on the VOID v2. Throws `DeviceException("Headset is off or asleep - turn it on")` if it stops answering: dispose and probe again. Fields a model lacks keep `*Known = false`. |
| `void SetSidetone(int percent)` | 0 = off (level untouched), 1-100 on at that level (device 0-1000). |
| `void SetAutoOff(int minutes)` | 0-90, 0 = never (stored timeout untouched). |
| `void SetLighting(Color[] zoneColors, int brightness)` | One colour per `Caps.LightingZones`; missing = black. Volatile. |
| `void ReleaseLighting()` | Prop 0x03 = 1 on headset (and receiver). Only on explicit user request. |

`HeadsetStatus` semantics are unchanged: `BatteryPercent` 0-100 only when `BatteryKnown` (implausible values are re-requested 3 times
and then reported unknown, never clamped), `SidetonePercent` is the stored level also while off, `AutoOffStoredMinutes` is the stored
timeout also while disabled, `MicBoomUp` true = boom up / muted, `SoftwareMode` true = prop 0x03 == 2.

## Compatibility shim (CorsairVoidHeadset)
Unchanged signatures used by `UiHeadsetPage`: `IsReceiverPresent` (any supported receiver), `TryOpen()` (VOID v2 routes first, then any
other model; null if none answers), `Route`, `ReadStatus()`, `SetSidetone`, `SetAutoOff`, `SetLighting(top, bottom, brightness)`
(= zones 0 and 1), `ReleaseToHardwareMode()`, `Dispose()`. It now also implements `IHeadset` and exposes `Model`, `Caps`, `Inner`.
Integrator: the headset page title is hard-coded "VOID Wireless v2" and lighting shows Top/Bottom; switch it to `Model.Name` and
`Caps.LightingZones`, hide sidetone/mic controls when `Caps` says so, and use `Probe().AsleepReceivers` for the "asleep" message.

## Caveats
- Every write first switches the headset (and receiver when wireless) to software mode (prop 0x03 = 2), like HeadsetControl /
  OpenLinkHub. It stays there until `ReleaseLighting()` or power-off. VOID v2 live test: sidetone and auto-off persist in hardware mode.
- Do not run alongside iCUE (both fight over the same interface and mode). The device page now says so while iCUE runs
  ("iCUE is running. It can change these settings back. Quit it from the tray for the best results.", `src\VendorApps.cs`).
- Poll `ReadStatus()` no faster than every ~5 s (8-9 round trips).
- Two identical receivers on one PC are treated as one device (grouped by PID + interface).

## Sources
- Sapd/HeadsetControl (commit beab03c, 2026-12-01): `lib/devices/corsair_void_v2w.hpp`, `lib/devices/corsair_virtuoso_xt.hpp`,
  `lib/devices/corsair_void_rich.hpp`, `lib/devices/corsair_device.hpp`, `README.md`.
- jurkovic-nikola/OpenLinkHub (commit 039b1df, 2026-12-02): `src/devices/devices.go`, `voidV2W`, `voidV2dongle`, `hs80maxW`,
  `hs80maxdongle`, `virtuosomaxW`, `virtuosomaxdongle`, `virtuosorgbXTW`, `virtuosorgbXTWU`, `virtuosoW`, `virtuosoWU`, `virtuosoSEW`,
  `virtuosoSEWU`, `hs80rgbW`, `hs80rgbWU`, `headsetdongle`, `voideliteW`, `hs80rgb`.
- ckb-next `src/daemon/bragi_proto.h` (master).

## Live test log (2026-12-02, VOID WIRELESS v2 via 2A08)
Probe(all) 36 ms, 1 headset, headset reports prop 0x12 = 0x2A09. Before: battery 92 %, fw 0.17.319, sidetone on 91 %, auto-off 10 min,
hardware mode. Sidetone 20 % read back 20 %, restored to on 91 %. Auto-off 30 min read back 30, restored to 10 (stored 10). Mode restored
to hardware; final status identical to the start. No lighting writes.

## Sidetone ceiling (verified 2026-12-06, VOID WIRELESS v2, firmware 0.17.319)
- Prop 0x47 (sidetone level) accepts 0..1000 in steps of 10; `SetSidetone(100)` writes 1000, so the app's 100 % is the
  firmware's maximum.
- 1010 and 1100 were rejected with status 0x01; a GET of 0x47 afterwards showed the value unchanged.
- Tested with `tests\bragiset.cs`; the level was restored to 1000 and the headset put back in hardware mode (0x03 = 1,
  `test-bragiset.exe hwmode`) afterwards.
- UI: at 100 % the sidetone row says "That's the headset's maximum. Want it louder?" and links to **Hear mic through Windows**
  (On this PC card). With the boom up (0xA6 = 1, `MicBoomUp`) it says "Mic is muted (boom up), so you won't hear yourself."
  instead. See `docs\Sidetone.md`.

## Probe tools (hardware, run by hand)
Neither is part of any test run. `bragiread` goes through every Bragi headset found and prints `ReadStatus()` for each; `bragiset` uses the first one found and does not read the status.

| Tool | Build | What it sends |
|---|---|---|
| `tests\bragiread.cs` | `build.ps1 -Test bragiread -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs` | GET requests only. `test-bragiread.exe` reads 03 46 47 D1 A6; `test-bragiread.exe <hex> ...` reads the listed properties; `test-bragiread.exe scan` sweeps 0x00-0xFF. |
| `tests\bragiset.cs` | `build.ps1 -Test bragiset -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs` | `test-bragiset.exe <0-65535>` (VOID WIRELESS v2 only, it refuses other models): first switches to software mode like every app write (`EnterSoftwareMode`: 0x03 = 2 on the receiver, then the headset, unless 0x03 is already 2), then writes 0x46 = 0 (sidetone on, VOID polarity) and 0x47 = level, and reads both back. `test-bragiset.exe hwmode` writes 0x03 = 1 (headset, then receiver) to put the headset back under its own control; it has no model check and acts on the first Bragi headset found. Record the original values with `bragiread` first (`test-bragiread.exe 03 46 47`), restore the level with this tool and finish with `hwmode`. |

`scan` on the VOID WIRELESS v2 (2026-12-06): properties 0x02 0x03 0x0D 0x0E 0x0F 0x10 0x11 0x12 0x13 0x3E 0x46 0x47 0x48 0x53
0x92 0xA6 0xB6 0xCD 0xD0 answer. Not decoded yet: 0x48 = 0, 0x53 = 4021, 0x92 = 0, 0xB6 = 0, 0xCD = 0, 0xD0 = 1.
0x53 read 4007 later the same day with the battery lower (84 %), so it is probably battery voltage in mV.

0x48 write test (2026-12-06, `test-bragiset.exe prop 48 1`, software mode): SET 0x48 = 1 answered status 0x05 (not
supported, like ANC 0xD1) and the value stayed 0. So 0x48 is read-only and is not a hidden sidetone gain. The restore write
also answered 0x05; the headset was put back in hardware mode and read back 03 = 1, 46 = 0, 47 = 1000, 48 = 0. The other
undecoded properties have never been written.

## Driver refactor additions

- `eq_device` pack key: the VOID WIRELESS v2 pack names "CORSAIR VOID WIRELESS v2", which turns on the host EQ card (`IHostEq`)
  for it: the headset page links that playback device to the Equalizer page. The "On this PC" card (Hear mic through Windows +
  "Open Equalizer") is shown for every headset; it finds the Windows endpoint by the `eq_device` name, then vendor + name, then name,
  and hides the rows that find nothing.
- Shared receiver PIDs: the model of a fixed-PID entry is kept only if its `headset_ids` contain the ID the receiver reports;
  otherwise the model is looked up by the reported headset ID.
- `CorsairBragiHeadset` implements `IHeadsetControlMode` (software / hardware mode chip) and `IStateSnapshot`: it records
  the receiver and headset properties it can write (0xD1, sidetone 0x46 / level 0x47, auto-off 0x0D / time 0x0E, mode 0x03; unsupported 0xD1 / 0x37 are skipped, any other
  read failure marks the record incomplete) and restores them with the mode last, headset before receiver. The restore frames
  are a driverkit frame vector ("VOID WIRELESS v2 restore recorded state (wireless)").
- Not tested live in this pass: the VOID receiver 1B1C:2A08 was not attached, so only dry-run tests ran.
