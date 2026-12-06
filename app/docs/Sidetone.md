# Sidetone

## Hardware ceiling

Hardware sidetone (`ISidetone`) stops at the headset's maximum, and on the Corsair VOID WIRELESS v2 that maximum is our 100 %.

**Verified 2026-12-06** on a VOID WIRELESS v2 (firmware 0.17.319) with `tests\bragiset.cs`:
- Bragi property 0x47 (sidetone level) accepts 0..1000 in steps of 10. Perifericious maps 0-100 % to 0-1000, so 100 % = 1000.
- Writing 1010 or 1100 is rejected with status 0x01, and the stored value stays unchanged. The firmware has no louder setting.
- Afterwards the level was restored to 1000 and the headset put back in hardware mode (0x03 = 1).
- Details and the probe tools: `docs\Corsair.md`.

So the only way to hear yourself louder is to add a second copy of your voice:
- **Sidetone boost** (preferred): Perifericious plays the mic into the same headset with up to +18 dB of extra gain and a short delay. Call partners hear you as before. See [Sidetone boost](#sidetone-boost).
- **Hear mic through Windows**: Windows' own "Listen to this device", at the mic level, with a longer delay. It keeps running after Perifericious closes.

## Hints on the headset page

- **Want it louder?** When sidetone shows its top level (slider at 100 %, read from the headset or dragged there, or the highest chip on few-step headsets), a quiet line under the slider says "That's the headset's maximum. Want it louder?" with a link, **Sidetone boost**. The link scrolls to the On this PC card, outlines the Sidetone boost row for 1.5 s (2 px `Accent` border and no fill, so the switch never looks on; one `DispatcherTimer`, no animation) and moves keyboard focus to its switch. It never turns the feature on. When Sidetone boost is running (or starting), the line reads "Sidetone boost is on, adding extra loudness." and has no link. When it is switched on but not running ("Paused" or "Waiting for headset"), it reads "Sidetone boost is switched on but not running right now." and keeps the link, which leads to the reason under the switch; when only Hear mic through Windows is on, it reads "Hear mic through Windows is on, adding extra loudness." instead. Where the switch can't be used (no Windows endpoint for the headset, or a demo device without `--demo-boost`) the link still scrolls there and outlines the card's note that explains why. While the slider thumb is dragged, the hint waits for the release (no page jump as the thumb crosses 100 %).
- **Mic muted.** When the headset reports its mic muted (`HeadsetStatus.MicKnown && MicBoomUp`, the VOID's boom up), sidetone is silent. The line under the slider then says "Mic is muted (boom up), so you won't hear yourself." instead of the louder hint. It follows each status read, like the hero card's Microphone fact ("Muted", "Boom up").
- **iCUE.** iCUE writes the same properties and can put the level back. A device page shows "iCUE is running. It can change these settings back. Quit it from the tray for the best results." while it runs (`src\VendorApps.cs`; dismissible for the session).
- Code: `AudioCard.Hints` / `UpdateHints` and `PcAudioCard.Reveal` in `src\UiCards.cs`. Screenshots: `--demo headset:"VOID WIRELESS" --demo-sidetone 100` (add `--demo-boost`, `--demo-mic-muted`, `--fake-vendor-app iCUE`).

## Hear mic through Windows

**Hear mic through Windows** adds a second copy of your voice on top of hardware sidetone. It uses Windows' own **"Listen to this device"** on the headset microphone, and plays only into the same headset's output.

Code: `src/Audio/MicMonitor.cs`. Test: `tests/micmonitor.cs`.

### Choice of approach

| Option | Result |
|---|---|
| 1. Windows "Listen to this device" + mic level + Microphone Boost | **Chosen.** It runs in the Windows audio engine, so Perifericious needs no thread, timer or process. Writes go through `IPolicyConfig::SetPropertyValue`, which the audio service performs, so **no admin rights are needed**. This was verified on this PC at medium integrity, not elevated. |
| 2. In-app WASAPI loop (capture -> gain -> render) | First only the fallback if option 1 needed admin rights. **Now built as [Sidetone boost](#sidetone-boost)**, because option 1 runs at unity gain: on the VOID v2 the mic level is already 100 % (0 dB) and the driver has no Microphone Boost, so it could not get louder. The loop's gain is separate from what call partners hear. It needs Perifericious running with a live audio thread. |

### How it works

| Setting | Where | Notes |
|---|---|---|
| Listen on/off | `{24DBB0FC-9311-4B3D-9CF0-18FF155639D4},1` (VT_BOOL) on the **capture** endpoint | Written through `IPolicyConfig.SetPropertyValue(captureId, FALSE, key, pv)`. |
| Listen output | `{24DBB0FC-...},0` (VT_LPWSTR render endpoint id). Missing or empty = **default playback device** | Always written and read back **before** listen is switched on. |
| `{24DBB0FC-...},2` | VT_BOOL. Probably the Listen tab's power-management choice; not confirmed | Read by nobody, never written. |
| Microphone level | `IAudioEndpointVolume` on the capture endpoint (percent and dB range) | This is **also the level call partners hear**. |
| Microphone Boost | `IDeviceTopology`: endpoint connector 0 -> `GetConnectedTo` -> walk `EnumPartsOutgoing` (capture direction) -> the first `IAudioVolumeLevel` part whose name contains "Boost" | Most USB headsets have none, so `ReadBoost()` returns null. Example on this PC (Realtek array mic): "Microphone" (-17..+20 dB) -> "Mute" -> "Microphone Boost" (0..10 dB, step 10). |

**Pairing.** Microphone and output are paired by Windows **container id** (`PKEY_Device_ContainerId`). The output must have a headphone, headset, handset or unknown form factor (`PKEY_AudioEndpoint_FormFactor` 3/5/6/10). When there is a choice, the output with the same adapter name is preferred. For a Bluetooth headset that is the Hands-Free output, which matters because the mic forces HFP anyway. Built-in endpoints, whose container is `{00000000-0000-0000-FFFF-FFFFFFFFFFFF}`, are never paired. `Enable()` checks all of this again before it writes anything, so it can never route the microphone to laptop speakers. If the headset disconnects, its mic and output go away together, so the listen stream has no source and cannot fall back to another output.

### API (`MicMonitor`)

| Member | Purpose |
|---|---|
| `FindHeadsets(includeInactive = false)` | List of `HeadsetEndpoints`: capture and render id and name, device name, container, render form factor. `includeInactive` also lists headsets that are off or disconnected, so the UI can show a stored Listen setting. |
| `Find(nameHint)` / `For(endpoints)` | Get a monitor. `nameHint` can be the model pack's `eq_device`, e.g. "CORSAIR VOID WIRELESS v2". |
| `IsAvailable`, `IsAvailableFor(hint)` | Both endpoints are active now. |
| `ReadState()` | Returns `Listening`, `TargetId`, `TargetIsHeadset`, `ListeningElsewhere` (on, but routed to another or the default device), `MicLevel`, `MicMuted` and `Boost`. This also shows a state that Windows or the user set before Perifericious. |
| `Enable(micLevelPercent = -1, boostDb = NaN)` | Sets the target to the headset output and reads it back, then turns listen on and reads it back. A negative percent or NaN leaves that level unchanged. Throws `DeviceException` with a short message. |
| `Disable()` | Turns listen off. The target stays on the headset. |
| `ReadMicLevel()`, `SetMicLevelPercent()`, `SetMicLevelDb()`, `SetMicMute()` | Microphone level with its range (`AudioLevel`: Percent, Db, MinDb, MaxDb, StepDb). |
| `ReadBoost()`, `SetBoostDb()` | Microphone Boost. The value snaps to the driver's step. `ReadBoost()` returns null when there is no boost. |
| `Capture()` / `Restore(snapshot)` | Exact put-back, including "key not set" (written as VT_EMPTY, which removes the value). |

Calls take a few ms each: enumerate 3-13 ms, a write about 3-13 ms. They can run on the UI thread or on a device worker. They are free-threaded Core Audio objects, released after every call, and nothing is kept open.

### Behaviour and caveats (tell the user in the UI)

- **It persists.** Like the Sound control panel checkbox, Listen stays on after Perifericious closes and after a reboot. Nothing of Perifericious runs in the meantime. The card should say so and offer Off. Alternatively, the UI can turn it off on window close if we decide it should be session-only.
- **Loudness.** The copy is the mic signal at the **capture level** (+ boost), mixed into the headset output. The output volume applies to it, while hardware sidetone ignores output volume. Raising the mic level also makes you louder for call partners.
- **Latency.** The Windows Listen path adds a short delay, measured in milliseconds rather than being instant like hardware sidetone. Together with hardware sidetone it can sound slightly doubled. Some users prefer hardware sidetone off while Hear mic through Windows is on. This was not measured here because no headset was connected; `--live` reports the timings.
- **Bluetooth.** Listening keeps the Hands-Free mic open, so the headset stays in HFP (narrowband) mode for as long as it is on.
- **Stored state.** On this PC, Windows already stores a Listen target on the Razer BlackShark V2 HS BT Hands-Free mic: the Razer A2DP "Headphones" output, with listen **off**. `ReadState()` reports it. `TargetIsHeadset` is false because it is not the paired HFP output.

### Tests

```
build.ps1 -Test micmonitor -Src Audio\MicMonitor.cs
bin\test-micmonitor.exe                 # read-only: all endpoints, pairs, stored listen state, levels, boost parts
bin\test-micmonitor.exe --write-test    # built-in mic, listen stays OFF: proves writes without admin, restores all
bin\test-micmonitor.exe --live VOID     # headset connected: brief enable at min(original, 10 %) mic level, restore
```

`--live` records everything first. It never raises a level, routes only to the same headset, holds for 1.5 s (`--hold`, max 5000 ms), disables, restores and verifies.

**Results, 2026-12-03.**
- No headset audio endpoint was active. The VOID receiver was not enumerated, and the BT headsets were paired but not connected. So `--live` stopped at "headset found", and nothing was enabled.
- `--write-test` on the Realtek array mic, not elevated, passed all checks:

| Check | Value | Result |
|---|---|---|
| Listen on/off | unset -> written False | 3-13 ms, no admin |
| Listen target | unset -> `""` | read back correctly |
| Mic level | 56.56 % -> 51.56 % | read back correctly |
| Boost | 10 dB -> 0 dB | read back correctly |
| `Enable()` to the PC speakers | | refused before any write |
| Restore | listen unset, target unset, 56.56 %, unmuted, boost 10 dB | identical; the registry shows no `{24DBB0FC}` values left |

- Our VT_BOOL False is stored in the MMDevices registry exactly like the value the Sound control panel left on the Razer, so this is the same store that panel uses.

### Sources

- Listen keys: pycaw `examples/notification_client_example.py` (known_keys: `{24dbb0fc-...},1` "Listen to this device", `,0` "Playback through this device"). Also AutoHotkey forum thread 67974 and a Qiita Q&A, which toggle the same key.
- IPolicyConfig: CLSID `870AF99C-171D-4F9E-AF0D-E63DF40C2BC9`, IID `F8679F50-850A-41CF-9C72-430F290290C8`. The vtable is from docs.rs `com-policy-config` and frgnca/AudioDeviceCmdlets `SOURCE/IPolicyConfig.cs`. The same interface is used by tartakynov/audioswitch and SoundSwitch.
- Core Audio headers in the Windows SDK: `mmdeviceapi.h`, `endpointvolume.h`, `devicetopology.h`, `functiondiscoverykeys_devpkey.h`, `devpkey.h`.

## Sidetone boost

**Sidetone boost** is approach 2 of the table above: Perifericious captures the headset microphone itself and plays it into the **same** headset's output, with extra gain (0 to +18 dB, default +6) and a short delay. It does not change what call partners hear.

Code: `src/Audio/SidetoneBoost.cs` (engine), `PcAudioCard` in `src/UiCards.cs` (UI). Test: `tests/sidetoneboost.cs`.

### On the headset page

- **Rows.** The On this PC card starts with a **Sidetone boost** switch ("Louder, only you hear it") and a **Boost level** slider ("Sidetone boost gain", 0 to +18 dB, step 1 dB, "+6 dB"). The driver's **Mic boost** further down is labelled "Driver gain, calls too", so the two boosts can't be mixed up. They sit above Hear mic through Windows, since the boost is the better option.
- **State.** Next to the switch: "Off", "Starting...", "On, ~25 ms" (estimated mic-to-ear delay), "Waiting for headset" (no Windows endpoints for it right now) or "Paused" (the last start failed or the stream died; the reason is the line under the switch).
- **Level.** Changes apply live while you drag (the engine glides to the new gain in 20 ms). The value is saved on release.
- **Both on.** With Hear mic through Windows on too, a line under the switch says "With Hear mic through Windows on too, you hear yourself twice. Use one of them."
- **Tooltip.** Perifericious plays your mic into this headset with extra gain; calls are unchanged; it works while Perifericious is open (minimised is fine) and stops when you close it; Windows shows the microphone-in-use icon while it runs.
- **Visibility.** The rows appear once `MicMonitor` finds the headset's paired mic and output (same pairing rule as Hear mic through Windows), or while the boost is switched on and waits for the headset. Demo devices show them disabled, and the card's note says why; `--demo-boost` shows them on with a made-up latency (~23 ms) and nothing opens.
- **Errors.** When the switch starts it and `Start()` fails, the error bar says "Couldn't turn Sidetone boost on: <reason>" and the switch goes back off. An automatic start that fails stays quiet: the state says "Paused" with the reason, and it tries again later. `Start()` waits up to 2 s, so an open failure (privacy block, exclusive mode) reaches the switch's error bar rather than turning into an automatic retry.
- **One boost per headset.** The engine keeps a process-wide set of the endpoint pairs it is playing. A second `Start()` on the same pair (two device pages of the same model match the same endpoints by name) fails with "Sidetone boost is already running for this headset.", so your voice is never played twice.

### Lifetime

- **Saved per headset model** in `settings.txt`: `boost.<vendor-model-slug>.on` (`1`/`0`) and `.gain` (whole dB). Nothing is saved for demo devices.
- **On start.** If it was on, it starts at the first Windows read of the page (when the headset's endpoints are there).
- **Headset gone.** The engine raises `Stopped(reason)` on its audio thread; the card marshals it with `Dispatcher.BeginInvoke`, re-reads the endpoints and shows "Waiting for headset" (or "Paused"). It starts again at a later read that finds the endpoints: the page's own refresh (page shown, the poll, F5, device changes), or a one-shot 5 s timer that the card arms only while the boost is wanted but not running. The page's poll pauses while the window is minimised; the timer does not, so a boost that dies while minimised comes back by itself. A restart waits at least 5 s after a run died, so a stream that keeps dying can't loop.
- **Stream invalidated.** When Windows invalidates one stream (Default Format changed in Sound settings, Spatial sound or enhancements toggled, exclusive mode, mic disabled) it stops signalling that stream's event, while the other keeps firing. Each stream has its own watchdog: one silent for more than 1 s ends the run with "The headset's microphone stopped sending audio." or "The headset's output stopped taking audio.", and the card restarts it with the new format. Both silent for 2 s: "The headset stopped sending audio."
- **Close.** When the device page goes away (device removed) or the window closes, `UiDevicePage.Close` -> `PcAudioCard.Close` marks the card closed, stops the engine and waits up to 200 ms for its thread to release the devices. A Windows read, start or `Stopped` callback still in flight checks the flag, so a dropped page can never start a boost again. The thread is a background thread anyway, so it never keeps the process alive.
- **Start and stop off the UI thread.** `Start()` (waits up to 2 s) runs on the thread pool. Switching off doesn't wait either.

### Engine

- **Thread.** One background thread per run, MTA, priority Highest, registered with MMCSS "Pro Audio" (normal priority if that fails).
- **Safety.** Before anything opens, the audio thread checks the pair again with the `MicMonitor.Enable` rule: same container, render form factor 3/5/6/10, never the built-in container. There is no fallback to the default device, so the mic can never be played into speakers.
- **Capture.** Shared mode, event-driven, the mic's own mix format (float32, 16-bit, packed 24-bit, 32-bit int; plain or `WAVE_FORMAT_EXTENSIBLE`), the device's default period. Silent packets count as zeros. Downmix to mono.
- **DSP** (`SidetoneDsp`): gain glides over a 20 ms one-pole and starts at the target (no ramp at start-up). Then a peak limiter with instant attack, 60 ms release and a -1 dBFS ceiling; no lookahead, so no added delay. A NaN or infinite input sample becomes silence, so it never reaches the headset mix (where it could poison an Equalizer APO filter) and never sticks in the limiter.
- **Jitter ring.** Target one capture period. Output starts once the ring reaches it. Past target + 2 capture periods + 1 render period, the oldest audio is dropped back to the target (a drop). If the output is about to run dry, it is padded with silence (an underrun).
- **Render.** Float32 `WAVE_FORMAT_EXTENSIBLE` at the capture rate on the output's channel count, with `AUTOCONVERTPCM | SRC_DEFAULT_QUALITY`, so Windows resamples. Event-driven, up to 2 render periods queued. The session is named "Perifericious sidetone boost" in the volume mixer.
- **Latency estimate.** Capture stream latency + ring + render padding + render stream latency, smoothed. Before the first output pass the card uses the targets (stream latencies + one capture period + two render periods).

### Caveats

- **Only while Perifericious is open.** There is no tray: closing the window ends the boost. Minimised is fine.
- **Privacy indicator.** While it runs, Windows lists Perifericious as using the microphone.
- **Mic privacy setting.** If "Let desktop apps access your microphone" is off, Start fails with "Windows is blocking microphone access for desktop apps (Settings > Privacy & security > Microphone)."
- **Exclusive mode.** If another app holds the headset in exclusive mode, Start fails with "Another app is using the headset in exclusive mode."
- **Output volume applies.** The boost is mixed into the headset output, so the Windows output volume scales it (hardware sidetone ignores it).
- **Bluetooth.** Like Hear mic through Windows, an open mic keeps a Bluetooth headset in Hands-Free (narrowband) mode.
- **Verified on hardware 2026-12-06** (VOID WIRELESS v2, `test-sidetoneboost.exe --live VOID`):
  - Both streams 48 kHz stereo float32, 10 ms periods. Start took 143-242 ms and Stop 14-15 ms.
  - Estimated latency about 10 ms, steady. Capture and render stream latency both report 0, so the wireless link's own delay is not included.
  - 0 underruns and 0 drops in a 4 s run at 0 dB (boom up, silence) and an 8 s run at +6 dB while talking.
  - Peaks at +6 dB were -40 to -6 dBFS, so the limiter never acted. Loudness at +6 dB was fine.
  - **Open issue: the user hears about half a second of delay.** The app's own buffering is about 10 ms, so the rest is outside the engine: the receiver/driver capture and render paths, the wireless link, or Windows audio processing (APOs). To investigate next: measure the round trip with a click, try raw/communications stream options, and compare with Hear mic through Windows.
  - Not run on hardware: the in-app switch and auto-restart (only demo screenshots), the one-stream watchdog, and unplug/replug.

### API (`SidetoneBoost`)

| Member | Purpose |
|---|---|
| `Find(nameHint)` / `For(endpoints)` | Get a boost for a headset pair (`Find` enumerates: off the UI thread). |
| `Start()` | Starts the audio thread and waits up to 2 s for both streams. A failure in that time throws `DeviceException` with a short message; a later one arrives as `Stopped(reason)`. No-op while running. Throws at once when another boost in this process runs on the same endpoint pair. |
| `Stop()` / `Dispose()` | Stops, waits up to 200 ms for the thread, raises `Stopped(null)`. Harmless when repeated. |
| `GainDb` | 0..18 dB (NaN -> 0), settable live from any thread. |
| `Running`, `Stats` | State and a `SidetoneBoostStats` snapshot: latency parts, periods, formats, underruns, drops, peak, limiter, gain. |
| `event Stopped` | Reason, or null after `Stop()`. Raised on the audio thread when the stream dies: handlers use `Dispatcher.BeginInvoke`, never `Invoke`. |

`SidetoneDsp` (no devices): `Process(buf, offset, count, targetGainDb)` in place on mono samples, `ToMono`, `FromMono`, `ClampGainDb`, `DbToGain`, `GainToDb`.

### Tests

```
build.ps1 -Test sidetoneboost -Src Audio\MicMonitor.cs,Audio\SidetoneBoost.cs
bin\test-sidetoneboost.exe --dsp            # offline: unity, +6 dB, limiter ceiling, smoothing, silence, NaN/Inf, clamp, down/upmix, speed
bin\test-sidetoneboost.exe --list           # read-only: the headset pairs the boost may target
bin\test-sidetoneboost.exe --live <name>    # OPENS THE MIC and plays it into the same headset (--gain, --hold); prints Stats
```

**Results, 2026-12-06.** `--dsp`: all 18 checks pass (unity error 0; +6 dB ratio 1.9953; full-scale sine and square at +18 dB peak at -1.000 dBFS; smoothing step at most 0.000361; 10 s of audio in about 3 ms). `--list` and `--live` have not been run yet. UI checked with `--offline --demo headset:"VOID WIRELESS" --demo-sidetone 100 --demo-boost` screenshots, dark and light, 1040 and 820 wide.
