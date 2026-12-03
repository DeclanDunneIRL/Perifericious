# BluetoothPeripherals (src\Bluetooth.cs)

Generic, read-only status for any paired Bluetooth headset, mouse or keyboard: name, kind, connection state and the
battery level Windows already caches. It needs only `Devices.cs` (it does not use `Hid.cs` or `DeviceException`).
It uses SetupAPI and CfgMgr32 P/Invoke only (no WinRT, no new references). It never opens a device handle, sends a
report, starts an inquiry, or pairs, unpairs, connects or disconnects anything, so it is safe on any PC.

**Driver framework.** `BluetoothDriver` (`src\Drivers\BluetoothDriver.cs`, id `bluetooth`, priority 10) wraps it: one candidate per paired device, device key `bt:<PnP container id>` (the address is never used as a key or logged), `BtDevice` = IDevice + IBattery. The generic catalog entry now has `Kind = DeviceKind.Other` and `Driver = "bluetooth"`.

## API
| Member | Notes |
|---|---|
| `static List<BtPeripheral> BluetoothPeripherals.Enumerate()` | One entry per physical paired device, sorted by name. About 7-8 ms on the dev PC (37 nodes). Thread-safe (no shared state). Never throws for per-device problems. Returns an empty list if SetupAPI fails. |
| `static IEnumerable<SupportedModel> BluetoothPeripherals.Models` | One generic entry: "Any Bluetooth headset/mouse/keyboard", Module `bluetooth`, Vid 0, empty Pids. |
| `static string BluetoothPeripherals.Redact(string addr)` | `"AA:BB:CC:DD:EE:FF"` becomes `"xx:xx:xx:xx:EE:FF"`. Use it for logs, docs and screenshots. |

`BtPeripheral` fields:
| Field | Meaning |
|---|---|
| `Name` | Friendly name of the device's root node, for example `Bose NC 700 HP`. |
| `Address` | Full `AA:BB:CC:DD:EE:FF`. **Do not log it.** Use `RedactedAddress` instead. `ToString()` is already redacted. |
| `Kind` (`DeviceKind?`) | `Headset`, `Mouse` or `Keyboard`. `null` means some other kind (gamepad, phone, speaker and so on). |
| `KindLabel` | Display text: `Headphones`, `Headset`, `Speaker`, `Mouse`, `Keyboard`, `Keyboard + pointer`, `Gamepad`, `Joystick`, `Remote`, `Phone`, `Computer`, `Input device` or `Other`. |
| `Connected` (`bool?`) | `null` means Windows does not report it. |
| `BatteryPercent` (`int?`) | Battery level, set only when `Connected != false` and Windows has a reading. |
| `LastBatteryPercent`, `BatteryReportedUtc` | The value Windows cached and when the device reported it. **This value is stale while the device is disconnected.** Windows never clears it. |
| `Classic`, `LowEnergy` | Which transports have nodes. Dual-mode devices have both. |
| `ContainerId`, `InstanceIds`, `ConnectionDetail` | Debug information. `ConnectionDetail` lists each connection indicator and what it reported. |

For UI polling, calling it every 5-30 s is fine. Windows exposes no change notification through these APIs.

## How it works
1. `SetupDiGetClassDevs(enumerator = BTHENUM | BTHLE | BTHLEDEVICE | BTHHFENUM, DIGCF_PRESENT|DIGCF_ALLCLASSES)`. Each node's
   properties are read with `SetupDiGetDevicePropertyW`.
2. **Grouping:** one physical device creates many nodes: the root `BTHENUM\DEV_<addr>` or `BTHLE\DEV_<addr>`, a node
   per profile (A2DP, AVRCP "Avrcp Transport", HFP "Hands-Free AG", vendor RFCOMM services), GATT service nodes and
   the `BTHHFENUM` audio node. Nodes are grouped by `DEVPKEY_Device_ContainerId`. A group without a root node is
   dropped, which removes local services. Dual-mode devices merge their classic and LE roots because both share the
   same container. For example, the Razer has 25 nodes and becomes one entry.
3. **Connected:** for every root node:
   - The `CM_Get_DevNode_Status` flag `DN_DEVICE_DISCONNECTED` (0x02000000). cfg.h says the function driver reported
     that the device is not connected, typically because a wireless device is out of range.
   - On classic roots, also `BDIF_CONNECTED` (0x20) in `{2BD67D8B-...},3`.

   The device counts as connected if any indicator says so. The undocumented `{83DA6326-97A6-4088-9453-A1923F573B29},15`
   is only recorded in `ConnectionDetail`. BatteryTray notes that it stays False for some connected devices, and on
   this PC it is False on every node, so it is not used for the decision.
