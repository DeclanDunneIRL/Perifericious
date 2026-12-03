# Headsets*.cs - SteelSeries, HyperX, Logitech and ROCCAT headsets (ported from HeadsetControl)

Files: `src/HeadsetsCommon.cs` (catalog, discovery, base class, helpers), `src/HeadsetsSteelSeries.cs`, `src/HeadsetsHyperX.cs`,
`src/HeadsetsLogitech.cs` (Logitech + ROCCAT). Needs `Hid.cs`, `Devices.cs`, `DeviceException.cs`, WPF `PresentationCore` (Color).
Test harness: `tests/headsets.cs` (`build.ps1 -Test headsets -Src Devices.cs,DeviceException.cs,HeadsetsCommon.cs,HeadsetsSteelSeries.cs,HeadsetsHyperX.cs,HeadsetsLogitech.cs`).

**Driver framework.** Since the driver refactor this module is reached through the plug-in `HeadsetControl drivers` (`src\Drivers\Hc*Driver.cs + HeadsetControlBase.cs`, id `hc-steelseries / hc-hyperx / hc-logitech / hc-roccat (priority 50)`) and the device registry (`src\Core\DeviceRegistry.cs`); the UI should use the capability interfaces in `src\Core\Capabilities.cs` (IBattery, ISidetone, IAutoOff, IChatMix, IZoneLighting (on/off), IHostEq via `HeadsetDevice`). The catalog comes from `devices\hc-<vendor>\*.json` (keys `pids`, `protocol`, `route`, `collection`, `caps`, ...; a pack may only use a protocol of its own driver and only capabilities that protocol has) plus valid local packs. Detection matches the exact VID:PID of a catalog row, so other devices of the same vendor are never described. The static API below still works and is what the driver calls. Test builds with `-Src` always add the core (`Hid.cs`, `Devices.cs`, `DeviceException.cs`, `Json.cs`, `Core\*.cs`). How to add models: `docs\ADDING-DEVICES.md`.

Reference: Sapd/HeadsetControl @ `beab03c6f762da875bc312ff2e5d1e667d1ed56e` (2026-12-01): `lib/device_registry.cpp`,
`lib/devices/*.hpp` (file named in every catalog entry's `Source`), `lib/devices/protocols/{steelseries_protocol,hidpp_protocol,logitech_calibrations}.hpp`,
`lib/devices/device_utils.hpp` (map, mapSidetoneToDiscrete), `lib/utility.cpp` (spline_battery_level), `lib/hid_utility.cpp` (get_hid_path), README device table.
Corsair is NOT handled here (CorsairVoid.cs owns it).

**None of these models was tested on real hardware. Every catalog entry has `VerifiedOnHardware = false`.**

## API
| Member | Notes |
|---|---|
| `static IEnumerable<SupportedModel> OtherHeadsets.Models` | Catalog for the UI (48 entries, 67 USB PIDs). `Module = "headsetcontrol"`. |
| `static IList<HcModel> OtherHeadsets.Catalog` | Same rows with protocol data: `Family`, `Main`/`SidetoneSel` (collection), `Caps`, `Route`, `SidetoneSteps`, `SidetoneReadable`, `Notes`. |
| `static List<IHeadset> OtherHeadsets.OpenAll()` | Opens every present supported headset. HID enumeration + handle open only; **no report is sent**. One SetupAPI enumeration per vendor ID (per PID for Logitech 046D, so the LIGHTSPEED receiver is never queried); call off the UI thread. The objects are `HcHeadset` (sub-classes `SteelSeriesHeadset`, `HyperXHeadset`, `LogitechHeadset`, `RoccatHeadset`). |
| `static List<KeyValuePair<HcModel,HidInfo>> OtherHeadsets.Detect()` | Passive: which catalog entries are plugged in (nothing opened for I/O). |
| `static bool OtherHeadsets.IsForbidden(vid, pid)` | Hard block: 1B1C (Corsair), 048D (Legion keyboard), 046D:Cxxx (Logitech receivers/mice incl. LIGHTSPEED C53F). |
| `HcHeadset.ProductId` | Matched PID (one entry can list several). |
| `HcHeadset.SidetoneSteps` | Distinct device sidetone values incl. off (2 = on/off only). Snap the slider. |
| `HcHeadset.LightingOnOffOnly` | Always true here. |

`IHeadset` behaviour (all methods lock internally and block; call off the UI thread):
- `ReadStatus()`: only battery / charging / chat-mix / sidetone where the model can read them (see table); all other `*Known` flags stay false.
  `Firmware = "n/a"`. Throws `DeviceException("Headset is off or out of range - turn it on")` when the dongle reports the headset offline,
  `DeviceException("Headset is not answering")` on timeout (2 s per request; HeadsetControl uses 5 s). Models without readable state return
  an all-unknown status without any I/O. Poll no faster than every ~5 s.
- `SetSidetone(percent 0-100)`: percent -> HeadsetControl level 0-128 (`(p*128+50)/100`), then the model's own mapping, byte-for-byte as the source.
  Exception: Logitech G633/G635/G733/G933/G935 take 0-100 directly (their source clamps to 100). 0 = off.
- `SetAutoOff(minutes 0-255)`: model quantisation/clamping exactly as the source; show `Caps.AutoOffChoices` in the UI.
- `SetLighting(colors, brightness)`: lights **on/off only** (single zone `"Lights"`). On = brightness > 0 and any colour non-black. Colour is ignored.
- `ReleaseLighting()`: no-op (state lives in the headset). Throws `NotSupportedException` if the model has no lights.
- Any setter for a missing capability throws `NotSupportedException` before sending anything; bad arguments -> `ArgumentOutOfRangeException`.
- Many SteelSeries setters are followed by the source's "save" command (writes the setting to the headset's flash, like the vendor app does).

