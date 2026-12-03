# Audio (Windows Core Audio)

Files: `src/Audio/CoreAudio.cs` (shared interop + MTA worker), `src/Audio/Mixer.cs` (volume mixer), `tests/mixer.cs` (live harness).
Both source files are C# 5 and have no UI types. They need no extra assembly references: COM goes through `[ComImport]`
interfaces, and the P/Invoke calls are to ole32, shlwapi and kernel32.

---

## Mixer

### What it gives you

| Member | Notes |
|---|---|
| `new Mixer()` | Starts one MTA worker thread, creates the MMDeviceEnumerator and registers for endpoint notifications. About 5 ms. |
| `List<AudioEndpointInfo> GetEndpoints()` / `GetEndpoints(EDataFlow)` | Lists active outputs (or, with `eCapture`, microphones). Each entry has `Id`, `Name` ("Headphones (CORSAIR VOID WIRELESS v2)"), `Description` ("Headphones"), `DeviceName` ("CORSAIR VOID WIRELESS v2": the same name Equalizer APO and `IHostEq.AudioDeviceName` use), `IconPath`, `IsDefault` (console/multimedia role), `IsDefaultCommunications`, `Volume` 0-100, `VolumeScalar` 0..1, `Muted`. |
| `GetEndpoint(id)`, `GetDefaultEndpointId(flow, role)` | One endpoint, or the id of the default endpoint for a role (null when there is none). |
| `SetEndpointVolume(id, 0..100)`, `SetEndpointVolumeScalar(id, 0..1)`, `SetEndpointMute(id, bool)` | Master volume and mute. |
| `List<AudioSessionInfo> GetSessions(endpointId)` | The apps on an endpoint. The first call starts watching that endpoint. |
| `SetSessionVolume(endpointId, key, 0..100)`, `SetSessionVolumeScalar(...)`, `SetSessionMute(endpointId, key, bool)` | Applies to every session in the app's group. |
| `StopSessions(endpointId)` | Stops watching an endpoint and releases its sessions. |
| `ReadPeaks(MixerPeaks)` | Peak meters; see below. |
| `SetDefaultEndpoint(id, includeCommunications)` / `SetDefaultEndpoint(id, ERole)` | Default device switch through IPolicyConfig; see below. |
| `event Changed` (`MixerChangedEventArgs`) | Raised on the worker thread. See Events. |
| `Dispose()` | Unregisters every callback, releases every COM object and joins the thread. Calling it twice is safe. Any call after it throws `DeviceException("The audio mixer is closed.")`. |

**Sessions (apps).** `AudioSessionInfo` groups every Windows audio session of one executable on one endpoint.
- `Key` is `"app:<exe path, lower-case>"`, `"pid:<n>"` when the path cannot be read, or `"system"` for system sounds. System sounds always form one group, listed first; the other apps follow by name.
- `ProcessName` is the exe name without `.exe`.
- `DisplayName` is the session's own display name (`@resource` strings are resolved). Failing that it is the exe's `FileDescription` ("Google Chrome"), and failing that `ProcessName`.
- `IconPath` is `"file"` or `"file,index"` (a negative index is a resource id). It is the session's icon, else the exe path. Load it with ExtractIconEx or `Icon.ExtractAssociatedIcon`.
- The other fields are `ExePath`, `ProcessIds`, `SessionCount`, `IsSystemSounds`, `State` (Active if any session in the group is playing, else Inactive), `Volume`/`VolumeScalar` (taken from the first active session, else the first session) and `Muted` (true only when every session is muted).
- Expired sessions are dropped.

**Errors.** Audio problems throw `DeviceException` with short user text:
- "That audio device is no longer available." (E_NOTFOUND, AUDCLNT_E_DEVICE_INVALIDATED, RPC_E_DISCONNECTED)
- "That app is no longer playing audio."
- "The Windows audio service is not running."
- "Windows audio is not responding." (a 5 s timeout)
- "Windows audio refused the change (what, 0x...)."

Bad arguments (for example a volume outside 0-100) throw `ArgumentOutOfRangeException`.

### Events

`Changed` reports one of four kinds:

