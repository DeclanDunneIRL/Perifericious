# Sidetone

## Hardware ceiling

Hardware sidetone (`ISidetone`) stops at the headset's maximum, and on the Corsair VOID WIRELESS v2 that maximum is our 100 %.

**Verified 2026-12-06** on a VOID WIRELESS v2 (firmware 0.17.319) with `tests\bragiset.cs`:
- Bragi property 0x47 (sidetone level) accepts 0..1000 in steps of 10. Perifericious maps 0-100 % to 0-1000, so 100 % = 1000.
- Writing 1010 or 1100 is rejected with status 0x01, and the stored value stays unchanged. The firmware has no louder setting.
- Afterwards the level was restored to 1000 and the headset put back in hardware mode (0x03 = 1).
- Details and the probe tools: `docs\Corsair.md`.

So the only way to hear yourself louder is to add a second copy of your voice: **Hear mic through Windows**.

## Hints on the headset page

- **Want it louder?** When sidetone shows its top level (slider at 100 %, read from the headset or dragged there, or the highest chip on few-step headsets), a quiet line under the slider says "That's the headset's maximum. Want it louder?" with a link, **Hear mic through Windows**. The link scrolls to the On this PC card, outlines that row for 1.5 s (2 px `Accent` border and no fill, so the switch never looks on; one `DispatcherTimer`, no animation) and moves keyboard focus to its switch. It never turns the feature on. When it is already on, the line reads "Hear mic through Windows is on, adding extra loudness." and has no link. Where the switch can't be used (no Windows endpoint for the headset, or a demo device) the link still scrolls there and outlines the card's note that explains why. While the slider thumb is dragged, the hint waits for the release (no page jump as the thumb crosses 100 %).
- **Mic muted.** When the headset reports its mic muted (`HeadsetStatus.MicKnown && MicBoomUp`, the VOID's boom up), sidetone is silent. The line under the slider then says "Mic is muted (boom up), so you won't hear yourself." instead of the louder hint. It follows each status read, like the hero card's Microphone fact ("Muted", "Boom up").
- **iCUE.** iCUE writes the same properties and can put the level back. A device page shows "iCUE is running. It can change these settings back. Quit it from the tray for the best results." while it runs (`src\VendorApps.cs`; dismissible for the session).
- Code: `AudioCard.Hints` / `UpdateHints` and `PcAudioCard.Reveal` in `src\UiCards.cs`. Screenshots: `--demo headset:"VOID WIRELESS" --demo-sidetone 100` (add `--demo-mic-muted`, `--fake-vendor-app iCUE`).

## Hear mic through Windows

**Hear mic through Windows** adds a second copy of your voice on top of hardware sidetone. It uses Windows' own **"Listen to this device"** on the headset microphone, and plays only into the same headset's output.

Code: `src/Audio/MicMonitor.cs`. Test: `tests/micmonitor.cs`.

### Choice of approach

| Option | Result |
|---|---|
| 1. Windows "Listen to this device" + mic level + Microphone Boost | **Chosen.** It runs in the Windows audio engine, so Perifericious needs no thread, timer or process. Writes go through `IPolicyConfig::SetPropertyValue`, which the audio service performs, so **no admin rights are needed**. This was verified on this PC at medium integrity, not elevated. |
| 2. In-app WASAPI loop (capture -> gain -> render) | Not built. It was only the fallback if option 1 needed admin rights. It would give a gain that is separate from what call partners hear. It would also need Perifericious running with a live audio thread. Keep it in mind if users ask for "louder sidetone without changing my call level". |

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