## Models
Caps: B battery, C charging, S sidetone (steps), A auto-off, M chat-mix, L lights on/off, R = sidetone read back.

| Vendor | Model | VID:PIDs | Caps | Source file |
|---|---|---|---|---|
| SteelSeries | Arctis 1 Wireless / 1 Xbox / 7X / 7P | 1038:12B3 / 12B6 / 12D7 / 12D5 | B S(19) A | steelseries_arctis_1.hpp |
| SteelSeries | Arctis 7 / 7 (2019) / Pro (2019) / Pro + GameDAC | 1038:1260 / 12AD / 1252 / 1280 | B S(19) A M L | steelseries_arctis_7.hpp |
| SteelSeries | Arctis 9 | 1038:12C2, 12C4 | B C S(62) A M | steelseries_arctis_9.hpp |
| SteelSeries | Arctis Pro Wireless | 1038:1290 | B S(10) A | steelseries_arctis_pro_wireless.hpp |
| SteelSeries | Arctis Nova Pro Wireless / X | 1038:12E0 / 12E5 | B C S(4) A L | steelseries_arctis_nova_pro_wireless.hpp |
| SteelSeries | Arctis Nova 3 (wired) | 1038:12EC | S(4) | steelseries_arctis_nova_3.hpp |
| SteelSeries | Arctis Nova 7 / Gen 2 / 7X / Diablo IV / WoW | 1038:2202,22A1 / 227E / 2206,22A4,2258,229E,22AD,22A5 / 223A,22A9 / 227A | B C S(4) A M (R on 227E) | steelseries_arctis_nova_7.hpp |
| SteelSeries | Arctis Nova 7P | 1038:220A, 22A7, 2298 | B C | steelseries_arctis_nova_7p.hpp |
| SteelSeries | Arctis 7+ / PS5 / Xbox / Destiny | 1038:220E / 2212 / 2216 / 2236 | B C S(4) A M | steelseries_arctis_7_plus.hpp |
| SteelSeries | Arctis Nova 5 / 5X | 1038:2232 / 2253 | B C S(11) R A M | steelseries_arctis_nova_5.hpp |
| SteelSeries | Arctis Nova 3P / 3X Wireless | 1038:2269 / 226D | B C S(11) A | steelseries_arctis_nova_3p_wireless.hpp |
| SteelSeries | Arctis Nova Pro Omni | 1038:2290 | B C S(11) | steelseries_arctis_nova_pro_omni.hpp |
| HyperX | Cloud Alpha Wireless | 03F0:098D | B C S(129) A | hyperx_cloud_alpha_wireless.hpp |
| HyperX | Cloud Alpha 2 Wireless | 03F0:08BE | B C S(21) R M | hyperx_cloud_alpha_2_wireless.hpp |
| HyperX | Cloud II Wireless | 03F0:0696, 018B | B C A | hyperx_cloud_2_wireless.hpp |
| HyperX | Cloud II Wireless (Kingston) | 0951:1718 | B C S(on/off) A(max 30) | hyperx_cloud_2_wireless_kingston.hpp |
| HyperX | Cloud Flight Wireless | 0951:16C4, 1723 | B C | hyperx_cloud_flight.hpp |
| HyperX | Cloud III (wired) | 03F0:089D, 03CC | S(on/off) | hyperx_cloud_3.hpp |
| Logitech | G533 | 046D:0A66 | B C S(56) A | logitech_g533.hpp |
| Logitech | G535 | 046D:0AC4 | B C S(101) A | logitech_g535.hpp |
| Logitech | G633 / G635 / G933 / G935 / G733 | 046D:0A5C / 0A89 / 0A5B / 0A87 / 0AB5,0AFE,0B1F | B C S(101) L | logitech_g633_g933_935.hpp |
| Logitech | G PRO / G PRO X / G PRO X 2 (0AFB/0AFC) | 046D:0AA7 / 0AAA,0ABA / 0AFB,0AFC | B C S(101) A | logitech_gpro.hpp |
| Logitech | G431 / G432 / G433 | 046D:0A9B, 0A9C, 0A6D | S(101) | logitech_g432.hpp |
| Logitech | G930 | 046D:0A1F | B S(129) | logitech_g930.hpp |
| ROCCAT | Elo 7.1 Air | 1E7D:3A37 | A(max 60) L | roccat_elo_7_1_air.hpp |
| ROCCAT | Elo 7.1 USB | 1E7D:3A34 | L | roccat_elo_7_1_usb.hpp |