| `Kind` | Meaning | What to do |
|---|---|---|
| `Endpoints` | An endpoint was added, removed, enabled or disabled, an endpoint name or icon changed, or a default changed. Bursts are merged into one event. | Call `GetEndpoints` again. |
| `EndpointVolume` | Master volume or mute changed (hardware keys, the Windows flyout, or us). `VolumeScalar`, `Volume` and `Muted` are set. | Update the slider. |
| `Sessions` | An app appeared or went away, started or stopped playing, or changed name or icon on `EndpointId`. | Call `GetSessions(EndpointId)` again. |
| `SessionVolume` | An app's volume or mute changed. `SessionKey`, `VolumeScalar`, `Volume` and `Muted` are set. | Update that row. |

`FromThisApp` is true when the change came from a call made in this process: every write passes `Mixer.EventContext` as the
Core Audio event context. The UI can skip echoing those changes back into a slider the user is dragging.

Events are raised on the mixer's worker thread. **The caller marshals them**, for example with
`Dispatcher.BeginInvoke`. Do not block in the handler. A handler may call Mixer methods: they run inline on the worker.

### Peak meters (cheap, on demand only)

`ReadPeaks(MixerPeaks into)` makes one hop to the worker and calls `IAudioMeterInformation.GetPeakValue` once per endpoint
from the last `GetEndpoints` and once per session on watched endpoints. It fills:
- `into.Endpoints[endpointId]`;
- `into.Sessions[endpointId][key]`, the maximum over the sessions in the group.

Reuse one `MixerPeaks`: its dictionaries are cleared and refilled, not reallocated. Endpoint meters are activated the first
time they are read. Nothing reads meters outside `ReadPeaks`, and there is no timer. The UI polls at about 20 Hz only while the
mixer page is visible.

Peaks are post-volume: a muted app reads 0.

Measured on this PC with 2 endpoints and 2 sessions: **0.08 ms per ReadPeaks call**.

### Default output device (IPolicyConfig)

Windows has no documented API for changing the default device. The mixer uses the undocumented `IPolicyConfig`, as the
Windows Sound control panel does:
- CLSID `PolicyConfigClient` = `870AF99C-171D-4F9E-AF0D-E63DF40C2BC9`.
- IID `F8679F50-850A-41CF-9C72-430F290290C8`.
- `SetDefaultEndpoint(LPCWSTR id, ERole role)` is the 11th method after IUnknown.

The same IID, CLSID and method order are used for Windows 7, 8 and 10 (RS1 and later) through 11 by:
- **EarTrumpet**: `EarTrumpet/Interop/MMDeviceAPI/IPolicyConfig.cs` ("Win7-Win8, W10_RS1-Present": 8 unused slots, then GetPropertyValue, SetPropertyValue, SetDefaultEndpoint, SetEndpointVisibility) and `PolicyConfigClient.cs`.
- **SoundSwitch**: `SoundSwitch.Audio.Manager/Interop/Interface/ComGuid.cs` (`POLICY_CONFIG_IID`, `POLICY_CONFIG_CLIENT_IID`) and `Interface/Policy/IPolicyConfig.cs` (all 12 methods named, in this order).
- **AudioDeviceCmdlets**: it calls `PolicyConfigClient.SetDefaultEndpoint` for `eCommunications` and `eMultimedia`.

The class is registered `ThreadingModel=Both` in AudioSes.dll, so it is created in-process on the MTA worker. Windows 10
1507/1511 used other IIDs. There the cast fails and the call throws
`DeviceException("Switching the default device is not supported on this version of Windows.")`.

`SetDefaultEndpoint(id, true)` sets the console, multimedia and communications roles. This matches what the Sound control
panel's "Set Default" does.

### Threading

- **One MTA worker per Mixer** (`MtaWorker` in CoreAudio.cs, a 256 KB stack). Every Core Audio call runs on it, so COM objects are created and released in one apartment.
- **Why the MTA.** The docs for `IAudioSessionManager2::RegisterSessionNotification` say a client must initialise COM as MTA, or it gets no session notifications. The WPF UI thread is STA. All Core Audio classes are registered `ThreadingModel=Both` (MMDevApi.dll, AudioSes.dll), so they live directly in the MTA with no proxies.
- **Public methods** may be called from any thread, including the UI thread. They block until the worker finishes, which takes milliseconds: `GetEndpoints` about 1 ms once warm, `GetSessions` 8-40 ms the first time and about 1 ms after that.
- **Callbacks** (`IMMNotificationClient`, `IAudioEndpointVolumeCallback`, `IAudioSessionNotification`, `IAudioSessionEvents`) arrive on audio-service RPC threads. They only copy their arguments and post to the worker. The docs forbid (un)registering or releasing from inside these callbacks. The `IAudioSessionControl` handed to `OnSessionCreated` is free-threaded, so it is adopted on the worker.
- **Idle cost.** The worker sleeps on a monitor while idle. There are no timers. A closed mixer leaves nothing behind.

