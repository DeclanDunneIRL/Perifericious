# App (UI + entry point)

## Files

| File | Contents |
|---|---|
| `src/App.cs` | Entry point, command line, timing marks. |
| `src/UiTheme.cs` | Theme tokens and control templates (buttons, chips, switch, sliders, combo box, focus rings). Raises `UiTheme.Changed`. |
| `src/UiKit.cs` | Glyphs (`G`), element factory (`K`: spacing scale, type ramp, cards, rows, combo, meter), `IconLoader`, `UiSettings`, and the `UiPage` base (header, tags, message bar, battery pill, empty states). |
| `src/UiFeatures.cs` | Pluggable pages: `UiFeature`, `NavGroup`, `FeatureContext`, `FeatureCatalog` (found by reflection). |
| `src/UiMainWindow.cs` | Window, grouped nav rail, registry wiring, welcome page, confirm overlay, screenshot mode. |
| `src/UiDevicePage.cs` | The one device page class. It is built from capability cards. |
| `src/UiCards.cs` | One card per capability interface. |
| `src/VendorApps.cs` | Which vendor apps (iCUE, G HUB, ...) can fight Perifericious, and the cached, off-thread check whether one is running. |
| `src/UiBluetoothPage.cs` | Compact Bluetooth list. |
| `src/UiMixerPage.cs` | AUDIO > Mixer (feature `mixer`). |
| `src/UiEqualizerPage.cs`, `src/UiEqCurve.cs` | AUDIO > Equalizer (feature `equalizer`) and its curve editor. |
| `src/UiUpdatesPage.cs` | SYSTEM > Updates (feature `updates`). |
| `src/UiSupportedPage.cs` | SYSTEM > Supported devices (feature `supported`). |
| `src/UiAboutPage.cs` | SYSTEM > About (feature `about`). |
| `assets/app.ico` | App icon. |