`Caps.MicState` is false everywhere (no ported model reads mic mute). `Caps.Eq` is true (host EQ via Equalizer APO; these are USB audio devices).

## Transport / collection selection
- Frames are written exactly as HeadsetControl passes them to hidapi (byte 0 = report ID; `Hid.cs` zero-pads to the output report length, as hidapi does on Windows).
- Reads are normalised like hidapi's `hid_read`: a report-ID byte of 0 is stripped and at most the source's buffer size is returned, so reply offsets are the source's offsets.
- Collection = HeadsetControl `getCapabilityDetail()`: usage page + usage when both are given, else USB interface number (`&mi_XX`).
  When the source gives neither (interface 0 = "first collection"), a vendor-page collection (>= 0xFF00) with a large enough output/feature report is preferred.
  Logitech G533 sends sidetone on FF00:0001 but battery/auto-off on FF43:0202 (two handles). G PRO sidetone and G431/2/3 have no usage in the source; FF43:0202 (the collection that owns HID++ report 0x11 on Windows) is used.

## Deviations from the source (all documented in code)
- HyperX Cloud II Wireless (Kingston): the source's best-effort `hid_get_input_report(0x06)` before each request ("may fail, ignore error") is skipped - `Hid.cs` has no `HidD_GetInputReport`.
- HyperX Cloud Alpha S is **not ported**: it needs `HidD_GetInputReport` for every reply. Transport change needed: `HidDevice.GetInputReport(byte reportId)` wrapping `HidD_GetInputReport`.
- Nova 3 / Nova 5 / Nova 3P: the source passes a 3-byte array with size 64 (reads past the array); here the frame is zero-padded to 64, which is the evident intent.
- Logitech Pro X 2 LIGHTSPEED (0AF7), G522, A50, Pro X 3 use other protocols (Centurion etc.) and are not ported; nor are Audeze, Sony, Jabra, Poly, EPOS, Razer (HID-only battery, huge) - left for later.
- "Lights off" on the Nova Pro Wireless sets LED strength 1 (dimmest), exactly as HeadsetControl does.

## Tests (no hardware)
`bin\test-headsets.exe dry` - 137 checks: helpers (map/discrete/spline vs HeadsetControl's own tests), catalog safety (no forbidden VID/PID, no
duplicates, every entry unverified), and per-family encoded frames + reply decoding through a recording fake I/O, byte-for-byte against the
source (sample replies from `tests/test_steelseries_sidetone.cpp`, `tests/test_hyperx_cloud_alpha_2_wireless.cpp`, `tests/test_protocols.cpp`).
Without `dry` it also runs `Detect()` (passive HID enumeration) and checks nothing attached to this PC is matched.

## Pack keys and vendor check (driver refactor)

- Each `hc-*` driver only accepts and only detects its own vendor's USB VID: `hc-steelseries` 0x1038, `hc-hyperx` 0x0951 / 0x03F0,
  `hc-logitech` 0x046D, `hc-roccat` 0x1E7D (`OtherHeadsets.DriverVids`). A pack with another VID is rejected with a reason.
- `battery_steps_pids` (SsNova7 / SsNova7P): the PIDs whose battery byte is a 0-4 step count (HeadsetControl
  `steelseries_arctis_nova_7.hpp`). It replaces the PID list that was hard-coded in `HeadsetsSteelSeries.cs`.
- `sidetone_save` (SsNova7): the sidetone write is followed by the save command (Gen 2). Replaces the hard-coded PID check.
- `eq_device`: optional Windows playback device name for the host EQ (Equalizer APO); without it the EQ card is not shown.
- Each driver lists its own frame vectors (`FamilyVectors()` in `src\Drivers\Hc<Vendor>Driver.cs`) and builds its own demo
  (`IDemoSource`); there is no switch over driver ids.
