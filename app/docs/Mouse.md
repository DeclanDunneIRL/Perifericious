# LogitechMouse (src\LogitechMouse.cs + src\LogitechReceivers.cs)

Logitech HID++ 2.0 mice on LIGHTSPEED, Unifying, Bolt and Nano receivers (device index 1..6, several mice per receiver),
plus wired / directly connected HID++ mice (device index 0xFF). Needs `Hid.cs`, `DeviceException.cs`, `Devices.cs`.

**Driver framework.** Since the driver refactor this module is reached through the plug-in `LogitechHidppDriver` (`src\Drivers\LogitechHidppDriver.cs`, id `logitech-hidpp`) and the device registry (`src\Core\DeviceRegistry.cs`); the UI should use the capability interfaces in `src\Core\Capabilities.cs` (IDpi, IReportRate, IOnboardProfiles, IBattery, IFirmwareInfo, IZoneLighting via `MouseDevice`; one candidate per receiver / wired interface, asleep slots are retried by the registry). The mouse catalog comes from `devices\logitech-hidpp\mice.json` (keys `wpids`, `usb_pids`, `features`) plus valid local packs. The static API below still works and is what the driver calls. Test builds with `-Src` always add the core (`Hid.cs`, `Devices.cs`, `DeviceException.cs`, `Json.cs`, `Core\*.cs`). How to add models: `docs\ADDING-DEVICES.md`.
**Verified on hardware: G305 on LIGHTSPEED receiver 046D:C53F only.** Everything else is built from Solaar / libratbag
sources and dry-run frame tests (`VerifiedOnHardware=false`).

All device calls are synchronous and thread-safe (per-mouse lock; mice sharing a receiver share one link whose requests are
serialized). Typical call 8-20 ms; worst case ~2 s timeout. Errors throw `DeviceException` (HID++ error replies throw the
subclass `HidppException` with `Code` and `Hidpp10`).

## Opening
| Member | Notes |
|---|---|
| `static List<LogitechMouse> OpenAll()` | Every awake mouse on every known receiver and wired interface. Dispose each. ~310 ms for one LIGHTSPEED receiver with the G305 (6 slots); +up to 0.7 s per sleeping paired mouse. |
| `static LogitechMouse TryOpen()` | Compat: one mouse (the one opened last time if still present, else the first), others disposed. `null` if none awake. |
| `static bool IsReceiverPresent` | A known receiver or a wired HID++ mouse is plugged in (enumeration only, nothing sent). |
| `static string LastProbeStatus` | Why nothing was found, e.g. "G305 / G304 LIGHTSPEED is asleep - move it to wake it up", "Logitech receiver not plugged in". |
| `static List<LogitechMouseSlot> AsleepMice` | Paired mice that did not answer (receiver pairing register says a mouse is there). `Connection`, `DeviceIndex`, `Wpid`, `Name`. |
| `static List<LogitechMouseSlot> LastProbeSlots` | Every slot looked at: `online`, `asleep`, `empty`, `not a mouse`, `HID++ 1.0`, `no answer`, `error: ...`. |
| `static IEnumerable<SupportedModel> Models` | Catalog (64 entries + one generic receiver entry). `Pids` = USB PIDs then wpids. Richer data: `LogitechReceivers.Catalog` (`Wpids`, `UsbPids`, `Features`). |
| `bool Ping()` | Still answering? No exception. On false, Dispose and re-open later. |
| `void Dispose()` | Releases this mouse's share of the receiver link. |

Discovery (all reads): enumerate `vid_046d` collections on page 0xFF00 (usage 1 = short 7 bytes, usage 2 = long 20 bytes),
grouped per USB interface. Receivers: Solaar `base_usb.py` PIDs (Bolt C548; Unifying C52B/C532; Nano C518/C51A/C51B/C521/C525/
C526/C52E/C52F/C531/C534/C535/C537; LIGHTSPEED C539/C53A/C53D/C53F/C541/C545/C547/C54D). For each slot the receiver register
0x2B5 pairing info is read (`10 FF 83 B5 2n-1` / Bolt `10 FF 83 B5 5n`) for wpid + kind; keyboards/numpads/headsets are never
pinged. Mouse/trackball/unknown slots are pinged (IRoot ping). Kept: HID++ >= 2.0 and DEVICE_NAME type mouse/trackball, or any
device with 0x2201/0x2202. Wired candidates: catalog USB PIDs or 0xC07D-0xC0FF (never keyboards 0xC3xx, headsets 0x0Axx, webcams);
long-only interfaces get every request as a long report. Replies from `devIdx ^ 0xFF` are accepted (Solaar).