### Lifetime and memory

Create a `Mixer` when the mixer page is first shown. Dispose it when the window closes, or when the page is hidden, if you want
the thread and the callbacks gone.

Every COM pointer is released once per acquisition (`CoreAudio.Release` = `Marshal.ReleaseComObject`). Interface casts of an RCW
are not acquisitions.

`tests/mixer.cs` checks this with two loops:
- open, list, read sessions, read peaks and close, 1000 (and 4000) times;
- open and close sessions on one mixer, 1000 (and 4000) times.

Results on this PC:

| | Handles | Threads | Private bytes |
|---|---|---|---|
| Open/close loop, 1000 iterations | 300 -> 300 | 13 -> 13 | 13.3 -> 18.5 MB |
| Open/close loop, 4000 iterations | 288 -> 288 | 11 -> 11 | 12.9 -> 18.6 MB |
| Sessions loop | +1 | | flat (18.8 -> 18.6 MB) |

The private-bytes rise is the same +5.5 MB for 4000 iterations as for 1000: it is one-time heap and native cache growth, not
a per-iteration leak. An open/close costs about 5.5 ms.

### Tests (`tests/mixer.cs`)

Build: `build.ps1 -Test mixer -Src Audio\CoreAudio.cs,Audio\Mixer.cs`.
Run: `bin\test-mixer.exe [--read-only] [--leak N] [--endpoint <name part>]`.

The harness:
1. Enumerates output and input endpoints, and the sessions on every output.
2. Times 40 peak polls at 20 Hz, plus a tight loop of 1000.
3. **Endpoint write test**, on the endpoint whose name contains `--endpoint` (default "VOID"), else on the default endpoint. It records the volume, LOWERS it by 0.02, reads it back, restores the exact scalar and verifies. The mute toggle runs only if the endpoint was unmuted (mute, read back, unmute, verify).
4. **Session write test**, on one single-session app on the same endpoint, with the same steps.
5. **Default device test.** It re-asserts the current default for each role (no change) and checks the three defaults are unchanged. Windows still broadcasts `OnDefaultDeviceChanged` for this.
6. Checks the error path (a bogus id throws DeviceException) and that calls after Dispose throw.
7. Runs the leak loops.

Nothing is ever raised above its original level, and nothing plays sound.

---

## Core Audio interop (`CoreAudio.cs`) - for other audio features

### Interfaces

Each interface is declared in Windows SDK 10.0.26100.0 header order, and the order was checked method by method against the
header. All methods are `[PreserveSig]` and return the HRESULT.

`IAudioSessionControl2` and `IAudioSessionManager2` re-declare their base interface's methods first. .NET `[ComImport]`
interfaces do not inherit vtable slots.

| Header | Interfaces (IID) |
|---|---|
| `um/mmdeviceapi.h` | `IMMDeviceEnumerator` (A95664D2-9614-4F35-A746-DE8DB63617E6), `IMMDevice` (D666063F-1587-4E43-81F1-B948E807363F), `IMMDeviceCollection` (0BD7A1BE-7A1A-44DB-8397-CC5392387B5E), `IMMEndpoint` (1BE09788-6894-4089-8586-9A2A6C265AC5), `IMMNotificationClient` (7991EEC9-7E89-4D85-8390-6C703CEC60C0); coclass `MMDeviceEnumerator` (BCDE0395-E52F-467C-8E3D-C4579291692E) |
| `um/endpointvolume.h` | `IAudioEndpointVolume` (5CDF2C82-841E-4546-9722-0CF74078229A), `IAudioEndpointVolumeCallback` (657804FA-D6AD-4496-8A60-352752AF4F89), `IAudioMeterInformation` (C02216F6-8C67-4B5B-9D00-D008E73E0064) |
| `um/audiopolicy.h` | `IAudioSessionManager` (BFA971F1-4D5E-40BB-935E-967039BFBEE4), `IAudioSessionManager2` (77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F), `IAudioSessionEnumerator` (E2F5BB11-0570-40CA-ACDD-3AA01277DEE8), `IAudioSessionControl` (F4B1A599-7266-4319-A8CA-E70ACB11E8CD), `IAudioSessionControl2` (BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D), `IAudioSessionNotification` (641DD20B-4D41-49CC-ABA3-174B9477BB08), `IAudioSessionEvents` (24918ACC-64B3-37C1-8CA9-74A66E9957A8) |
| `um/audioclient.h` | `ISimpleAudioVolume` (87CE5498-68D6-44E5-9215-6DA47EF883D8) |
| `um/propsys.h` | `IPropertyStore` (886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99) |
| undocumented | `IPolicyConfig` (F8679F50-850A-41CF-9C72-430F290290C8), coclass `PolicyConfigClient` (870AF99C-171D-4F9E-AF0D-E63DF40C2BC9) |