4. **Battery:** `{104EA319-6EE2-4701-BD47-8DDBF425BBE5},2` (BYTE, %) plus `,7` (FILETIME of the last report), read on
   every node of the group. When several nodes have it, the newest report wins. On classic headsets Windows stores
   it on the HFP `BTHENUM\{0000111E-...}` "Hands-Free AG" node, not on the root (verified here). BLE HID / Battery
   Service devices carry it on a GATT node.
5. **Kind**, checked in this order:
   1. Class of Device `{2BD67D8B-...},10` on the classic root. bthdef.h defines major = `(cod & 0x1F00) >> 8` and
      minor = `(cod & 0xFC) >> 2`. Audio (0x04) is a headset, except minor 0x05 (loudspeaker). For peripheral (0x05),
      minor bit 0x10 is keyboard and 0x20 is pointer.
   2. `DEVPKEY_DeviceContainer_Category`, for example `Audio.Headphone`, `Communication.Headset.Bluetooth`,
      `Input.Mouse`.
   3. Child service UUIDs: HSP 0x1108, HFP 0x111E, A2DP 0x110B and LE Audio 0x184E/0x1850 mean a headset. HID 0x1124
      and HOGP 0x1812 mean an input device, refined by name.

## Read on this PC (2026-12-02)

The generic Bluetooth catalog entry is `VerifiedOnHardware = false`: this module is read-only, so there is no write / read back /
restore check that could verify it. The table below is a read-only observation.
`bin\test-bluetooth.exe` result: 2 devices, 7-8 ms per `Enumerate()`, ALL OK.
| Device | Address | Kind | Connected | BatteryPercent | LastBatteryPercent |
|---|---|---|---|---|---|
| Bose NC 700 HP (classic) | xx:xx:xx:xx:72:BA | Headphones (CoD 0x240418) | False | null | 90 (reported 2026-09-05) |
| Razer BlackShark V2 HS BT (dual mode) | xx:xx:xx:xx:C4:83 | Headset (CoD 0x240404) | False | null | 76 (reported 2026-07-05) |

Both headsets were paired but **not connected** during the test. Four independent sources agreed:
- devnode `DN_DEVICE_DISCONNECTED`
- `BDIF_CONNECTED` clear
- `{83DA6326},15` = False
- the documented `BluetoothFindFirstDevice` (bluetoothapis.h, `fIssueInquiry = 0`) reporting `fConnected = 0`.

The "connected = true" path and a live battery value have **not** been observed yet. The next time a headset is
connected, run `test-bluetooth.exe` and check that `Connected=True` and that the battery report time is recent.

## Limitations
- Battery is only present when Windows itself shows it in Settings: HFP headsets that send the HFP battery
  indicator, and BLE devices with the Battery Service. Classic HID mice and keyboards usually have no battery.
- There is no charging state, and no per-earbud or case battery.
- Windows keeps the last battery value after a disconnect. That is why `BatteryPercent` is null while disconnected.
- The battery key and pid 10 (CoD) are undocumented, though Windows' own `Get-PnpDeviceProperty` resolves pid 10 to
  `DEVPKEY_Bluetooth_ClassOfDevice`. They may change in a future Windows release. Reads simply return null then.

## Sources
- Windows SDK 10.0.26100.0:
  - `shared\devpkey.h`: FriendlyName, ContainerId, DevNodeStatus, `DEVPKEY_DeviceContainer_Category` (pid 90).
  - `shared\cfg.h`: `DN_DEVICE_DISCONNECTED`.
  - `shared\bthdef.h`: `BDIF_CONNECTED`, the `COD_*` macros and constants.
  - `um\propkey.h`: `{2BD67D8B-...}` pid 1 address, pid 3 flags.
  - `shared\devpropdef.h`: `DEVPROP_TYPE_*`.
  - `um\bluetoothapis.h`: `BLUETOOTH_DEVICE_INFO.fConnected`, used for the cross-check only.
- github.com/HaonanBian/BatteryTray `batterytray/drivers/bluetooth.py`: battery key `{104EA319-...},2` (BYTE), pid 7
  report time, and the note that the value is sticky after a disconnect. Its CoD decoding is not used because it
  contradicts bthdef.h.
- github.com/nikvoronin/WmiPnp: the same battery key, read through WMI PnP.
- github.com/joric/bluetooth-battery-monitor: uses `DN_DEVICE_DISCONNECTED` for connection state.
