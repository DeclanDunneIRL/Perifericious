// Audio\CoreAudio.cs - shared Windows Core Audio interop for Perifericious (C# 5, no extra assembly references).
//
// What is here
//   - [ComImport] declarations of the Core Audio interfaces (MMDevice API, endpoint volume, metering, session policy),
//     IPropertyStore + PROPVARIANT/PROPERTYKEY handling and the common PKEY_* values.
//   - IPolicyConfig (undocumented, default-endpoint switch) - see the note on that interface.
//   - CoreAudio: small helpers (enumerator, Activate, property reads, Release, HRESULT -> DeviceException).
//   - MtaWorker: a serial worker thread in the multithreaded apartment. All Core Audio calls in Perifericious run on one.
//
// Vtable order
//   Every interface below lists its methods in exactly the order of the Windows SDK header (10.0.26100.0) named in its
//   comment: um\mmdeviceapi.h, um\endpointvolume.h, um\audiopolicy.h, um\audioclient.h (ISimpleAudioVolume) and
//   um\propsys.h (IPropertyStore). .NET COM interop does not inherit vtables between [ComImport] interfaces, so a derived
//   interface (IAudioSessionControl2, IAudioSessionManager2) re-declares the base methods first, in base order.
//   All methods are [PreserveSig] and return the HRESULT, so failures are mapped to DeviceException by CoreAudio.Check and
//   S_FALSE results (IsSystemSoundsSession) stay visible.
//
// Threading rules (read docs\Audio.md)
//   - Call Core Audio only from an MTA thread. Use an MtaWorker; never the WPF UI thread (STA): session notifications are only
//     delivered to clients that use the MTA (IAudioSessionManager2::RegisterSessionNotification remarks, MSDN).
//   - Callbacks (IMMNotificationClient, IAudioEndpointVolumeCallback, IAudioSessionEvents, IAudioSessionNotification) arrive on
//     audio-service RPC threads. Do no Core Audio work inside them: copy the arguments and Post the work to the worker. MSDN
//     forbids (un)registering or releasing from inside these callbacks (deadlock).
//   - Release every interface you obtain with CoreAudio.Release exactly once per acquisition (out parameter / Activate).
//     A cast of an RCW to another interface is the same RCW and needs no extra release.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Perifericious
{
    // ---------------------------------------------------------------- enums / structs (mmdeviceapi.h, audiosessiontypes.h, audiopolicy.h)

    /// <summary>EDataFlow (mmdeviceapi.h).</summary>
    public enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }

    /// <summary>ERole (mmdeviceapi.h).</summary>
    public enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    /// <summary>AudioSessionState (audiosessiontypes.h).</summary>
    public enum AudioSessionState { Inactive = 0, Active = 1, Expired = 2 }

    /// <summary>AudioSessionDisconnectReason (audiopolicy.h).</summary>
    public enum AudioSessionDisconnectReason
    {
        DeviceRemoval = 0, ServerShutdown = 1, FormatChanged = 2, SessionLogoff = 3, SessionDisconnected = 4, ExclusiveModeOverride = 5
    }

    /// <summary>DEVICE_STATE_* flags (mmdeviceapi.h).</summary>
    [Flags]
    public enum DeviceState { Active = 1, Disabled = 2, NotPresent = 4, Unplugged = 8, All = 15 }

    /// <summary>PROPERTYKEY (wtypes.h): GUID fmtid + DWORD pid, 20 bytes.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct PropertyKey
    {
        public Guid fmtid;
        public int pid;
        public PropertyKey(Guid fmtid, int pid) { this.fmtid = fmtid; this.pid = pid; }
        public bool Matches(PropertyKey o) { return fmtid == o.fmtid && pid == o.pid; }
    }

    /// <summary>
    /// PROPVARIANT (propidl.h): 16 bytes on x86, 24 on x64. vt + 3 reserved WORDs, then the union. The union is read as two
    /// pointer-sized fields, which covers every type used here: LPWSTR (p1), VT_UI4/VT_BOOL (low bits of p1), VT_CLSID (p1 -> GUID),
    /// VT_BLOB and VT_VECTOR|VT_LPWSTR ({ULONG count; T* items}: count in p1, pointer in p2 on both bitnesses).
    /// Always free with Clear() (PropVariantClear) after IPropertyStore.GetValue.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PropVariant
    {
        public ushort vt;
        public ushort r1, r2, r3;
        public IntPtr p1;
        public IntPtr p2;

        public const ushort VT_EMPTY = 0, VT_I4 = 3, VT_BOOL = 11, VT_UI4 = 19, VT_LPWSTR = 31, VT_BLOB = 65, VT_CLSID = 72, VT_VECTOR = 0x1000;

        /// <summary>The value as a string: VT_LPWSTR, or the first string of VT_VECTOR|VT_LPWSTR; null otherwise.</summary>
        public string AsString()
        {
            if (vt == VT_LPWSTR) return p1 == IntPtr.Zero ? null : Marshal.PtrToStringUni(p1);
            if (vt == (VT_VECTOR | VT_LPWSTR))
            {
                int n = unchecked((int)(long)p1);
                if (n > 0 && p2 != IntPtr.Zero) { IntPtr s = Marshal.ReadIntPtr(p2); return s == IntPtr.Zero ? null : Marshal.PtrToStringUni(s); }
            }
            return null;
        }

        /// <summary>VT_UI4 / VT_I4 / VT_BOOL as an int; null for other types.</summary>
        public int? AsInt()
        {
            if (vt == VT_UI4 || vt == VT_I4) return unchecked((int)(long)p1);
            if (vt == VT_BOOL) return unchecked((short)(long)p1) != 0 ? 1 : 0;
            return null;
        }

        /// <summary>VT_CLSID as a Guid; null for other types.</summary>
        public Guid? AsGuid()
        {
            if (vt != VT_CLSID || p1 == IntPtr.Zero) return null;
            return (Guid)Marshal.PtrToStructure(p1, typeof(Guid));
        }

        /// <summary>VT_BLOB bytes; null for other types.</summary>
        public byte[] AsBlob()
        {
            if (vt != VT_BLOB) return null;
            int n = unchecked((int)(long)p1);
            if (n <= 0 || p2 == IntPtr.Zero) return new byte[0];
            var b = new byte[n]; Marshal.Copy(p2, b, 0, n); return b;
        }

        /// <summary>Frees what the variant owns (PropVariantClear) and resets it to VT_EMPTY.</summary>
        public void Clear() { CoreAudio.PropVariantClear(ref this); }
    }

    /// <summary>Well-known property keys (functiondiscoverykeys_devpkey.h, mmdeviceapi.h).</summary>
    public static class PKey
    {
        static readonly Guid DevDescGuid = new Guid(0xa45c254e, 0xdf1c, 0x4efd, 0x80, 0x20, 0x67, 0xd1, 0x46, 0xa8, 0x50, 0xe0);
        static readonly Guid EndpointGuid = new Guid(0x1da5d803, 0xd492, 0x4edd, 0x8c, 0x23, 0xe0, 0xc0, 0xff, 0xee, 0x7f, 0x0e);

        /// <summary>"Headphones (CORSAIR VOID WIRELESS v2)" - the name Windows shows for an endpoint.</summary>
        public static readonly PropertyKey Device_FriendlyName = new PropertyKey(DevDescGuid, 14);
        /// <summary>"Headphones", "Speakers", "Microphone" - the endpoint description (user-renamable).</summary>
        public static readonly PropertyKey Device_DeviceDesc = new PropertyKey(DevDescGuid, 2);
        /// <summary>Enumerator ("USB", "BTHENUM", "HDAUDIO", "SWD").</summary>
        public static readonly PropertyKey Device_EnumeratorName = new PropertyKey(DevDescGuid, 24);
        /// <summary>"CORSAIR VOID WIRELESS v2" - the adapter / interface name (what Equalizer APO calls the device).</summary>
        public static readonly PropertyKey DeviceInterface_FriendlyName =
            new PropertyKey(new Guid(0x026e516e, 0xb814, 0x414b, 0x83, 0xcd, 0x85, 0x6d, 0x6f, 0xef, 0x48, 0x22), 2);
        /// <summary>Icon resource of the endpoint, e.g. "%windir%\system32\mmres.dll,-3011" (string list).</summary>
        public static readonly PropertyKey DeviceClass_IconPath =
            new PropertyKey(new Guid(0x259abffc, 0x50a7, 0x47ce, 0xaf, 0x08, 0x68, 0xc9, 0xa7, 0xd7, 0x33, 0x66), 12);
        /// <summary>PnP container of the physical device (GUID): joins render + capture endpoints of one headset.</summary>
        public static readonly PropertyKey Device_ContainerId =
            new PropertyKey(new Guid(0x8c7ed206, 0x3f8a, 0x4827, 0xb3, 0xab, 0xae, 0x9e, 0x1f, 0xae, 0xfc, 0x6c), 2);
        /// <summary>Device instance id of the endpoint, e.g. "SWD\MMDEVAPI\{0.0.0.00000000}.{guid}".</summary>
        public static readonly PropertyKey Device_InstanceId =
            new PropertyKey(new Guid(0x78c34fc8, 0x104a, 0x4aca, 0x9e, 0xa4, 0x52, 0x4d, 0x52, 0x99, 0x6e, 0x57), 256);
        /// <summary>EndpointFormFactor (VT_UI4): 0 RemoteNetwork, 1 Speakers, 2 LineLevel, 3 Headphones, 4 Microphone, 5 Headset, 6 Handset, 7 UnknownDigitalPassthrough, 8 SPDIF, 9 DigitalAudioDisplayDevice, 10 UnknownFormFactor.</summary>
        public static readonly PropertyKey AudioEndpoint_FormFactor = new PropertyKey(EndpointGuid, 0);
        /// <summary>Endpoint GUID as a string.</summary>
        public static readonly PropertyKey AudioEndpoint_GUID = new PropertyKey(EndpointGuid, 4);
        /// <summary>VT_UI4: non-zero when system effects (enhancements) are disabled for the endpoint.</summary>
        public static readonly PropertyKey AudioEndpoint_Disable_SysFx = new PropertyKey(EndpointGuid, 5);
        /// <summary>VT_UI4: KSJACK subtype GUID string of the jack.</summary>
        public static readonly PropertyKey AudioEndpoint_JackSubType = new PropertyKey(EndpointGuid, 8);
    }

    // ---------------------------------------------------------------- mmdeviceapi.h

    /// <summary>CoClass MMDeviceEnumerator, CLSID BCDE0395-E52F-467C-8E3D-C4579291692E (mmdeviceapi.h).</summary>
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    public class MMDeviceEnumeratorComObject { }

    /// <summary>IMMDeviceEnumerator (mmdeviceapi.h), IID A95664D2-9614-4F35-A746-DE8DB63617E6.</summary>
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(EDataFlow dataFlow, DeviceState dwStateMask, out IMMDeviceCollection ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient pClient);
    }

    /// <summary>IMMDevice (mmdeviceapi.h), IID D666063F-1587-4E43-81F1-B948E807363F.</summary>
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDevice
    {
        /// <summary>pActivationParams is a PROPVARIANT* (pass IntPtr.Zero).</summary>
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        /// <summary>stgmAccess: STGM_READ = 0.</summary>
        [PreserveSig] int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        /// <summary>The marshaller frees the CoTaskMem string.</summary>
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out DeviceState pdwState);
    }

    /// <summary>IMMDeviceCollection (mmdeviceapi.h), IID 0BD7A1BE-7A1A-44DB-8397-CC5392387B5E.</summary>
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int pcDevices);
        [PreserveSig] int Item(int nDevice, out IMMDevice ppDevice);
    }

    /// <summary>IMMEndpoint (mmdeviceapi.h), IID 1BE09788-6894-4089-8586-9A2A6C265AC5. QueryInterface it from an IMMDevice (cast).</summary>
    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMEndpoint
    {
        [PreserveSig] int GetDataFlow(out EDataFlow pDataFlow);
    }

    /// <summary>
    /// IMMNotificationClient (mmdeviceapi.h), IID 7991EEC9-7E89-4D85-8390-6C703CEC60C0. Implemented by us; called on service threads.
    /// The PROPERTYKEY of OnPropertyValueChanged is passed by value (const PROPERTYKEY key), as in the header.
    /// </summary>
    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, DeviceState dwNewState);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId);
        [PreserveSig] int OnDefaultDeviceChanged(EDataFlow flow, ERole role, [MarshalAs(UnmanagedType.LPWStr)] string pwstrDefaultDeviceId);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string pwstrDeviceId, PropertyKey key);
    }

    // ---------------------------------------------------------------- propsys.h

    /// <summary>IPropertyStore (propsys.h), IID 886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99. Endpoint stores are opened read-only (STGM_READ).</summary>
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int cProps);
        [PreserveSig] int GetAt(int iProp, out PropertyKey pkey);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant propvar);
        [PreserveSig] int Commit();
    }

    // ---------------------------------------------------------------- endpointvolume.h

    /// <summary>
    /// IAudioEndpointVolumeCallback (endpointvolume.h), IID 657804FA-D6AD-4496-8A60-352752AF4F89. pNotify points to
    /// AUDIO_VOLUME_NOTIFICATION_DATA { GUID guidEventContext; BOOL bMuted; float fMasterVolume; UINT nChannels; float afChannelVolumes[]; }
    /// (offsets 0, 16, 20, 24, 28) - read it with CoreAudio.ReadVolumeNotification inside the callback; the memory is not yours afterwards.
    /// </summary>
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr pNotify);
    }

    /// <summary>IAudioEndpointVolume (endpointvolume.h), IID 5CDF2C82-841E-4546-9722-0CF74078229A. Activate it from an IMMDevice.</summary>
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback pNotify);
        [PreserveSig] int GetChannelCount(out int pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(int nChannel, float fLevelDB, ref Guid pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(int nChannel, float fLevel, ref Guid pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(int nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(int nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        [PreserveSig] int GetVolumeStepInfo(out int pnStep, out int pnStepCount);
        [PreserveSig] int VolumeStepUp(ref Guid pguidEventContext);
        [PreserveSig] int VolumeStepDown(ref Guid pguidEventContext);
        /// <summary>ENDPOINT_HARDWARE_SUPPORT_VOLUME 1, _MUTE 2, _METER 4.</summary>
        [PreserveSig] int QueryHardwareSupport(out int pdwHardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float pflVolumeMindB, out float pflVolumeMaxdB, out float pflVolumeIncrementdB);
    }

    /// <summary>IAudioMeterInformation (endpointvolume.h), IID C02216F6-8C67-4B5B-9D00-D008E73E0064. Activate from an IMMDevice, or cast an IAudioSessionControl.</summary>
    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioMeterInformation
    {
        /// <summary>Peak sample of the last device period, 0..1 (after the session / endpoint volume).</summary>
        [PreserveSig] int GetPeakValue(out float pfPeak);
        [PreserveSig] int GetMeteringChannelCount(out int pnChannelCount);
        [PreserveSig] int GetChannelsPeakValues(int u32ChannelCount, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] afPeakValues);
        [PreserveSig] int QueryHardwareSupport(out int pdwHardwareSupportMask);
    }

    // ---------------------------------------------------------------- audioclient.h

    /// <summary>ISimpleAudioVolume (audioclient.h), IID 87CE5498-68D6-44E5-9215-6DA47EF883D8. Cast an IAudioSessionControl to get it.</summary>
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid eventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    // ---------------------------------------------------------------- audiopolicy.h

    /// <summary>
    /// IAudioSessionEvents (audiopolicy.h), IID 24918ACC-64B3-37C1-8CA9-74A66E9957A8. Implemented by us. LPCGUID arguments are
    /// IntPtr (CoreAudio.ReadGuid). Do not release or unregister the session inside these callbacks (MSDN).
    /// </summary>
    [ComImport, Guid("24918ACC-64B3-37C1-8CA9-74A66E9957A8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionEvents
    {
        [PreserveSig] int OnDisplayNameChanged([MarshalAs(UnmanagedType.LPWStr)] string newDisplayName, IntPtr eventContext);
        [PreserveSig] int OnIconPathChanged([MarshalAs(UnmanagedType.LPWStr)] string newIconPath, IntPtr eventContext);
        [PreserveSig] int OnSimpleVolumeChanged(float newVolume, [MarshalAs(UnmanagedType.Bool)] bool newMute, IntPtr eventContext);
        [PreserveSig] int OnChannelVolumeChanged(int channelCount, IntPtr newChannelVolumeArray, int changedChannel, IntPtr eventContext);
        [PreserveSig] int OnGroupingParamChanged(IntPtr newGroupingParam, IntPtr eventContext);
        [PreserveSig] int OnStateChanged(AudioSessionState newState);
        [PreserveSig] int OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason);
    }

    /// <summary>IAudioSessionControl (audiopolicy.h), IID F4B1A599-7266-4319-A8CA-E70ACB11E8CD.</summary>
    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid overrideValue, IntPtr eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);
    }

    /// <summary>
    /// IAudioSessionControl2 (audiopolicy.h), IID BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D: IAudioSessionControl methods first, then its own.
    /// IsSystemSoundsSession returns S_OK (0) for the system sounds session and S_FALSE (1) otherwise.
    /// </summary>
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionControl2
    {
        // IAudioSessionControl
        [PreserveSig] int GetState(out AudioSessionState pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr eventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid overrideValue, IntPtr eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IAudioSessionEvents newNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IAudioSessionEvents newNotifications);
        // IAudioSessionControl2
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out int pRetVal);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    /// <summary>IAudioSessionNotification (audiopolicy.h), IID 641DD20B-4D41-49CC-ABA3-174B9477BB08. Implemented by us.</summary>
    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(IAudioSessionControl newSession);
    }

    /// <summary>IAudioSessionEnumerator (audiopolicy.h), IID E2F5BB11-0570-40CA-ACDD-3AA01277DEE8.</summary>
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int sessionCount);
        [PreserveSig] int GetSession(int sessionCount, out IAudioSessionControl session);
    }

    /// <summary>IAudioSessionManager (audiopolicy.h), IID BFA971F1-4D5E-40BB-935E-967039BFBEE4. LPCGUID AudioSessionGuid may be IntPtr.Zero.</summary>
    [ComImport, Guid("BFA971F1-4D5E-40BB-935E-967039BFBEE4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionManager
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IAudioSessionControl sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out ISimpleAudioVolume audioVolume);
    }

    /// <summary>
    /// IAudioSessionManager2 (audiopolicy.h), IID 77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F: IAudioSessionManager methods first.
    /// MSDN: call GetSessionEnumerator once before RegisterSessionNotification, and use the MTA, or no OnSessionCreated arrives.
    /// Duck notifications take IAudioVolumeDuckNotification (not declared here: passed as IntPtr, unused).
    /// </summary>
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionManager2
    {
        // IAudioSessionManager
        [PreserveSig] int GetAudioSessionControl(IntPtr audioSessionGuid, int streamFlags, out IAudioSessionControl sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr audioSessionGuid, int streamFlags, out ISimpleAudioVolume audioVolume);
        // IAudioSessionManager2
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
        [PreserveSig] int RegisterSessionNotification(IAudioSessionNotification sessionNotification);
        [PreserveSig] int UnregisterSessionNotification(IAudioSessionNotification sessionNotification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionID, IntPtr duckNotification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr duckNotification);
    }

    // ---------------------------------------------------------------- IPolicyConfig (undocumented)

    /// <summary>
    /// CoClass PolicyConfigClient, CLSID 870AF99C-171D-4F9E-AF0D-E63DF40C2BC9 (undocumented). Same CLSID in EarTrumpet
    /// (EarTrumpet/Interop/MMDeviceAPI/PolicyConfigClient.cs) and SoundSwitch (SoundSwitch.Audio.Manager/Interop/Interface/ComGuid.cs,
    /// POLICY_CONFIG_CLIENT_IID).
    /// </summary>
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    public class PolicyConfigClientComObject { }

    /// <summary>
    /// IPolicyConfig, IID F8679F50-850A-41CF-9C72-430F290290C8 (undocumented; the interface the Windows Sound control panel uses).
    /// This IID and this vtable are used unchanged for Windows 7 through Windows 11 by:
    ///   - EarTrumpet, EarTrumpet/Interop/MMDeviceAPI/IPolicyConfig.cs ("Win7-Win8, W10_RS1-Present"; 8 unused slots, then
    ///     GetPropertyValue, SetPropertyValue, SetDefaultEndpoint, SetEndpointVisibility);
    ///   - SoundSwitch, SoundSwitch.Audio.Manager/Interop/Interface/Policy/IPolicyConfig.cs (POLICY_CONFIG_IID, same 12 methods named);
    ///   - AudioDeviceCmdlets (frgnca) via its CoreAudioApi PolicyConfigClient.
    /// Only SetDefaultEndpoint is used by Perifericious; the first eight slots are declared as placeholders so the vtable offset is right
    /// (SetDefaultEndpoint is slot 10 after IUnknown). Windows 10 TH1/TH2 (1507/1511) used other IIDs; the cast then fails with
    /// InvalidCastException and the caller reports "not supported".
    /// </summary>
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();          // (LPCWSTR, WAVEFORMATEX**)        placeholder
        [PreserveSig] int GetDeviceFormat();       // (LPCWSTR, BOOL, WAVEFORMATEX**)  placeholder
        [PreserveSig] int ResetDeviceFormat();     // (LPCWSTR)                        placeholder
        [PreserveSig] int SetDeviceFormat();       // (LPCWSTR, WAVEFORMATEX*, WAVEFORMATEX*) placeholder
        [PreserveSig] int GetProcessingPeriod();   // placeholder
        [PreserveSig] int SetProcessingPeriod();   // placeholder
        [PreserveSig] int GetShareMode();          // placeholder
        [PreserveSig] int SetShareMode();          // placeholder
        [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool fxStore, ref PropertyKey key, out PropVariant pv);
        [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool fxStore, ref PropertyKey key, ref PropVariant pv);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, ERole role);
        [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceId, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Helpers shared by every Core Audio user. Call them on an MTA thread (MtaWorker).</summary>
    public static class CoreAudio
    {
        public const int S_OK = 0, S_FALSE = 1;
        public const int CLSCTX_ALL = 0x17;   // CLSCTX_INPROC_SERVER | INPROC_HANDLER | LOCAL_SERVER | REMOTE_SERVER
        public const int STGM_READ = 0;
        public const int E_NOTFOUND = unchecked((int)0x80070490);              // HRESULT_FROM_WIN32(ERROR_NOT_FOUND)
        public const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        public const int AUDCLNT_E_SERVICE_NOT_RUNNING = unchecked((int)0x88890010);
        public const int RPC_E_DISCONNECTED = unchecked((int)0x80010108);

        public static readonly Guid IID_IAudioEndpointVolume = typeof(IAudioEndpointVolume).GUID;
        public static readonly Guid IID_IAudioMeterInformation = typeof(IAudioMeterInformation).GUID;
        public static readonly Guid IID_IAudioSessionManager2 = typeof(IAudioSessionManager2).GUID;

        [DllImport("ole32.dll")]
        internal static extern int PropVariantClear(ref PropVariant pvar);

        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, int cchOutBuf, IntPtr ppvReserved);

        /// <summary>A new MMDeviceEnumerator. Release it with Release.</summary>
        public static IMMDeviceEnumerator CreateEnumerator()
        {
            try { return (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject(); }
            catch (COMException e) { throw new DeviceException("Windows audio is not available (" + Hex(e.ErrorCode) + ")."); }
        }

        /// <summary>IMMDevice.Activate for interface T (IAudioEndpointVolume, IAudioMeterInformation, IAudioSessionManager2 ...).</summary>
        public static T Activate<T>(IMMDevice device) where T : class
        {
            Guid iid = typeof(T).GUID;
            object o;
            Check(device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o), "Activate " + typeof(T).Name);
            var t = o as T;
            if (t == null) { Release(o); throw new DeviceException("Windows audio returned an unexpected object."); }
            return t;
        }

        /// <summary>Endpoint id, or null when it cannot be read.</summary>
        public static string GetId(IMMDevice device)
        {
            string id;
            return device.GetId(out id) == S_OK ? id : null;
        }

        /// <summary>Reads string properties of a device in one property-store open. Missing values are null.</summary>
        public static string[] GetStrings(IMMDevice device, params PropertyKey[] keys)
        {
            var result = new string[keys.Length];
            IPropertyStore store;
            if (device.OpenPropertyStore(STGM_READ, out store) != S_OK || store == null) return result;
            try
            {
                for (int i = 0; i < keys.Length; i++) result[i] = GetString(store, keys[i]);
            }
            finally { Release(store); }
            return result;
        }

        /// <summary>One string property (VT_LPWSTR or first of a string list); null when missing.</summary>
        public static string GetString(IPropertyStore store, PropertyKey key)
        {
            PropVariant pv;
            if (store.GetValue(ref key, out pv) != S_OK) return null;
            try { return pv.AsString(); } finally { pv.Clear(); }
        }

        /// <summary>One VT_UI4 / VT_I4 / VT_BOOL property; null when missing.</summary>
        public static int? GetInt(IPropertyStore store, PropertyKey key)
        {
            PropVariant pv;
            if (store.GetValue(ref key, out pv) != S_OK) return null;
            try { return pv.AsInt(); } finally { pv.Clear(); }
        }

        /// <summary>One VT_CLSID property; null when missing.</summary>
        public static Guid? GetGuid(IPropertyStore store, PropertyKey key)
        {
            PropVariant pv;
            if (store.GetValue(ref key, out pv) != S_OK) return null;
            try { return pv.AsGuid(); } finally { pv.Clear(); }
        }

        /// <summary>Releases one acquisition of an RCW (Marshal.ReleaseComObject). Null and non-COM objects are ignored. Never throws.</summary>
        public static void Release(object o)
        {
            if (o == null || !Marshal.IsComObject(o)) return;
            try { Marshal.ReleaseComObject(o); } catch (Exception) { }
        }

        /// <summary>Reads a GUID behind an LPCGUID; Guid.Empty for null.</summary>
        public static Guid ReadGuid(IntPtr p)
        {
            return p == IntPtr.Zero ? Guid.Empty : (Guid)Marshal.PtrToStructure(p, typeof(Guid));
        }

        /// <summary>Reads AUDIO_VOLUME_NOTIFICATION_DATA (endpointvolume.h): context, mute and master scalar.</summary>
        public static void ReadVolumeNotification(IntPtr p, out Guid context, out bool muted, out float master)
        {
            context = ReadGuid(p);
            muted = Marshal.ReadInt32(p, 16) != 0;
            master = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(p, 20)), 0);
        }

        /// <summary>
        /// Resolves "@%SystemRoot%\System32\AudioSrv.Dll,-202" style indirect strings (SHLoadIndirectString) and expands
        /// environment variables. Returns the input when it is not indirect, null for null/empty.
        /// </summary>
        public static string ResolveIndirect(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            if (s[0] != '@') return s;
            var sb = new StringBuilder(512);
            if (SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == S_OK && sb.Length > 0) return sb.ToString();
            return null;
        }

        /// <summary>
        /// An icon reference as "file" or "file,index" (index negative = resource id), with '@' removed and environment variables
        /// expanded, ready for ExtractIconEx-style loaders. Null for null/empty.
        /// </summary>
        public static string NormalizeIconPath(string s)
        {
            if (string.IsNullOrEmpty(s)) return null;
            s = s.Trim();
            if (s.StartsWith("@")) s = s.Substring(1);
            s = Environment.ExpandEnvironmentVariables(s);
            return s.Length == 0 ? null : s;
        }

        /// <summary>Throws DeviceException (short user text) for a failed HRESULT. S_FALSE counts as success.</summary>
        public static void Check(int hr, string what)
        {
            if (hr >= 0) return;
            throw Error(hr, what);
        }

        /// <summary>The DeviceException for a failed HRESULT.</summary>
        public static DeviceException Error(int hr, string what)
        {
            if (hr == E_NOTFOUND || hr == AUDCLNT_E_DEVICE_INVALIDATED || hr == RPC_E_DISCONNECTED)
                return new DeviceException("That audio device is no longer available.");
            if (hr == AUDCLNT_E_SERVICE_NOT_RUNNING) return new DeviceException("The Windows audio service is not running.");
            return new DeviceException("Windows audio refused the change (" + what + ", " + Hex(hr) + ").");
        }

        public static string Hex(int hr) { return "0x" + hr.ToString("X8"); }
    }

    /// <summary>
    /// A serial worker thread in the multithreaded apartment for Core Audio. Work runs in order. Invoke blocks the caller
    /// (with a timeout) and rethrows the work's exception; Post does not wait. Called from the worker itself, Invoke runs inline,
    /// so event handlers raised on the worker may call back into their owner. Dispose runs the queued work, then ends the thread.
    /// The thread is a background thread and sleeps on a monitor while idle (no polling).
    /// </summary>
    public sealed class MtaWorker : IDisposable
    {
        readonly Thread thread;
        readonly Queue<Action> queue = new Queue<Action>();
        readonly object gate = new object();
        bool stopping;

        /// <summary>Default Invoke timeout.</summary>
        public int TimeoutMs = 5000;

        /// <summary>Called with any exception thrown by Posted work (Invoke rethrows instead). Runs on the worker.</summary>
        public Action<Exception> PostError;

        public MtaWorker(string name)
        {
            thread = new Thread(Loop, 256 * 1024);
            thread.SetApartmentState(ApartmentState.MTA);
            thread.IsBackground = true;
            thread.Name = name;
            thread.Start();
        }

        public bool IsCurrentThread { get { return Thread.CurrentThread == thread; } }
        public bool IsStopping { get { lock (gate) return stopping; } }

        /// <summary>Queues work; returns false (and drops it) once Dispose has started.</summary>
        public bool Post(Action work)
        {
            lock (gate)
            {
                if (stopping) return false;
                queue.Enqueue(work);
                Monitor.Pulse(gate);
                return true;
            }
        }

        /// <summary>Runs work on the worker and waits for it.</summary>
        public void Invoke(Action work) { Invoke<object>(() => { work(); return null; }); }

        /// <summary>Runs work on the worker and returns its result; rethrows its exception. Throws DeviceException on timeout or after Dispose.</summary>
        public T Invoke<T>(Func<T> work)
        {
            if (IsCurrentThread) return work();
            var box = new InvokeBox<T>();
            if (!Post(() =>
            {
                try { box.Result = work(); } catch (Exception e) { box.Error = e; }
                lock (box) { box.Done = true; Monitor.Pulse(box); }
            })) throw new DeviceException("The audio mixer is closed.");
            lock (box)
            {
                int left = TimeoutMs;
                var start = Environment.TickCount;
                while (!box.Done)
                {
                    if (left <= 0) throw new DeviceException("Windows audio is not responding.");
                    Monitor.Wait(box, left);
                    left = TimeoutMs - unchecked(Environment.TickCount - start);
                }
            }
            if (box.Error != null)
            {
                if (box.Error is DeviceException) throw new DeviceException(box.Error.Message);
                throw new InvalidOperationException(box.Error.Message, box.Error);
            }
            return box.Result;
        }

        sealed class InvokeBox<T> { public T Result; public Exception Error; public bool Done; }

        void Loop()
        {
            while (true)
            {
                Action work;
                lock (gate)
                {
                    while (queue.Count == 0 && !stopping) Monitor.Wait(gate);
                    if (queue.Count == 0) return;
                    work = queue.Dequeue();
                }
                try { work(); }
                catch (Exception e) { var h = PostError; if (h != null) try { h(e); } catch (Exception) { } }
            }
        }

        /// <summary>Optional final work (run on the worker after everything queued), then stops and joins the thread.</summary>
        public void Dispose(Action finalWork)
        {
            lock (gate)
            {
                if (stopping) return;
                if (finalWork != null) queue.Enqueue(finalWork);
                stopping = true;
                Monitor.Pulse(gate);
            }
            if (!IsCurrentThread) thread.Join(5000);
        }

        public void Dispose() { Dispose(null); }
    }
}
