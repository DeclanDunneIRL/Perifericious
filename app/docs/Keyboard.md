# Legion keyboards

Two HID families are supported. Pick one with `LegionKeyboards.DetectFamily()` (passive, see the end of this file).

| Family | Module | Class | Frames | Read-back |
|---|---|---|---|---|
| Spectrum per-key (Legion 7 / Pro 7 / 7S Gen 7-9) | `legion-spectrum` | `LegionKeyboard` (src\LegionKeyboard.cs) | 960-byte feature report 7 | yes |
| 4-zone RGB (Legion 5 / 5 Pro / Pro 5 2020-2024, LOQ 2023-2024, IdeaPad Gaming 2021-2022) | `legion-4zone` | `LegionKeyboard4Zone` (src\LegionKeyboard4Zone.cs) | 33-byte feature report 0xCC | **no (write-only)** |

Not supported: white-backlight-only Legion / IdeaPad / ThinkPad keyboards (off/low/high). Those are driven through Lenovo WMI /
the Lenovo keyboard driver, not HID, so this module cannot see or change them. Legion Gen 10 per-key keyboards (OpenRGB: 048D:C195, C197)
are outside LLT's C9xx detection mask and use other frames; they are not detected.


**Driver framework.** Both families are plug-ins: `LegionSpectrumDriver` (id `legion-spectrum`, priority 100: `SpectrumDevice` = IBrightness + IPerKeyEffects) and `Legion4ZoneDriver` (id `legion-4zone`, priority 90: `FourZoneDevice` = IZoneLighting + IZoneEffects, write-only) in `src\Drivers\`, used through `src\Core\DeviceRegistry.cs`. PIDs come from `devices\legion-spectrum\spectrum.json` and `devices\legion-4zone\4zone.json` (key `pids`) plus valid local packs; the built-in Spectrum PIDs stay a hard floor in code so a broken pack can never make a Spectrum keyboard a 4-zone candidate. `LegionKeyboards.DetectFamily()` and the static API below still work. Test builds with `-Src` always add the core (`Hid.cs`, `Devices.cs`, `DeviceException.cs`, `Json.cs`, `Core\*.cs`). Safety of the generic live check (tests\driverkit.cs): only brightness is written and restored; effects, profiles and the logo are profile memory and are only read.

---

# LegionKeyboard (src\LegionKeyboard.cs)

Lenovo Legion Spectrum per-key RGB keyboard (ITE 8258, USB 048D:C9xx, collection page 0xFF89 usage 0x07, 960-byte feature report 7). Verified on 048D:C988 (Legion Pro 7 16IRX8).
Protocol from Lenovo Legion Toolkit (SpectrumKeyboardBacklightController.cs, Native.cs). Build with `-Src Devices.cs,DeviceException.cs,LegionKeyboard.cs` (Devices.cs is needed for `Models`).
All methods are synchronous (each well under 1 s; SetProfile sleeps 100 ms), thread-safe (internal lock), and throw `DeviceException` on I/O failure. Call them off the UI thread.

## Detection / catalog
- Detection is LLT `Devices.GetSpectrumRGBKeyboard`: VID 0x048D, `(PID & 0xFF00) == 0xC900`, FeatureReportByteLength == 0x3C0 (960). So *every* such PID is found, not only C988; `TryOpen` then runs LLT's compatibility request (op D1).
- `static bool IsPresent()`: passive (HID enumeration + caps, nothing opened or sent).
- `static int PidFromPath(string hidPath)`: helper, -1 when absent.
- `static IEnumerable<SupportedModel> Models`: PIDs from OpenRGB `LenovoDevices.h` (its Gen 7/8/9 controller uses the same 07/CB/C0/03 frames):
  C988 Legion 7 / Pro 7 Gen 8 (**VerifiedOnHardware = true**), C987 7S Gen 8, C978 7 Gen 7, C977 7S Gen 7, C997 / C998 7 Gen 9 (all false).

## Open / info
| Member | Notes |
|---|---|
| `static LegionKeyboard TryOpen()` | null if no Spectrum keyboard (VID 048D, PID C9xx, feature len 960) or it fails the LLT compatibility check (op D1). Loads the key map. |
| `string Kind` | always `"Spectrum per-key"` (the 4-zone 0xCC/33-byte protocol does not apply to C988). |
| `string Product` | HID product string ("ITE Device(8258)"). |
| `int LayoutWidth, LayoutHeight` | key grid size (this laptop: 20 x 8). |
| `string LayoutName` | `"Full"` (22x9), `"KeyboardAndFront"` (20x8), `"KeyboardOnly"`. This laptop: KeyboardAndFront. |
| `string KeyboardLayout` | `"ANSI"`, `"ISO"`, `"JIS"`. This laptop: ISO. |
| `ushort[] KeyCodes`, `ushort[] ExtraKeyCodes` | key codes (108 main + 1 extra here). |
| `void Dispose()` | closes the handle. |

## Brightness / power
| Member | Notes |
|---|---|
| `const int MinBrightness = 0, MaxBrightness = 9` | device levels; 0 = off. |
| `int GetBrightness()` | 0..9. |
| `void SetBrightness(int level)` | 0..9 (ArgumentOutOfRange otherwise). Not persisted across Fn+Space brightness presses (the keyboard owns it). |
| `void Off()` | brightness 0, remembers the previous level. |
| `void On()` | restores the level remembered by Off()/SetBrightness (default 9). |

## Profiles (the 6 Fn+Space presets, stored in the keyboard)
| Member | Notes |
|---|---|
| `const int MinProfile = 1, MaxProfile = 6` | |
| `int GetProfile()` / `void SetProfile(int p)` | active profile 1..6. |
| `List<KeyboardEffect> GetProfileEffects(int p)` | parsed effects of profile p (does not change the active profile). |
| `byte[] GetProfileEffectsRaw(int p)` | raw 960-byte description; keep it for undo. |
| `void SetProfileEffectsRaw(byte[] raw)` | write back a raw description (undo). Byte-exact restore was verified live. |
| `void SetProfileEffects(int p, IList<KeyboardEffect> effects)` | write a custom effect list to profile p (LLT encoding). |
| `void ResetProfileToDefault(int p)` | factory default for profile p (LLT op C9). **Not tested live**, and it overwrites the user's profile. |

## Effects (whole keyboard, written into the ACTIVE profile, so they survive reboots like LLT/Vantage do)
| Member | Notes |
|---|---|
| `void SetStaticColor(byte r, byte g, byte b)` / `SetStaticColor(System.Windows.Media.Color c)` | one static colour on every key (Always effect). |
| `void SetEffect(EffectKind kind, Rgb? color, int speed)` | `speed` 1..3 (out of range means 2). `color` null means random colours (not allowed for Static). Rainbow kinds ignore `color`. |
| `enum EffectKind` | `Static, Breathing (ColorPulse), Wave (ColorWave, left to right), RainbowWave (left to right), RainbowSpiral (clockwise), ColorChange, Smooth, Rain, Ripple, Typing` |
| `struct Rgb(byte r, byte g, byte b)` | |
| `class KeyboardEffect` | `Type (KeyboardEffectType), Speed, Direction, Clockwise, ColorMode (0 none / 1 random / 2 list), Colors, Keys` |

Tested live with readback and restore: Static, Breathing, RainbowWave. The other kinds use the same verified encoding and the field rules from LLT's effect editor, but they were not written live.

## Logo
`bool GetLogo()` (op A5, reads true here) / `void SetLogo(bool on)` (op A6, **not tested live**).

## Caveats
- Firmware quirk (seen live, not in LLT): the reply to an effect read (op CC) holds the result of the *previous* CC request, and a CC request for profile p makes the keyboard report p as active. The module handles this. It repeats the read until the profile byte matches, then re-selects the active profile. Do not call `RawQuery(0xCC, ...)` directly.
- If Lenovo Vantage / LLT is running, writes may be overwritten or fail.
- Effects that need the PC to keep sending frames (Aura Sync / screen sync) are not supported. Audio effects (AudioBounce/AudioRipple, in profiles 5 and 6 here) can be read and restored but are not offered by `SetEffect`.
- Speed numbering (1..3) is the raw device value, as LLT labels it. Which end is fastest has not been checked.

## Undo + shutdown (fix pass)
- `static bool IsRestorable(byte[] ccReply)`: true when a `GetProfileEffectsRaw` reply can be written back by `SetProfileEffectsRaw` (pure check, sends nothing).
  Live: profiles 4-6 yes; profiles 1-3 carry extra bytes past the effect list (offsets ~769-880) and are not restorable.
- UI: before the first effect write to a profile per session it keeps the raw description and offers "Restore original"; it confirms when the
  profile has several layers, and confirms with "can't be undone" when the profile is not restorable.
- After `Dispose` every call throws `DeviceException("Keyboard connection is closed")` (no NullReferenceException); `Product` returns null.

---

# LegionKeyboard4Zone (src\LegionKeyboard4Zone.cs)

4-zone RGB keyboards of Legion 5 / 5 Pro / Pro 5, LOQ and IdeaPad Gaming laptops (ITE, USB 048D:C9xx, collection page 0xFF89 usage 0xCC,
33-byte feature report, report ID 0xCC). **Not tested on hardware** (no such keyboard here): every catalog entry is VerifiedOnHardware = false.
Build with `-Src Devices.cs,DeviceException.cs,LegionKeyboard.cs,LegionKeyboard4Zone.cs`. Synchronous, thread-safe, `DeviceException` on I/O failure.

Sources:
- LenovoLegionToolkit `LenovoLegionToolkit.Lib/Native.cs` (`LENOVO_RGB_KEYBOARD_STATE`), `Controllers/RGBKeyboardBacklightController.cs`
  (`Convert`, `CreateOffState`, `SendToDevice` = one `HidD_SetFeature`), `System/Devices.cs` (`GetRGBKeyboard`: 048D, PID & 0xFF00 == 0xC900, feature length 0x21).
- 4JX/L5P-Keyboard-RGB `driver/src/lib.rs` (`KNOWN_DEVICE_INFOS`, `build_payload`, speed 1..4, brightness 1..2).
- OpenRGB `Controllers/LenovoControllers/Lenovo4ZoneUSBController/*` (same frame layout).

## Frame (33 bytes, byte 0 = report ID)
`CC 16 | effect | speed | brightness | z1 R G B | z2 R G B | z3 R G B | z4 R G B | 00 | waveLTR | waveRTL | 00 x13`
- effect: 1 Static, 3 Breathing, 4 Wave, 6 Smooth. speed 1 (slowest) .. 4 (fastest), sent as 0 for Static (LLT). brightness 1 low, 2 high.
- Zones are left to right. They are filled only for Static and Breathing; otherwise LLT sends FF FF FF (L5P sends 00, ignored by the firmware).
- Off = LLT `CreateOffState`: `CC 16` followed by 31 zero bytes.

## API
| Member | Notes |
|---|---|
| `static LegionKeyboard4Zone TryOpen()` | null when absent. **Sends nothing** (L5P re-sends its state on open; we do not). |
| `static bool IsPresent()` | passive (enumeration only). |
| `void SetState(FourZoneEffect effect, int speed, int brightness, Color[] zones, FourZoneDirection direction)` | one frame. `zones`: 4 `System.Windows.Media.Color` (required for Static/Breathing, ignored otherwise). `direction` only for Wave (None = LeftToRight). ArgumentException / ArgumentOutOfRangeException on bad input. |
| `void SetStaticColor(Color c, int brightness)` | Static, same colour in all 4 zones. |
| `void Off()` | LLT off frame. |
| `bool ReapplyLast()` | re-sends `LastSet` (e.g. "turn back on" after Off); false when nothing was set in this session. |
| `FourZoneState LastSet` | what Perifericious last wrote in this process (`Off, Effect, Speed, Brightness, Zones, Direction, SetAt`), or null. |
| `bool CanReadState` | always false. |
| `static byte[] EncodeState(...)`, `static byte[] EncodeOff()` | pure encoders (used by the dry-run tests). |
| `const MinSpeed 1, MaxSpeed 4, MinBrightness 1, MaxBrightness 2, ZoneCount 4, ReportLen 33, ReportId 0xCC` | |
| `enum FourZoneEffect { Static=1, Breathing=3, Wave=4, Smooth=6 }`, `enum FourZoneDirection { None, LeftToRight, RightToLeft }` | |
| `string Kind` ("4-zone RGB"), `string Product`, `int Pid`, `Dispose()` | |
| `static IEnumerable<SupportedModel> Models` | 11 entries from L5P `KNOWN_DEVICE_INFOS`: C995 Pro 5 2024, C994 Legion 5 2024, C993 LOQ 2024, C985 Pro 5 2023, C984 Legion 5 2023, C983 LOQ 2023, C975 Legion 5 2022, C973 IdeaPad Gaming 2022, C965 Legion 5 2021, C963 IdeaPad Gaming 3 2021 (15ACH6), C955 Legion 5 2020. (OpenRGB labels C985/C984 as "Legion 5 2023" / "2023 IdeaPad"; L5P's labels are used.) |

## Write-only: what the UI must show
No source reads the 4-zone state (no GetFeature request exists in LLT, L5P or OpenRGB), and this module never sends one. The keyboard's
current lighting (set by Fn+Space, Vantage, or before Perifericious started) is **unknown**. The UI must label values as
"last set by Perifericious" (from `LastSet`, with `SetAt`) and show nothing / "unknown" when `LastSet` is null. There is no undo of the
pre-existing state: it cannot be read, so it cannot be restored.

## Detection safety
A collection is 4-zone only when: VID 048D, `(PID & 0xFF00) == 0xC900` (LLT), feature length exactly 33 (LLT `0x21`), usage page 0xFF89 (L5P),
the PID is not a known Spectrum PID (C977, C978, C987, C988, C997, C998), and that PID has no 960-byte (Spectrum) collection.
Listed L5P PIDs are tried first. Seen live on the attached Spectrum keyboard 048D:C988: it also exposes a page 0xFF89 usage **0xCC** collection
(feature length 13), so matching on usage alone (as L5P does) would be unsafe; the length + Spectrum guards reject it.
The dry-run test asserts `IsPresent() == false` on this machine.

## Caveats
- LLT first takes lighting ownership through WMI (`LenovoGameZoneData.SetLightControlOwner(1)`) and refuses while Vantage is running.
  Perifericious does not call WMI. If writes appear to do nothing, Lenovo Vantage (or the BIOS/EC) probably owns the lights.
- Hardware Fn+Space changes are not reported to the host.

## Tests
- `tests\keyboard4zone.cs` (dry run; sends nothing): frames vs literal frames, vs a port of LLT `Convert()` for every effect x speed x brightness
  (40 frames) and `CreateOffState`, vs a port of L5P `build_payload` (Breathing byte-identical; Static differs only in byte 3, Wave/Smooth only
  in zone bytes 5..16 - the documented LLT/L5P difference), argument validation, catalog sanity, detection rules on synthetic collections, and passive
  enumeration of this machine (C988 = Spectrum, not 4-zone).
- `tests\keyboard.cs read` remains the Spectrum regression (read-only).

# LegionKeyboards (in src\LegionKeyboard4Zone.cs)
| Member | Notes |
|---|---|
| `static LegionKeyboardFamily DetectFamily()` | `None`, `Spectrum` or `FourZone`. Passive: HID enumeration and caps only. Spectrum wins if both appear. |
| `static IEnumerable<SupportedModel> Models` | Spectrum + 4-zone entries. |
| `static int PidFromPath(string path)` | same as `LegionKeyboard.PidFromPath`. |