Enums: `EDataFlow`, `ERole`, `DeviceState` (DEVICE_STATE_*), `AudioSessionState`, `AudioSessionDisconnectReason`.

Points to watch in the declarations:
- `OnPropertyValueChanged` takes `PROPERTYKEY` **by value**, as in the header.
- `IsSystemSoundsSession` returns S_OK (0) for the system sounds session and S_FALSE (1) otherwise.
- `LPCGUID` event contexts in callbacks are `IntPtr`; read them with `CoreAudio.ReadGuid`.
- Read `AUDIO_VOLUME_NOTIFICATION_DATA` with `CoreAudio.ReadVolumeNotification`. Its offsets are context 0, bMuted 16, master 20, nChannels 24, channels 28.

### PROPVARIANT and property keys

`PropVariant` is `vt` plus three reserved WORDs, followed by two pointer-sized fields. That makes it 16 bytes on x86 and 24 on
x64, the size of the real PROPVARIANT.
- `AsString()` reads VT_LPWSTR, or the first item of VT_VECTOR|VT_LPWSTR.
- `AsInt()` reads VT_UI4, VT_I4 and VT_BOOL.
- `AsGuid()` reads VT_CLSID.
- `AsBlob()` reads VT_BLOB.
- Always call `Clear()` (PropVariantClear) afterwards. The `CoreAudio.GetString` / `GetInt` / `GetGuid` / `GetStrings` helpers do this for you.

`PKey` holds the common keys:

| Key | Holds |
|---|---|
| `Device_FriendlyName` | "Headphones (CORSAIR VOID WIRELESS v2)" |
| `Device_DeviceDesc` | "Headphones" |
| `DeviceInterface_FriendlyName` | "CORSAIR VOID WIRELESS v2" |
| `DeviceClass_IconPath` | the endpoint icon |
| `Device_EnumeratorName` | "USB", "BTHENUM" ... |
| `Device_ContainerId` | joins the render and capture endpoints of one physical headset |
| `Device_InstanceId` | the device instance id |
| `AudioEndpoint_FormFactor` | 3 headphones, 5 headset ... |
| `AudioEndpoint_GUID` | the endpoint GUID |
| `AudioEndpoint_Disable_SysFx` | whether enhancements are off |
| `AudioEndpoint_JackSubType` | the jack subtype |

The values come from `functiondiscoverykeys_devpkey.h` and `mmdeviceapi.h`.

### Helpers

| Helper | Purpose |
|---|---|
| `CoreAudio.CreateEnumerator()` | Creates an MMDeviceEnumerator. |
| `CoreAudio.Activate<T>(device)` | Activates T on a device (IAudioEndpointVolume, IAudioMeterInformation, IAudioSessionManager2 ...). |
| `CoreAudio.GetId(device)` | The endpoint id. |
| `CoreAudio.Release(obj)` | Releases one acquisition; never throws. |
| `CoreAudio.Check(hr, what)` / `CoreAudio.Error(hr, what)` | Turn an HRESULT into a DeviceException. |
| `CoreAudio.ResolveIndirect("@dll,-id")` | Resolves an indirect string (SHLoadIndirectString). |
| `CoreAudio.NormalizeIconPath` | Strips the `@` and expands environment variables. |
| `MtaWorker` | `Post`, `Invoke`/`Invoke<T>` (5 s timeout, rethrows; runs inline on the worker), and `Dispose(finalWork)`. |

### Rules for new audio code

1. Do all Core Audio work on an `MtaWorker`. You can create your own worker, or put a small API on top of `Mixer` if you need its state.
2. Release once per acquisition. Unregister every callback you registered before releasing the object it was registered on.
3. In callbacks, copy the arguments and Post. Never block, release or (un)register inside a callback.
4. Pass `Mixer.EventContext` (or your own GUID) as the event context of every write, so your own echoes can be recognised.
5. Tests that change a Windows audio setting follow the record, lower, read back, restore, verify pattern of `tests/mixer.cs`, and report before, after and restored values.