## Identity and capabilities (cached at open; reading them never touches the device)
| Member | Notes |
|---|---|
| `Name`, `Firmware` | "G305 Lightspeed Wireless Gaming Mouse", "RQM 68.02.B0021, boot BOT 69.02.B0021" |
| `Wpid`, `ConnectionPid`, `LinkKind`, `ConnectionName`, `IsWired`, `Key` | 0x4074, 0xC53F, Lightspeed, "LIGHTSPEED receiver", false, stable per session |
| `DeviceIndex`, `ProtocolVersion`, `KindName` | 1, 4.2, "mouse" |
| `CatalogEntry`, `Model` | Catalog match (null/generic for unknown mice). `Model.VerifiedOnHardware` true only for the G305. |
| `HasDpi`, `HasExtendedDpi` | 0x2201 / 0x2202 (0x2202 preferred when present). |
| `HasReportRate`, `HasExtendedReportRate` | 0x8060 / 0x8061 (0x8061 preferred when present). |
| `HasOnboardProfiles` | 0x8100 (mode switch only). |
| `BatteryKind`, `HasBattery` | `MouseBatteryKind.Status` (0x1000), `Voltage` (0x1001), `Unified` (0x1004), `None`. |
| `HasLighting`, `LightingFeature`, `LightingZones`, `LightingVerifiedOnHardware` | Static colour possible on 0x8070/0x8071. **Untested: `LightingVerifiedOnHardware` is always false - the UI should hide it or label it experimental.** The G305 reports 0x8070 with zone 0 "Primary", effects Disabled/Static/Cycle/Breathe (read live), so `HasLighting` is true on it, but its pack says `"lighting": false` (libratbag lists `Leds=0` for it; same for the PRO X Superlight, whose LED feature Solaar marks internal), so `MouseDevice` does not offer `IZoneLighting` for these. |
| `CapabilitySummary` | Short text, e.g. "DPI, report rate, onboard profile mode, battery (status), static colour (untested)". |
| `List<MouseFeature> ListFeatures()`, `HasFeature(id)`, `FeatureIndexOf(id)` | Debug / feature IDs as `F_*` constants. |