**Build.** `powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1` builds `bin\Perifericious.exe` (~800 KB, WPF, C# 5, .NET Framework 4.x, no dependencies). Add `-Installer` to also build `bin\Perifericious-Setup.exe`.

**Encoding.** The UI files are ASCII. Icon glyphs and typographic characters are written as `\uXXXX` escapes, so no BOM is needed.

**Rule.** The UI never names a device class or model. Everything comes from `DeviceRegistry`, `IDevice.Cap<T>()` and `SupportedModel`. A new driver or model pack therefore needs no UI change, and a new non-device page is one `UiFeature` class.

## Command line

| Switch | Purpose |
|---|---|
| `--page <what>` | Start on a page. `<what>` can be a feature id or alias (`mixer`, `equalizer` / `eq`, `updates`, `supported`, `about`), `bluetooth`, `headset`, `keyboard`, `mouse` (first device of that kind), or any part of a device's vendor + model name (e.g. `G305`, `"Arctis Nova 7"`). The default is the last page you used. A device page that is not present yet opens as soon as the device appears. |
| `--demo <kind:name>` | Adds a pretend device built from the catalog model whose vendor + name contains `name`. `kind` is `headset`, `keyboard`, `mouse` or `other`, e.g. `--demo headset:"HS80 MAX"`, `--demo keyboard:4-zone`, `--demo other:bluetooth`. The switch can be repeated. Demo devices are marked with a **Demo** tag and keep their state in memory only. A spec that matches nothing is listed in Supported devices > ignored. |
| `--offline` | Real drivers are not loaded; only `--demo` devices exist. This is for testing and screenshots. |
| `--theme light\|dark` | Overrides the Windows app theme. |
| `--screenshot <file.png>` | Testing. Waits for the first scan, the device reads and the requested page (at least 3 s, at most 20 s). Then renders the window to PNG and exits. The window does not take focus and ignores nav input, and no settings are saved. |
| `--size WxH` | Testing: window size in DIPs, e.g. `820x560` (the minimum) or `980x1400`. May go below the minimum. |
| `--scale 1.25\|1.5` | Testing: render the screenshot at this pixel scale (what 125 % / 150 % display scaling draws). |
| `--scroll end\|<dips>` | Testing: scroll the page before the screenshot. |
| `--timing <file>` | Testing: writes start-up milestones (since Main and since process start) and the first open of each feature page. |
| `--eq-demo` | Testing: the Equalizer page behaves as if Equalizer APO were installed and enabled (Bass Boost plus one parametric filter, Boost +3 dB). Nothing is written; the header says "Demo: nothing is written". |
| `--demo-sidetone <0-100>` | Testing: demo headsets start with sidetone at this level (default 40; 0 = off). |
| `--demo-mic-muted` | Testing: demo headsets that report their mic report it muted (boom up). |
| `--demo-boost` | Testing: demo headsets show **Sidetone boost** switched on, with a made-up latency ("On, ~23 ms"). The switch and level work in memory; no audio device is opened. |
| `--fake-vendor-app <name>` | Testing: that vendor app counts as running, so the "... is running" notice shows without the real app. `<name>` is a process or app name from the table in `src/VendorApps.cs`, e.g. `iCUE` or `lghub`. Repeatable. |

## Navigation

The rail has three groups, each under a small caption:
- **DEVICES**, from `DeviceRegistry`;
- **AUDIO**: Mixer, Equalizer;
- **SYSTEM**: Updates, Supported devices, About.

AUDIO and SYSTEM entries are feature pages (next section). The DEVICES group is rebuilt from the registry on every Added / Removed / Changed event. Events arrive on background threads and are posted to the UI thread. The DEVICES order is:

1. **One entry per present device:** headsets, then keyboards, then mice, then others. Demo devices come after real ones.
   - The label is the kind word ("Headset") while the device is the only one of its kind, and the model name otherwise.
   - The entry shows the battery % and a state dot: green = connected, amber = asleep or opening, grey = not available.
   - The tooltip has vendor, model, route and state.
2. **Stand-in entries.** A driver candidate whose hardware is present but which has no device (for example a receiver whose headset is asleep) gets a stand-in page with the asleep state: "Headset asleep or off", "Mouse asleep", and so on. When the device answers, the stand-in is replaced by the real page; if it was on screen, the real page takes its place.
3. **Bluetooth**, only when Windows has paired peripherals. These do not get pages of their own.

Unplugged devices disappear. If the page on screen goes away, its replacement is shown (same device name), or else the first device. With nothing present, DEVICES holds one welcome entry ("Searching...", then "No devices") whose page links to Supported devices. No page is ever empty: a device shows only the cards for capabilities it has, and a device with none gets a quiet "Nothing to set here" card.

## Feature pages (`UiFeatures.cs`)

A page that is not a device page is one class deriving from `UiFeature`, usually at the top of its own `Ui*Page.cs`.
- `FeatureCatalog` finds every such class by reflection (non-abstract, parameterless constructor) and sorts them by `Group`, `Order` and `Title`.
- The window shows the visible ones; `IsVisible(FeatureContext)` is re-evaluated when the device list changes.
- A feature page is created the first time it is opened (`CreatePage`), never at start-up.
- A class that cannot be created, or a duplicate id, is listed under Supported devices > ignored.

| Member | Meaning |
|---|---|
| `Id` | Stable id: `--page`, the remembered last page (`feature:<id>`), `UiMainWindow.OpenFeature(id, arg)`. |
| `Group`, `Order`, `Title`, `Glyph`, `Tip`, `Aliases` | Where and how it appears in the rail; `Aliases` are extra `--page` names. |
| `CreatePage(FeatureContext)` | Builds the `UiPage`. The context gives the registry, live firmware versions, the present devices and whether the first reads settled. |

`UiPage` lifetime hooks:

| Hook | When |
|---|---|
| `OnShown` | The page became visible. |
| `OnHidden` | Another page was picked, or the window was minimised or closed: stop meters and timers. |
| `OnArgument(arg)` | Opened from another page, e.g. the Equalizer for one headset. |
| `OnTick` | Every 60 s, and on F5. |
| `Close` | The app is exiting. |

| Feature | Page |
|---|---|
| `mixer` | **Mixer.** See below. |
| `equalizer` | **Equalizer.** See below. |
| `updates` | Vendor update check (see Updates page). |
| `supported` | Supported devices view. |
| `about` | Version and licence, what runs when, where your files are, shortcuts and credits. "What runs when" says there is no background process, that Sidetone boost runs only while the app is open, and that Hear mic through Windows (a Windows feature) and Equalizer APO (separate free software) keep working after close. |

### Mixer page

- **Output.**
  - A picker of the active playback devices, with a **Default** tag.
  - **Make default** sets the device as default for playback and calls, like Windows Sound settings.
- **Master.** Volume and mute, with a level meter.
- **Apps.** One row per app: icon from the exe, name, volume, mute and a live meter.
- **Empty states.** A quiet message when nothing is playing; a card when Windows has no playback device.
- **Lifetime.**
  - The `Mixer` backend (one MTA worker plus Core Audio callbacks) exists only while the page is on screen.
  - Meters are read at 20 Hz by a UI timer that runs only while the page is visible.
- **Live updates.** Changes made elsewhere (the Windows mixer, keyboard volume keys) show up live.

### Equalizer page

- **Output.**
  - Any active Windows playback device (`EqualizerApo.ListOutputs`). Each output keeps its own EQ.
  - When the page is opened from a headset, that headset's output is added even while the headset is off.
  - The status line is `EqualizerApo.Describe`.
- **Setup card.**
  - Shown when Equalizer APO is missing, not ticked for the device, or Windows enhancements are off.
  - It lists the 4 steps of `ApoSetupGuide`: done steps are ticked and the current one is highlighted.
  - **Open download page** opens the official SourceForge page in the browser. **Check again** re-reads the registry.
  - Perifericious never downloads, installs or starts anything.
- **Equalizer on/off.**
  - On writes Perifericious's file for that device (`EqualizerApo.Apply`); off removes it (`Remove`).
  - The curve is kept in `settings.txt` while the EQ is off.
  - The page says that Windows keeps applying the EQ after Perifericious closes.
- **Compare (A/B).** Bypass removes the file. The file is written back when bypass is switched off, another output is picked, the page is left, or the app closes.
- **Curve.**
  - `UiEqCurve` draws the combined response (`EqMath.ResponseDb`) on a log axis with the 10 bands evenly spaced, from -12 to +12 dB.
  - Graphic mode:
    - drag a point (0.5 dB steps), or type a value in the 10 boxes;
    - on the focused curve, Left/Right pick a band, Up/Down move it, PageUp/PageDown move it 3 dB, Home sets 0 dB;
    - double-click a point for 0 dB.
  - Parametric mode:
    - up to 10 peak, low-shelf or high-shelf filters, on top of the graphic bands;
    - drag a point to change frequency and gain; the mouse wheel changes Q;
    - each filter also has a row of boxes.
- **Presets.**
  - Built-in, iCUE and your own, grouped in one drop-down.
  - Save as, Rename and Delete (your own presets only; Delete asks first).
  - Import and Export as `.json`, through the standard file dialogs.
  - Skipped preset files are listed under the picker.
- **Boost.**
  - 0 to +12 dB in 0.5 dB steps.
  - A pill shows the `EqMath.Analyze` result: no clipping, loud peaks may distort, or will distort.
  - The hearing note is `EqualizerApo.BoostWarning`, shown calm, not red; the no-limiter note is its tooltip.
  - Notes from `CheckConfig` (e.g. a user `Preamp:` that cancels Boost) appear in amber.
- **Writing.** Edits are written 400 ms after the last change, off the UI thread, and only when the status is Ready and the EQ is on. Nothing runs while the page is hidden.

## Device pages (`UiDevicePage` + `UiCards`)

### Header

The header shows:
- the model name;
- **Demo** and **Untested model** tags. The Untested tag is small and calm. Its tooltip reads "Built from open-source protocol notes; tell us if something is off", or "From a local device file" for local packs;
- a subtitle: vendor / route / details (e.g. "Per-key RGB / ISO layout / 109 keys") / firmware / state;
- the battery pill: '?' with a reason when the level cannot be read, and a charging glyph when charging;
- chips for the mic boom ("Mic muted (boom up)" / "Mic live"), and for Corsair Bragi headsets the control mode ("App control" / "Headset control").

**Vendor app notice.** When the device vendor's own app is running (Corsair: iCUE; Logitech: G HUB or Logitech Gaming Software; SteelSeries: GG / Engine; HyperX: NGENUITY; Lenovo: Vantage or Legion Zone; ROCCAT: Swarm), a calm Warn bar above the first card says so: "iCUE is running. It can change these settings back. Quit it from the tray for the best results." Its close button hides it for that app until Perifericious restarts. When the device does not answer, the "not answering" view says the same in one line ("iCUE is running and may be using this headset. Quit it from the tray, then press Retry."), since the app may be holding the device.
- The table of process names is in `src/VendorApps.cs`. Only process names are looked up (`Process.GetProcessesByName`, every `Process` disposed), off the UI thread, at most every 5 s per vendor, after a page shows a read. The app is never closed or touched.
- Demo devices never look at real processes; `--fake-vendor-app` makes the notice show for screenshots.

### Cards

There is one card per capability, in this order:

| Card | Capability | Behaviour |
|---|---|---|
| Audio | `ISidetone`, `IAutoOff`, `IChatMix` | Sidetone is a slider (0 = off) or Off/On chips when the device has two steps. Auto power-off uses chips. Chat mix is read-only text (it is set with the dial). |
| On this PC | `IHostEq` (directly after Audio) | Windows audio for this headset; see below. |
| Backlight | `IBrightness` | On/Off switch when 0 is allowed, plus a brightness slider. |
| Profile + Effect | `IOnboardProfiles` + `IPerKeyEffects` (Spectrum keyboards) | Profile chips with a description of the active profile. Effect, speed and colour chips. "Apply to profile N" keeps the original, so "Restore original" can undo it. Before writing, the card asks for confirmation for multi-layer or non-restorable profiles. |
| Sensitivity | `IDpi` | Big DPI readout, preset chips (only values the device accepts), and a slider that snaps to the step. Volatile; the card says so. |
| Onboard profile | `IOnboardProfiles` (mice) | Switch. |
| Polling rate | `IReportRate` | Hz chips. They are disabled while the onboard profile is on (the G305 rule). The app never switches mode silently. |
| Lighting | `IZoneLighting` | See below. |
| Effects | `IZoneEffects` (4-zone keyboards) | Effect, speed, Low/High level and direction chips, then Apply. Lights off appears only when there is no Lighting card. |

**Sidetone hints (Audio card).** Two quiet lines under the sidetone control, hidden until they apply:
- the headset reports its mic muted (`IMicState`, boom up): "Mic is muted (boom up), so you won't hear yourself." It follows each status read, like the hero's Microphone fact;
- sidetone is at its top level (slider at 100 %, read or dragged, or the highest chip) and the mic is live: "That's the headset's maximum. Want it louder?" with a link, **Sidetone boost**. The link scrolls to the On this PC card, outlines the Sidetone boost row for 1.5 s (2 px `Accent` border, no fill) and moves keyboard focus to its switch. It never switches it on. When Sidetone boost is running, the line says "Sidetone boost is on, adding extra loudness." instead (or "Hear mic through Windows is on, ..." when only that one is on). When it is switched on but paused or waiting for the headset, it says "Sidetone boost is switched on but not running right now." and keeps the link. Where the switch can't be used (no Windows endpoint, demo device) the link still goes there and outlines the card's note that says why. The mic line says "(boom up)" only for Corsair headsets; others get "Mic is muted, so you won't hear yourself." While the slider thumb is dragged, the louder hint waits for the release, so the page does not jump.

**On this PC card.**
- **Sidetone boost** comes first: Perifericious plays the headset's mic into the same headset with extra gain (`SidetoneBoost`), only while the app is open. A switch with its state ("On, ~25 ms", "Waiting for headset", ...) and a **Boost level** slider ("Sidetone boost gain", 0 to +18 dB, default +6, applied live). On/off and level are saved per headset model, and it starts again by itself when the headset comes back, minimised too. Details: `docs\Sidetone.md`.
- **Hear mic through Windows** is Windows "Listen to this device" on the headset's mic, played into the same headset (`MicMonitor`). With both on, a line under the boost says you hear yourself twice.
- **Mic level** is also what others hear in calls. **Mic boost** ("Driver gain, calls too") appears when the driver has one.
- The card says that Listen stays on after Perifericious closes, and says so when Windows already listens to the mic on another device.
- It is read off the UI thread at most every 5 s. Nothing is read or written for demo devices, and their mic is never opened.
- **Open equalizer** opens the Equalizer page with the headset's output picked.

**Lighting card.**
- Zone chips (Both/All, or each zone), a 10-colour palette, a hex box, brightness and Lights off, with a 220 ms debounce.
- The preview is an ear cup for 2-zone headsets and zone blocks otherwise. It is a drawing of what Perifericious last set ("Not set by Perifericious" before that).
- On/off-only devices get On/Off chips and no colour sentence.
- "Let ... control lighting" appears only when `IZoneLighting.CanReleaseLighting` is true.
- Low/High chips replace the brightness slider when `BrightnessLevels` is 2-10.

### Unknown values

A value the device cannot report shows '?'. Its control is left unselected and unchanged; nothing is written until you choose a value. For write-only devices, the card shows what Perifericious set during this session.

### Threading

Each opened device has one serial worker in `DeviceRegistry`. All reads and writes go through `reg.Run(device, ...)`, and results come back on the UI thread.
- A refresh reads everything on the worker in one pass: battery, firmware, mic, each card's `Read`. Then it renders.
- A `DeviceException` means asleep: the page switches to the asleep state and keeps polling. Any other error stays inside its own card.
- Values pushed into controls from a read never write back. Sliders write on release, or 350 ms after a click or key change.

## Supported devices view

This view is SYSTEM > Supported devices; the welcome page links to it too. The catalog is gathered off the UI thread when the view first opens. It shows:
- the counts (verified / untested);
- a pointer to `docs\ADDING-DEVICES.md`;
- first, any **ignored device files**. Each entry has its file name, model and reason, with the full path in the tooltip. Driver load problems, feature-page problems and unmatched `--demo` specs are listed here too;
- one card per kind (Headsets / Keyboards / Mice / Other). Inside each card, models are grouped by vendor. Each model shows its capabilities and "Verified" (tick), "Untested" or "Untested (local file)". The tooltip has USB IDs, source and notes;
- an "Adding a device" card.

## Behaviour

- **One window, no tray, no service, no autostart.** Closing the window ends the process. Device handles are disposed when the registry is disposed.
- **Start-up:**
  - `DriverCatalog.WarmUp()` starts in Main on the thread pool.
  - The window is shown first.
  - After `Loaded`, the registry is built and does its first passive scan on the thread pool.
  - `reg.Start(30000, false)` then polls every 30 s, with **no watcher thread**: `WM_DEVICECHANGE` reaches the window's WndProc and calls `reg.RequestRefresh()`.
  - Feature pages are built on first visit only.
  - Measured (v0.2, keyboard plus 2 Bluetooth pairings, 5 runs):

    | Milestone | v0.2 | v0.1 |
    |---|---|---|
    | First frame after process start | 228-281 ms (median about 245 ms) | about 230 ms |
    | First device page | 342-414 ms | about 420 ms |
- **Threads:**
  - the UI thread;
  - one worker per open device;
  - short thread-pool tasks: catalog, scans, EQ file I/O, the update check;
  - the Mixer's worker, only while the Mixer page is on screen;
  - the Sidetone boost audio thread (MMCSS "Pro Audio"), only while the boost is on. It stops when the device page goes away or the window closes.
- **Refresh:**
  - A page re-reads when it becomes visible if its last read is older than 5 s.
  - All pages re-read every 60 s, so the nav rail is never stale.
  - An asleep page on screen re-reads every 3 s for as long as it is on screen; other asleep pages are retried every 10 s. Bringing the window back to the front refreshes an asleep page, and Retry reopens the device.
- **Rescans and reconnects:**
  - A rescan runs every 5 s for the first 90 s, then every 10 s.
  - Bluetooth is refreshed (debounced 600 ms) on a device change.
  - After resume from sleep, every device is reopened after 2 s.
- **Local packs.** A device matched only by a local pack shows **Connect** and is not opened until the user confirms.
- **Shortcuts.** F5 rescans and refreshes. Ctrl+1..9 switches pages, in rail order.
- **Memory:**
  - Software rendering is used.
  - The working set is trimmed once, 6 s after the first scan, and again when the window is minimised.
  - Measured (v0.2) with a keyboard and two Bluetooth pairings:
    - about 76 MB before the trim, 2-3 MB just after it;
    - 59 MB private bytes, 26 threads;
    - the same on the Mixer page; its meters cost about 3 ms CPU per second.
- **Errors:** errors appear in a dismissable bar under the header, which closes itself after 8 s. There are no modal dialogs. Confirmations (for example for multi-layer Spectrum profiles, or deleting a preset) use an in-window overlay that takes focus and gives it back.
- **Layout:**
  - One spacing scale (4 / 8 / 12 / 16 / 24 / 32) and one type ramp from `K`: 24 title, 15 card title, 13 body, 12 secondary, 11 caption.
  - A 160 DIP label column in every card.
  - Minimum window 820 x 560 DIP; default 1040 x 720, smaller on small screens.
  - Every focusable control shows an accent focus ring. Icon-only buttons have tooltips and automation names.
  - Motion is one 120 ms fade between pages.
- **Theme:**
  - Light or dark follows `AppsUseLightTheme`. The accent comes from `AccentPalette`.
  - Changes apply live (WM_SETTINGCHANGE "ImmersiveColorSet" / WM_DWMCOLORIZATIONCOLORCHANGED).
  - On Windows 11 the title bar uses DWM dark mode and the caption colours.

## Settings

Up to 0.2.0 the app was called OpenPeriph. On start, `AppPaths.MigrateSettings()` (`Core\AppPaths.cs`) copies every file of
`%APPDATA%\OpenPeriph` that `%APPDATA%\Perifericious` does not have yet, then writes `copied-from-OpenPeriph.txt` there so it
runs once. It never overwrites or deletes anything; the old folder stays for going back. The start-up cache moved from
`%LOCALAPPDATA%\OpenPeriph` to `%LOCALAPPDATA%\Perifericious` (the installer removes the old one).

`%APPDATA%\Perifericious\settings.txt` holds UI memory only:

| Key | Meaning |
|---|---|
| `lastPage` | `feature:<id>`, `bluetooth` or `device:<model name>`. |
| `mixer.output` | Endpoint id last picked on the Mixer page. |
| `eq.output` | Output last picked on the Equalizer page (registry GUID). |
| `eq.curve.<guid-slug>` | The curve kept for an output while its EQ is off: `boost|10 gains|filters|label`. |
| `light.<vendor-model-slug>.<zone-slug>`, `light.<slug>.brightness` | Last lighting colours per model. The earlier `headset.*` keys are still read as a fallback for headsets. |
| `keyboard.color`, `fx.<slug>.color` | Last effect colour. |
| `boost.<vendor-model-slug>.on`, `boost.<slug>.gain` | Sidetone boost switched on (`1`/`0`) and its level in whole dB, per headset model. |

Other files:

| Path | Contents |
|---|---|
| `%APPDATA%\Perifericious\eq\*.json` | Your EQ presets (`EqPresets.UserDir`). |
| `%LOCALAPPDATA%\Perifericious\startup.jitprofile` | The .NET multi-core JIT profile. |

## Updates page

- The check runs once, the first time the page opens, and never at start-up. "Check now" runs it again.
- Live firmware versions are passed only from devices that are connected right now: the Corsair VOID v2 headset (`corsair:10761`) and the Logitech G305 (`logitech:g305`).
- "Download & verify" opens an in-window confirmation. It states the file name, source host, size and destination (`Downloads\Perifericious`), and that the file is not installed, run or flashed.
