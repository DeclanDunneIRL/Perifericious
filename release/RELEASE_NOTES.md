# OpenPeriph 0.2.0

A tiny, open replacement for iCUE, G HUB and Lenovo Vantage. One small window for your headset, keyboard and mouse, plus a mixer and a system equalizer. No service, no tray icon, no account, no telemetry: close the window and nothing keeps running.

## Highlights

- **138 device models from 9 drivers.** Corsair, SteelSeries, Logitech, HyperX and ROCCAT headsets, Lenovo Legion keyboards, Logitech mice, and a read-only list of your Bluetooth peripherals with their battery.
- **Mixer.** Pick the output and make it the default, master volume, and per-app volume and mute with live meters.
- **Equalizer for any output** (through Equalizer APO): drag or type a 10-band curve, add parametric filters, use built-in, iCUE or your own presets, Boost with a clipping warning, and A/B compare.
- **On this PC** card for headsets: hear your mic through Windows, mic level and boost, one click to the headset's equalizer.
- **Supported devices** page that says exactly what was tested on real hardware and what was not.
- **Add your own device** with a small JSON file, no rebuild needed.
- Faster start-up, grouped navigation, keyboard shortcuts (Ctrl+1..9, F5), light and dark themes that follow Windows.

Full list of changes: [CHANGELOG.md](https://github.com/DeclanDunneIRL/Perifericious-/blob/main/CHANGELOG.md).

## Supported devices

**Verified on real hardware** (record, change, read back, restore):

| Device | What works |
|---|---|
| Corsair VOID WIRELESS v2 (receiver 1B1C:2A08) | battery, charging, firmware, sidetone, auto power-off, mic boom state, lighting |
| Lenovo Legion Pro 7 Gen 8 Spectrum keyboard (048D:C988) | brightness, 6 profiles, whole-keyboard effects with undo |
| Logitech G305 / G304 on LIGHTSPEED | DPI, polling rate, onboard profile mode, battery |

**Untested** (built from published open-source protocol notes and checked with dry-run tests only; please report what works and what does not):

- Corsair VOID MAX v2, HS80 MAX / RGB, Virtuoso RGB / SE / XT / MAX
- 28 SteelSeries Arctis, 12 Logitech G, 6 HyperX Cloud and 2 ROCCAT Elo headsets
- 6 more Legion Spectrum keyboards and 11 Legion / IdeaPad 4-zone keyboards
- 63 more Logitech HID++ 2.0 mice
- Any paired Bluetooth peripheral (read-only: connection state and battery as Windows reports them)

The full list with USB IDs is in the app under **System > Supported devices** and in `app/docs/SUPPORTED.md`.

## Install

| File | What it is |
|---|---|
| `OpenPeriph-0.2.0-Setup.exe` | Installer. Per user, no admin rights, into `%LOCALAPPDATA%\Programs\OpenPeriph`. Adds a Start menu shortcut (desktop shortcut optional) and an entry in Installed apps. Updates 0.1 in place and keeps your settings. |
| `OpenPeriph-0.2.0-portable.exe` | The app itself. Put it anywhere and run it. |
| `SHA256SUMS.txt` | Checksums. In PowerShell: `Get-FileHash .\OpenPeriph-0.2.0-Setup.exe -Algorithm SHA256` |

Silent install: `OpenPeriph-0.2.0-Setup.exe /S` (add `/desktop` for a desktop shortcut).

Needs Windows 10 or 11 with .NET Framework 4.x, which Windows already includes.

Quit iCUE, G HUB or Lenovo Vantage before changing settings, otherwise both apps fight over the device.

## Uninstall

Settings > Apps > Installed apps > OpenPeriph > Uninstall. Tick "Also remove my OpenPeriph settings" to delete `%APPDATA%\OpenPeriph` too. Your devices keep their current settings.

For the portable exe, just delete it (settings are in `%APPDATA%\OpenPeriph`).

If you turned on **Hear mic through Windows** or the **Equalizer**, turn them off in OpenPeriph first: they are Windows features and keep working after OpenPeriph is closed or removed.

## Known limitations

- **The Equalizer and Boost need Equalizer APO**, free software you install yourself from its SourceForge page and enable for your output (it asks for a reboot). OpenPeriph shows the 4 setup steps but never downloads or installs it. Equalizer APO has no limiter, so high Boost values can distort; the page warns you.
- **Unsigned exes.** The files are not code-signed, so Windows SmartScreen may show "Windows protected your PC". Check the SHA-256 against `SHA256SUMS.txt`, then choose **More info > Run anyway**.
- **Most models are untested** on real hardware (see above). Untested pages are marked with a small "Untested model" tag.
- **4-zone keyboards are write-only.** Their current colours cannot be read, so the page shows what OpenPeriph set during this session.
- **Lighting is volatile** on Corsair headsets: it lasts until the headset turns off, and the preview shows what OpenPeriph last set.
- **Mouse DPI changes are volatile**: they are not saved to the mouse. The polling rate cannot be changed while the onboard profile is on (switch it off first).
- **Bluetooth is read-only.** OpenPeriph shows state and battery only, and only when Windows reports them.
- **Updates only checks.** Corsair firmware and Lenovo BIOS / driver checks; a Corsair package can be downloaded and verified, but nothing is installed or flashed.
- Run only one app per device at a time (OpenPeriph or the vendor app).

OpenPeriph is free software under the GNU GPL v3.
