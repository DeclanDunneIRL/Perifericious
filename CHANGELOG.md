# Changelog

All notable changes to Perifericious (called OpenPeriph up to 0.2.0). Versions follow [Semantic Versioning](https://semver.org/).

## 0.3.0 (unreleased)

### Changed
- **New name: Perifericious** (was OpenPeriph). The app is `Perifericious.exe`, the installer `Perifericious-Setup.exe`, and it installs to `%LOCALAPPDATA%\Programs\Perifericious`.
- **New Neon look**: a fresh visual style with a hot pink accent (#FF3CAC), also in the installer.

### Added
- **Sidetone boost** (On this PC card): Perifericious plays your headset mic into the same headset with extra gain (0 to +18 dB, default +6) and a short delay, for when the hardware sidetone at its maximum is still too quiet. Call partners hear you as before. It runs only while Perifericious is open (minimised is fine), shows its estimated delay ("On, ~25 ms"), keeps its on/off and level per headset, and starts again when the headset comes back. A peak limiter keeps it from clipping. Windows shows the microphone-in-use icon while it runs.
- **Sidetone hints** on headset pages. At 100 % sidetone: "That's the headset's maximum. Want it louder?" with a link that shows **Sidetone boost** on the same page (it never turns it on). The VOID WIRELESS v2 firmware really stops there: it refuses anything above 1000 (= 100 %). With the mic boom up: "Mic is muted (boom up), so you won't hear yourself."
- **Vendor app notice** on device pages: when iCUE, G HUB, SteelSeries GG, NGENUITY, Lenovo Vantage / Legion Zone or ROCCAT Swarm is running for that device's brand, a calm bar says it can change your settings back. Close it to hide it for the session. Perifericious only checks the app's name; it never closes it.
- Testing switches: `--demo-sidetone <0-100>`, `--demo-mic-muted`, `--demo-boost`, `--fake-vendor-app <name>`.

### Upgrading from OpenPeriph
- The setup replaces an OpenPeriph 0.1 / 0.2 install: it removes the old program files, shortcuts and Apps & features entry, and keeps a desktop shortcut if you had one.
- Your settings, EQ presets and device files are copied from `%APPDATA%\OpenPeriph` to `%APPDATA%\Perifericious` on the first start. The old folder is left as it was (device files are read from the new folder only, so deleting one there sticks).
- Equalizer APO settings written by OpenPeriph keep working and are moved from `openperiph.txt` to `perifericious.txt` on your next EQ change, keeping the Include line where it was. Turning the EQ off for good still puts `config.txt` back exactly as it was.
- Presets saved by OpenPeriph still load. Uninstalling with "remove my settings" removes both settings folders.

## 0.2.0 - 2026-12-03

From three hard-coded devices to a plug-in app with 138 models, a mixer and a system equalizer.

### Added
- **Driver plug-ins and model packs.** Device support is now a set of drivers (`src\Drivers\`) found at start-up, plus JSON model packs (`devices\<family>\*.json`) embedded in the exe. Local packs next to the exe or in `%APPDATA%\OpenPeriph\devices` are loaded too, always shown as Untested, and a device matched only by a local pack waits for **Connect**. Unusable files are listed with the reason. See `app\docs\ADDING-DEVICES.md` and `app\templates\`.
- **New device families (untested on hardware):**
  - Corsair Bragi headsets: VOID MAX v2, HS80 MAX / RGB, Virtuoso RGB / SE / XT / MAX (battery, charging, firmware, sidetone, auto-off, mic boom, lighting zones);
  - SteelSeries Arctis, Logitech G, HyperX Cloud and ROCCAT Elo headsets (battery, sidetone, auto-off, chat mix, lights, by model);
  - Lenovo Legion / IdeaPad 4-zone keyboards (colour, effects, speed, brightness; write-only);
  - 64 Logitech HID++ 2.0 mice (DPI, polling rate, onboard profile mode, battery, lighting where present);
  - Bluetooth peripherals: a compact, read-only list of paired devices with connection state and battery.
- **Mixer page**: output picker with Make default, master volume and mute, per-app volume and mute with live meters. The audio backend runs only while the page is on screen.
- **Equalizer page** for any output, through Equalizer APO: draggable 10-band curve, parametric filters, built-in / iCUE / your own presets (save, rename, delete, import, export), Boost with a clipping indicator, A/B compare, and a 4-step setup guide when Equalizer APO is missing or not enabled. It never downloads or installs anything.
- **On this PC** card on headset pages: Hear mic through Windows ("Listen to this device", always into the same headset), mic level and boost, and a link to the equalizer for that headset's output.
- **Supported devices** page (also `app\docs\SUPPORTED.md`) with Verified / Untested status and the protocol source for every model.
- **About** page: version, licence, what runs when, where your files are, keyboard shortcuts, credits.
- Grouped navigation (Devices / Audio / System), Ctrl+1..9 page shortcuts, stand-in pages for asleep devices, keyboard focus rings everywhere.
- Command line: `--demo <kind:name>`, `--offline`, `--eq-demo`, `--page <feature or device>`, `--size`, `--scale`, `--scroll`, `--timing`.
- Version and product info in both exes (Explorer > Properties > Details).

### Changed
- The equalizer moved from a card on the headset page to its own page that works with any output.
- Faster start-up (first device page about 340-410 ms, was about 420 ms) with multi-core JIT and driver warm-up off the UI thread; working set is trimmed after start-up and when minimised.
- Device pages are built from capability cards, so a new driver needs no UI change.

## 0.1.0 - 2026-12-02

First build.

- One window (WPF, .NET Framework 4.x, no dependencies) with a page per device:
  - **Corsair VOID WIRELESS v2** headset: battery, firmware, mic boom state, sidetone, auto power-off, 2-zone lighting, and an equalizer card applied through Equalizer APO;
  - **Lenovo Legion Spectrum** per-key keyboard: brightness, profiles, effects;
  - **Logitech G305** on LIGHTSPEED: DPI, polling rate, onboard profile mode, battery.
- **Updates** page: Corsair firmware and Lenovo BIOS / driver checks (check only, never installs).
- Light and dark themes following Windows; no service, no tray icon.
- Per-user installer (`OpenPeriph-Setup.exe`) with uninstaller, no admin rights.
- Command-line tools `voidctl.ps1` and `updates.ps1` for the VOID WIRELESS v2.