## Battery
`MouseBattery ReadBattery()` -> `Percent`, `VoltageMv` (0 if not reported), `Charging` (`bool?`), `NextLevel`, `Source`.
0x1000 first (G305: coarse steps, e.g. 20%), else 0x1001 (voltage -> % via Solaar's table), else 0x1004.

## DPI (0x2201 or 0x2202, sensor 0)
| Member | Notes |
|---|---|
| `DpiOptions GetDpiOptions()` | Cached. G305: 200-12000 step 50 (237 values), `Default` 800. 0x2202 adds `Extended`, `SeparateY`, `HasLod`, `ValuesY`. `Snap(int)`. |
| `int GetDpi()` | Current DPI (X on 0x2202). |
| `int SetDpi(int dpi)` | Snaps, writes, returns read-back. 0x2202: X and Y get the same value, LOD kept. Works in onboard mode on the G305 (verified). Volatile. |

## Report rate (0x8060 or 0x8061)
| Member | Notes |
|---|---|
| `List<int> GetReportRateOptionsUs()` / `int GetReportRateUs()` / `int SetReportRateUs(int us, bool allowHostMode = false)` | Microseconds; 0x8061 goes down to 125 us (8000 Hz). `static int UsToHz(int us)`. |
| `List<int> GetReportRateOptionsMs()` / `int GetReportRateMs()` / `int SetReportRateMs(int ms, bool allowHostMode = false)` | Compat, whole ms only. `GetReportRateMs()` returns 0 when the mouse runs faster than 1000 Hz. `static int MsToHz(int ms)`. |

Onboard-mode rule (verified on the G305, applied to both features): a set that fails while the mouse is in onboard mode throws
"Report rate can only be changed with onboard profiles off (host mode)" unless `allowHostMode` is true; then it switches to
host mode (recorded in `OriginalOnboardMode`) and retries.

## Onboard mode (0x8100 - getMode/setMode/getCurrentProfile only, never profile memory)
| Member | Notes |
|---|---|
| `int GetOnboardMode()` | 1 = `ModeOnboard`, 2 = `ModeHost`, 0 = unsupported. |
| `void SetOnboardMode(int mode)` | Toggles mode only. Keeps the live DPI/rate (verified). |
| `int? OriginalOnboardMode` | Mode before this instance first changed it. |
| `int GetActiveProfile()` | Read-only. 0x0101 = ROM profile 1. |

## Lighting (0x8070 / 0x8071) - static colour only, NOT verified on hardware
| Member | Notes |
|---|---|
| `void SetStaticColor(int zone, byte r, byte g, byte b)` | `zone = -1` for all zones. 0x8070: reads and remembers LEDControl (fn 0x70), sets it to 1 (fn 0x80), then setZoneEffect fn 0x30 `[zone][staticIdx][R][G][B][0...]` (RAM: persist byte 0 as in Solaar; libratbag's flash flag is never used). 0x8071: onboard -> host mode if needed, SetSWControl `[01 03 04]`, then fn 0x10 `[zone][staticIdx][R][G][B][0 x7][01]`. |
| `void ReleaseLighting()` | 0x8070: restores the remembered LEDControl value. 0x8071: SetSWControl `[01 00 00]` and restores onboard mode if we changed it. |

Not implemented for 0x8071: Solaar's idle/power manager (`rgb_power.py`) and the PROFILE_MANAGEMENT path; colours may dim or
be overridden by the firmware's idle effect.

## Tests (`build.ps1 -Test mouse -Src LogitechMouse.cs,LogitechReceivers.cs,Devices.cs,DeviceException.cs`)
- `test-mouse.exe --dry`: 51 dry-run checks with a scripted fake link; frames compared byte-for-byte with frames derived from
  Solaar (0x2201, 0x2202 incl. Y/LOD, 0x8061 incl. the onboard-mode fallback, 0x8070, 0x8071, receiver pairing register, catalog).
- `test-mouse.exe`: dry-run + live G305 regression (records originals, DPI 1600->800->1600, report rate via host mode and via
  `allowHostMode`, onboard mode restored). `--readonly` skips writes. Only the G305 (wpid 0x4074 on C53F) is ever written.

## Sources
Solaar (pwr-Solaar/Solaar @ e7304c4): `lib/logitech_receiver/base_usb.py`, `base.py`, `receiver.py`, `hidpp10.py`, `hidpp20.py`,
`hidpp20_constants.py`, `hidpp10_constants.py`, `settings_templates.py`, `rgb_power.py`, `descriptors.py`, `docs/devices/*.txt`.
libratbag (libratbag/libratbag @ 1aec93b): `src/hidpp20.c`, `src/hidpp20.h`, `data/devices/logitech-*.device`.

## Fix pass notes
- Reader threads use `Read(15000)`: replies arrive immediately, idle wake-ups drop from 2/s to 2 per 15 s.
- `Dispose` takes the mouse lock, so it never releases the link under an in-flight request; later calls throw `DeviceException`.
  The link closes its handles when the last mouse on it is disposed.
- Host mode set from the UI's "Onboard profile" switch is intentionally kept after exit (it is what keeps a chosen polling rate);
  the UI says so. `OriginalOnboardMode` is still recorded for callers that want to restore.

## For the integrator
- `UiMousePage` still hard-codes "LIGHTSPEED receiver" and "The G305 only accepts..." - use `ConnectionName` and `Name`.
- Multi-mouse UI: use `OpenAll()` and `Key`; show `AsleepMice` with their catalog names.
- Polling chips: use the `Us` API to show 2000-8000 Hz on 0x8061 mice.
- `SupportedModel` has no wpid field; `Pids` mixes USB PIDs and wpids. A `Wpids` field in Devices.cs would make that explicit.
