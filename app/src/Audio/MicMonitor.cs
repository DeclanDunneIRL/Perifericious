// MicMonitor.cs - "Hear mic through Windows": hear your own voice louder than the headset's hardware sidetone allows.
// (Not "Sidetone boost": that is the in-app feature in SidetoneBoost.cs, which runs only while Perifericious is open.)
//
// Approach (docs\Sidetone.md): Windows' own "Listen to this device" on the headset's microphone endpoint, played back
// through the SAME headset's output endpoint, at the microphone's capture level (+ "Microphone Boost" where the driver
// has one). It runs inside the Windows audio engine: no Perifericious process, thread or timer is needed while it is on,
// and it stays on (like the Sound control panel checkbox) until it is turned off.
//
// Sources:
//  - Listen keys {24DBB0FC-9311-4B3D-9CF0-18FF155639D4}: pid 1 = "Listen to this device" (VT_BOOL), pid 0 = "Playback
//    through this device" (VT_LPWSTR render endpoint id; missing/empty = default playback device). Names from pycaw's
//    known_keys (github.com/AndreMiras/pycaw examples/notification_client_example.py); same keys toggled through the
//    MMDevices registry in autohotkey.com/boards t=67974. On this PC our writes land in the same MMDevices store, encoded
//    exactly like the value the Sound control panel left on another headset (docs\Sidetone.md).
//  - IPolicyConfig (undocumented, used by the Sound control panel, SoundSwitch, AudioDeviceCmdlets, svcl):
//    CLSID 870AF99C-171D-4F9E-AF0D-E63DF40C2BC9, IID F8679F50-850A-41CF-9C72-430F290290C8, vtable from
//    docs.rs/com-policy-config and frgnca/AudioDeviceCmdlets SOURCE\IPolicyConfig.cs. SetPropertyValue goes through the
//    audio service, so it works without admin rights (verified unelevated: tests\micmonitor.cs --write-test).
//  - Core Audio (mmdeviceapi.h, endpointvolume.h, devicetopology.h, functiondiscoverykeys_devpkey.h, mmdeviceapi.h
//    PKEY_AudioEndpoint_FormFactor {1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E},0, devpkey.h PKEY_Device_ContainerId
//    {8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C},2).
//
// The Core Audio interfaces are private nested types so this file stands alone; they can move to a shared CoreAudio.cs.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace Perifericious
{
    /// <summary>One headset: its microphone (capture) and output (render) endpoints, paired by Windows container id.</summary>
    public sealed class HeadsetEndpoints
    {
        public string CaptureId, CaptureName;     // e.g. "Microphone (CORSAIR VOID WIRELESS v2 Gaming Headset)"
        public string RenderId, RenderName;       // e.g. "Headphones (CORSAIR VOID WIRELESS v2 Gaming Headset)"
        public string DeviceName;                 // adapter name shared by both, e.g. "CORSAIR VOID WIRELESS v2 Gaming Headset"
        public Guid ContainerId;
        public int RenderFormFactor;              // EndpointFormFactor: 3 = headphones, 5 = headset, 10 = unknown
        public override string ToString() { return DeviceName + " [" + CaptureName + " -> " + RenderName + "]"; }
    }

    /// <summary>A level control with its range. Percent is the Windows slider value (endpoint scalar x 100).</summary>
    public sealed class AudioLevel
    {
        public double Percent = double.NaN;       // NaN for boost (no scalar)
        public double Db, MinDb, MaxDb, StepDb;
        public string Name;                       // part name for boost ("Microphone Boost")
        public override string ToString()
        {
            return (double.IsNaN(Percent) ? "" : Math.Round(Percent, 1) + " % / ") + Math.Round(Db, 2) + " dB (" + MinDb + ".." + MaxDb + ", step " + Math.Round(StepDb, 3) + ")";
        }
    }

    /// <summary>What Windows has now, including a listen state left on from before Perifericious.</summary>
    public sealed class MicMonitorState
    {
        public bool Listening;
        public string TargetId;                   // null/empty = Windows default playback device
        public bool TargetIsHeadset;              // target is this headset's own output
        public AudioLevel MicLevel;               // capture endpoint level; null while the headset is not connected
        public bool MicMuted;
        public AudioLevel Boost;                  // null when the driver has no Microphone Boost
        /// <summary>True when Listen is on but plays somewhere else than the headset (or to the default device).</summary>
        public bool ListeningElsewhere { get { return Listening && !TargetIsHeadset; } }
        public override string ToString()
        {
            return "listen=" + Listening + " target=" + (string.IsNullOrEmpty(TargetId) ? "(default device)" : TargetId) + (TargetIsHeadset ? " [headset]" : "")
                + " mic=" + (MicLevel == null ? "(not connected)" : MicLevel.ToString()) + (MicMuted ? " MUTED" : "") + " boost=" + (Boost == null ? "none" : Boost.ToString());
        }
    }

    /// <summary>Raw values for an exact put-back (tests, and "Undo" in the UI).</summary>
    public sealed class MicMonitorSnapshot
    {
        internal bool HasListen, Listen;
        internal bool HasTarget; internal string Target;   // HasTarget false = key absent / VT_EMPTY
        internal float MicScalar; internal bool MicMute;
        internal float[] BoostDb;                            // per channel, null = no boost part
        public override string ToString()
        {
            return "listen=" + (HasListen ? Listen.ToString() : "(unset)") + " target=" + (HasTarget ? "\"" + Target + "\"" : "(unset)")
                + " micScalar=" + MicScalar.ToString("0.####") + " mute=" + MicMute + " boost=" + (BoostDb == null ? "none" : string.Join("/", BoostDb.Select(b => b.ToString("0.##"))));
        }
    }

    /// <summary>"Hear mic through Windows": Windows "Listen to this device", routed only to the same headset's output.</summary>
    public sealed class MicMonitor
    {
        public readonly HeadsetEndpoints Endpoints;
        MicMonitor(HeadsetEndpoints e) { Endpoints = e; }

        // ---- discovery -------------------------------------------------------------------------------------------

        /// <summary>Every connected headset with both a microphone and a headphone/headset output in the same container.
        /// Built-in PC endpoints (container {00000000-0000-0000-FFFF-FFFFFFFFFFFF}) and speaker-type outputs are never
        /// paired, so the monitor can never play the microphone into laptop speakers.
        /// <paramref name="includeInactive"/> also lists headsets that are unplugged / not connected right now (to show a
        /// Listen setting Windows still has stored for them); only active ones can be enabled.</summary>
        public static List<HeadsetEndpoints> FindHeadsets(bool includeInactive = false)
        {
            var res = new List<HeadsetEndpoints>();
            var en = CreateEnumerator();
            try
            {
                uint mask = includeInactive ? DEVICE_STATEMASK_ALL : DEVICE_STATE_ACTIVE;
                var caps = List(en, EDataFlow.Capture, mask);
                var rens = List(en, EDataFlow.Render, mask);
                foreach (var c in caps)
                {
                    if (c.Container == Guid.Empty || c.Container == ThisPcContainer) continue;
                    // the headset's own output: same container, headphone/headset-type form factor, prefer same adapter name
                    var r = rens.Where(x => x.Container == c.Container && RenderFormFactorOk(x.FormFactor))
                                .OrderBy(x => string.Equals(x.Adapter, c.Adapter, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                                .FirstOrDefault();
                    if (r == null) continue;
                    res.Add(new HeadsetEndpoints
                    {
                        CaptureId = c.Id, CaptureName = c.Name, RenderId = r.Id, RenderName = r.Name,
                        DeviceName = string.IsNullOrEmpty(c.Adapter) ? c.Name : c.Adapter, ContainerId = c.Container, RenderFormFactor = r.FormFactor
                    });
                }
            }
            finally { Rel(en); }
            return res;
        }

        /// <summary>The headset whose endpoint/adapter name contains <paramref name="nameHint"/> (e.g. the model pack's
        /// eq_device "CORSAIR VOID WIRELESS v2"), or null.</summary>
        public static MicMonitor Find(string nameHint)
        {
            if (string.IsNullOrEmpty(nameHint)) return null;
            var e = FindHeadsets().FirstOrDefault(h => Has(h.DeviceName, nameHint) || Has(h.CaptureName, nameHint) || Has(h.RenderName, nameHint));
            return e == null ? null : new MicMonitor(e);
        }

        public static MicMonitor For(HeadsetEndpoints e) { if (e == null) throw new ArgumentNullException("e"); return new MicMonitor(e); }

        /// <summary>True when both endpoints of this headset are present and active right now.</summary>
        public bool IsAvailable
        {
            get
            {
                try
                {
                    var en = CreateEnumerator();
                    try { return IsActive(en, Endpoints.CaptureId) && IsActive(en, Endpoints.RenderId); }
                    finally { Rel(en); }
                }
                catch { return false; }
            }
        }

        public static bool IsAvailableFor(string nameHint) { var m = Find(nameHint); return m != null && m.IsAvailable; }

        // ---- state -----------------------------------------------------------------------------------------------

        public MicMonitorState ReadState()
        {
            var s = new MicMonitorState();
            var en = CreateEnumerator();
            try
            {
                var cap = GetDevice(en, Endpoints.CaptureId);
                try
                {
                    object v = ReadProp(cap, PkListen);
                    s.Listening = v is bool && (bool)v;
                    s.TargetId = ReadProp(cap, PkListenTarget) as string;
                    s.TargetIsHeadset = string.Equals(s.TargetId, Endpoints.RenderId, StringComparison.OrdinalIgnoreCase);
                    uint st;
                    if (cap.GetState(out st) == 0 && st == DEVICE_STATE_ACTIVE)   // levels exist only while the headset is connected
                    {
                        var vol = Volume(cap);
                        try { s.MicLevel = ReadLevel(vol); bool m; Check(vol.GetMute(out m)); s.MicMuted = m; }
                        finally { Rel(vol); }
                        s.Boost = ReadBoost(cap);
                    }
                }
                finally { Rel(cap); }
            }
            finally { Rel(en); }
            return s;
        }

        // ---- listen on/off ---------------------------------------------------------------------------------------

        /// <summary>Turns Listen on: routes it to this headset's output (verified by read-back BEFORE
        /// listening starts), then enables it. Optional: microphone level in percent (0-100) and boost in dB (snapped to
        /// the driver's step); pass a negative percent / NaN boost to leave them as they are.
        /// Note: the microphone level is also what other people hear in calls.</summary>
        public void Enable(double micLevelPercent = -1, double boostDb = double.NaN)
        {
            if (!IsAvailable) throw new DeviceException("The headset's microphone or output is not available.");
            CheckSafeTarget();
            if (micLevelPercent >= 0) SetMicLevelPercent(micLevelPercent);
            if (!double.IsNaN(boostDb)) SetBoostDb(boostDb);
            var pc = CreatePolicyConfig();
            try
            {
                WriteString(pc, Endpoints.CaptureId, PkListenTarget, Endpoints.RenderId);
                var t = ReadPropById(Endpoints.CaptureId, PkListenTarget) as string;
                if (!string.Equals(t, Endpoints.RenderId, StringComparison.OrdinalIgnoreCase))
                    throw new DeviceException("Windows did not accept the headset as the listen output.");
                WriteBool(pc, Endpoints.CaptureId, PkListen, true);
            }
            finally { Rel(pc); }
            var v = ReadPropById(Endpoints.CaptureId, PkListen);
            if (!(v is bool) || !(bool)v) throw new DeviceException("Windows did not turn on listening to the microphone.");
        }

        /// <summary>Turns Listen off (also when Windows had it on from before). The playback target is left on the headset.</summary>
        public void Disable()
        {
            var pc = CreatePolicyConfig();
            try { WriteBool(pc, Endpoints.CaptureId, PkListen, false); }
            finally { Rel(pc); }
            var v = ReadPropById(Endpoints.CaptureId, PkListen);
            if (v is bool && (bool)v) throw new DeviceException("Windows did not turn off listening to the microphone.");
        }

        /// <summary>Tests only: writes the listen target alone (null = remove/VT_EMPTY) without touching listen on/off.</summary>
        internal void WriteListenTargetOnly(string id)
        {
            var pc = CreatePolicyConfig();
            try { if (id == null) WriteEmpty(pc, Endpoints.CaptureId, PkListenTarget); else WriteString(pc, Endpoints.CaptureId, PkListenTarget, id); }
            finally { Rel(pc); }
        }

        // ---- microphone level and boost --------------------------------------------------------------------------

        public AudioLevel ReadMicLevel()
        {
            return WithCapture(cap => { var vol = Volume(cap); try { return ReadLevel(vol); } finally { Rel(vol); } });
        }

        public void SetMicLevelPercent(double percent)
        {
            if (double.IsNaN(percent)) throw new ArgumentException("percent");
            float f = (float)(Math.Max(0, Math.Min(100, percent)) / 100.0);
            WithCapture(cap => { var vol = Volume(cap); try { var g = Guid.Empty; Check(vol.SetMasterVolumeLevelScalar(f, ref g)); } finally { Rel(vol); } return 0; });
        }

        public void SetMicLevelDb(double db)
        {
            WithCapture(cap =>
            {
                var vol = Volume(cap);
                try
                {
                    float mn, mx, st; Check(vol.GetVolumeRange(out mn, out mx, out st));
                    var g = Guid.Empty; Check(vol.SetMasterVolumeLevel((float)Math.Max(mn, Math.Min(mx, db)), ref g));
                }
                finally { Rel(vol); }
                return 0;
            });
        }

        public void SetMicMute(bool mute)
        {
            WithCapture(cap => { var vol = Volume(cap); try { var g = Guid.Empty; Check(vol.SetMute(mute, ref g)); } finally { Rel(vol); } return 0; });
        }

        /// <summary>The driver's "Microphone Boost" (Sound control panel > Levels), or null when the headset has none
        /// (most USB headsets: their only gain is the microphone level).</summary>
        public AudioLevel ReadBoost() { return WithCapture(cap => ReadBoost(cap)); }

        public void SetBoostDb(double db)
        {
            WithCapture(cap =>
            {
                var lv = FindBoostPart(cap);
                if (lv == null) throw new DeviceException("This headset has no Microphone Boost.");
                try
                {
                    float mn, mx, st; Check(lv.GetLevelRange(0, out mn, out mx, out st));
                    double v = Math.Max(mn, Math.Min(mx, db));
                    if (st > 0) v = mn + Math.Round((v - mn) / st) * st;
                    var g = Guid.Empty; Check(lv.SetLevelUniform((float)v, ref g));
                }
                finally { Rel(lv); }
                return 0;
            });
        }

        // ---- exact snapshot / restore (tests, undo) --------------------------------------------------------------

        public MicMonitorSnapshot Capture()
        {
            var s = new MicMonitorSnapshot();
            WithCapture(cap =>
            {
                object v = ReadProp(cap, PkListen); s.HasListen = v is bool; s.Listen = v is bool && (bool)v;
                var t = ReadProp(cap, PkListenTarget) as string; s.HasTarget = t != null; s.Target = t;
                var vol = Volume(cap);
                try { Check(vol.GetMasterVolumeLevelScalar(out s.MicScalar)); bool m; Check(vol.GetMute(out m)); s.MicMute = m; }
                finally { Rel(vol); }
                var lv = FindBoostPart(cap);
                if (lv != null)
                {
                    try
                    {
                        uint n; Check(lv.GetChannelCount(out n));
                        s.BoostDb = new float[n];
                        for (uint i = 0; i < n; i++) Check(lv.GetLevel(i, out s.BoostDb[i]));
                    }
                    finally { Rel(lv); }
                }
                return 0;
            });
            return s;
        }

        /// <summary>Puts every captured value back: listen off first, then target, levels, and listen last.</summary>
        public void Restore(MicMonitorSnapshot s)
        {
            if (s == null) throw new ArgumentNullException("s");
            var pc = CreatePolicyConfig();
            try
            {
                WriteBool(pc, Endpoints.CaptureId, PkListen, false);
                if (s.HasTarget) WriteString(pc, Endpoints.CaptureId, PkListenTarget, s.Target);
                else WriteEmpty(pc, Endpoints.CaptureId, PkListenTarget);
                WithCapture(cap =>
                {
                    var vol = Volume(cap);
                    try { var g = Guid.Empty; Check(vol.SetMasterVolumeLevelScalar(s.MicScalar, ref g)); Check(vol.SetMute(s.MicMute, ref g)); }
                    finally { Rel(vol); }
                    if (s.BoostDb != null)
                    {
                        var lv = FindBoostPart(cap);
                        if (lv != null)
                            try { var g = Guid.Empty; for (uint i = 0; i < s.BoostDb.Length; i++) Check(lv.SetLevel(i, s.BoostDb[i], ref g)); }
                            finally { Rel(lv); }
                    }
                    return 0;
                });
                if (s.HasListen && s.Listen) WriteBool(pc, Endpoints.CaptureId, PkListen, true);
                else if (!s.HasListen) WriteEmpty(pc, Endpoints.CaptureId, PkListen);
            }
            finally { Rel(pc); }
        }

        // ---- internals -------------------------------------------------------------------------------------------

        internal static readonly Guid ThisPcContainer = new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF");
        static readonly Guid FmtListen = new Guid("24DBB0FC-9311-4B3D-9CF0-18FF155639D4");
        static readonly PROPERTYKEY PkListenTarget = new PROPERTYKEY(FmtListen, 0);
        static readonly PROPERTYKEY PkListen = new PROPERTYKEY(FmtListen, 1);
        static readonly PROPERTYKEY PkFriendlyName = new PROPERTYKEY(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);
        static readonly PROPERTYKEY PkAdapterName = new PROPERTYKEY(new Guid("026E516E-B814-414B-83CD-856D6FEF4822"), 2);
        static readonly PROPERTYKEY PkContainerId = new PROPERTYKEY(new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"), 2);
        static readonly PROPERTYKEY PkFormFactor = new PROPERTYKEY(new Guid("1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E"), 0);

        // EndpointFormFactor: 0 network, 1 speakers, 2 line level, 3 headphones, 4 microphone, 5 headset, 6 handset,
        // 7 digital passthrough, 8 S/PDIF, 9 HDMI/DP, 10 unknown. Only personal outputs are allowed as a listen target.
        internal static bool RenderFormFactorOk(int ff) { return ff == 3 || ff == 5 || ff == 6 || ff == 10; }

        /// <summary>Defence in depth (For() accepts any endpoints): the listen target must be a headphone/headset output
        /// in the microphone's own container and never a built-in PC endpoint, so the mic is never played into speakers.</summary>
        void CheckSafeTarget()
        {
            var en = CreateEnumerator();
            try
            {
                var c = List(en, EDataFlow.Capture).FirstOrDefault(x => string.Equals(x.Id, Endpoints.CaptureId, StringComparison.OrdinalIgnoreCase));
                var r = List(en, EDataFlow.Render).FirstOrDefault(x => string.Equals(x.Id, Endpoints.RenderId, StringComparison.OrdinalIgnoreCase));
                if (c == null || r == null || c.Container != r.Container || r.Container == Guid.Empty || r.Container == ThisPcContainer || !RenderFormFactorOk(r.FormFactor))
                    throw new DeviceException("Hear mic through Windows only plays the microphone into the same headset.");
            }
            finally { Rel(en); }
        }

        static bool Has(string s, string part) { return s != null && s.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        internal sealed class Ep { public string Id, Name, Adapter; public Guid Container; public int FormFactor = -1; }

        internal static List<Ep> List(IMMDeviceEnumerator en, EDataFlow flow) { return List(en, flow, DEVICE_STATE_ACTIVE); }

        internal static List<Ep> List(IMMDeviceEnumerator en, EDataFlow flow, uint stateMask)
        {
            var list = new List<Ep>();
            IMMDeviceCollection col;
            Check(en.EnumAudioEndpoints(flow, stateMask, out col));
            try
            {
                uint n; Check(col.GetCount(out n));
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d; if (col.Item(i, out d) != 0 || d == null) continue;
                    try
                    {
                        var e = new Ep();
                        Check(d.GetId(out e.Id));
                        e.Name = ReadProp(d, PkFriendlyName) as string;
                        e.Adapter = ReadProp(d, PkAdapterName) as string;
                        var c = ReadProp(d, PkContainerId); if (c is Guid) e.Container = (Guid)c;
                        var f = ReadProp(d, PkFormFactor); if (f is uint) e.FormFactor = (int)(uint)f; else if (f is int) e.FormFactor = (int)f;
                        list.Add(e);
                    }
                    catch { }
                    finally { Rel(d); }
                }
            }
            finally { Rel(col); }
            return list;
        }

        static bool IsActive(IMMDeviceEnumerator en, string id)
        {
            IMMDevice d;
            if (en.GetDevice(id, out d) != 0 || d == null) return false;
            try { uint st; return d.GetState(out st) == 0 && st == DEVICE_STATE_ACTIVE; }
            finally { Rel(d); }
        }

        T WithCapture<T>(Func<IMMDevice, T> f)
        {
            var en = CreateEnumerator();
            try
            {
                var cap = GetDevice(en, Endpoints.CaptureId);
                try { return f(cap); } finally { Rel(cap); }
            }
            finally { Rel(en); }
        }

        internal static IMMDevice GetDevice(IMMDeviceEnumerator en, string id)
        {
            IMMDevice d;
            if (en.GetDevice(id, out d) != 0 || d == null) throw new DeviceException("The headset's audio device is not available.");
            return d;
        }

        static object ReadPropById(string id, PROPERTYKEY k)
        {
            var en = CreateEnumerator();
            try { var d = GetDevice(en, id); try { return ReadProp(d, k); } finally { Rel(d); } }
            finally { Rel(en); }
        }

        /// <summary>Reads one endpoint property: string, bool, uint, int or Guid; null when absent or another type.</summary>
        static object ReadProp(IMMDevice d, PROPERTYKEY k)
        {
            IPropertyStore ps;
            if (d.OpenPropertyStore(STGM_READ, out ps) != 0 || ps == null) return null;
            try
            {
                var pv = new PROPVARIANT();
                if (ps.GetValue(ref k, out pv) != 0) return null;
                try
                {
                    switch (pv.vt)
                    {
                        case VT_LPWSTR: return pv.p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(pv.p);
                        case VT_BOOL: return pv.i2 != 0;
                        case VT_UI4: return (uint)pv.i4;
                        case VT_I4: return pv.i4;
                        case VT_CLSID: return pv.p == IntPtr.Zero ? (object)null : (Guid)Marshal.PtrToStructure(pv.p, typeof(Guid));
                        default: return null;
                    }
                }
                finally { PropVariantClear(ref pv); }
            }
            finally { Rel(ps); }
        }

        static void WriteBool(IPolicyConfig pc, string id, PROPERTYKEY k, bool v)
        {
            var pv = new PROPVARIANT { vt = VT_BOOL, i2 = (short)(v ? -1 : 0) };
            CheckWrite(pc.SetPropertyValue(id, 0, ref k, ref pv));
        }

        static void WriteString(IPolicyConfig pc, string id, PROPERTYKEY k, string v)
        {
            var pv = new PROPVARIANT { vt = VT_LPWSTR, p = Marshal.StringToCoTaskMemUni(v ?? "") };
            try { CheckWrite(pc.SetPropertyValue(id, 0, ref k, ref pv)); }
            finally { Marshal.FreeCoTaskMem(pv.p); }
        }

        static void WriteEmpty(IPolicyConfig pc, string id, PROPERTYKEY k)
        {
            var pv = new PROPVARIANT { vt = VT_EMPTY };
            CheckWrite(pc.SetPropertyValue(id, 0, ref k, ref pv));
        }

        static void CheckWrite(int hr)
        {
            if (hr == unchecked((int)0x80070005)) throw new DeviceException("Windows refused the audio setting (access denied).");
            if (hr != 0) throw new DeviceException("Windows refused the audio setting (0x" + hr.ToString("X8") + ").");
        }

        static IAudioEndpointVolume Volume(IMMDevice d)
        {
            var iid = typeof(IAudioEndpointVolume).GUID; object o;
            Check(d.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o));
            return (IAudioEndpointVolume)o;
        }

        static AudioLevel ReadLevel(IAudioEndpointVolume vol)
        {
            var l = new AudioLevel(); float sc, db, mn, mx, st;
            Check(vol.GetMasterVolumeLevelScalar(out sc)); Check(vol.GetMasterVolumeLevel(out db)); Check(vol.GetVolumeRange(out mn, out mx, out st));
            l.Percent = Math.Round(sc * 100.0, 2); l.Db = db; l.MinDb = mn; l.MaxDb = mx; l.StepDb = st; l.Name = "Microphone level";
            return l;
        }

        static AudioLevel ReadBoost(IMMDevice cap)
        {
            string name;
            var lv = FindBoostPart(cap, out name);
            if (lv == null) return null;
            try
            {
                var l = new AudioLevel { Name = name }; float mn, mx, st, v;
                Check(lv.GetLevelRange(0, out mn, out mx, out st)); Check(lv.GetLevel(0, out v));
                l.Db = v; l.MinDb = mn; l.MaxDb = mx; l.StepDb = st;
                return l;
            }
            finally { Rel(lv); }
        }

        static IAudioVolumeLevel FindBoostPart(IMMDevice cap) { string n; return FindBoostPart(cap, out n); }

        /// <summary>Walks the capture path from the adapter connector the endpoint is attached to (the mic jack/pin) in
        /// data-flow direction (EnumPartsOutgoing; render paths would use EnumPartsIncoming) to the first volume-level
        /// part whose name contains "Boost" (how the Sound control panel's Levels tab labels it). Realtek example on this
        /// PC: "Microphone Array" pin -> "Microphone" (volume) -> "Mute" -> "Microphone Boost" (volume) -> ADC.</summary>
        static IAudioVolumeLevel FindBoostPart(IMMDevice cap, out string name)
        {
            name = null;
            var parts = ListLevelParts(cap);
            IAudioVolumeLevel found = null;
            foreach (var p in parts)
            {
                if (found == null && Has(p.Key, "boost")) { found = p.Value; name = p.Key; }
                else Rel(p.Value);
            }
            return found;
        }

        /// <summary>Every IAudioVolumeLevel part on the capture path (name, control). Caller releases. Public for tests.</summary>
        internal static List<KeyValuePair<string, IAudioVolumeLevel>> ListLevelParts(IMMDevice cap)
        {
            var res = new List<KeyValuePair<string, IAudioVolumeLevel>>();
            object o; var iid = typeof(IDeviceTopology).GUID;
            if (cap.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o) != 0 || o == null) return res;
            var topo = (IDeviceTopology)o;
            IConnector epConn = null, devConn = null;
            try
            {
                if (topo.GetConnector(0, out epConn) != 0 || epConn == null) return res;
                if (epConn.GetConnectedTo(out devConn) != 0 || devConn == null) return res;
                var start = devConn as IPart;
                if (start == null) return res;
                var seen = new HashSet<string>();
                var queue = new Queue<IPart>(); queue.Enqueue(start);
                int guard = 0;
                while (queue.Count > 0 && guard++ < 64)
                {
                    var part = queue.Dequeue();
                    string gid = null; part.GetGlobalId(out gid);
                    if (gid != null && !seen.Add(gid)) { if (part != start) Rel(part); continue; }
                    int type; part.GetPartType(out type);
                    if (type == 1)   // subunit
                    {
                        object ctl; var lid = typeof(IAudioVolumeLevel).GUID;
                        if (part.Activate(CLSCTX_ALL, ref lid, out ctl) == 0 && ctl != null)
                        {
                            string pn; part.GetName(out pn);
                            res.Add(new KeyValuePair<string, IAudioVolumeLevel>(pn ?? "", (IAudioVolumeLevel)ctl));
                        }
                    }
                    IPartsList inc;
                    if (part.EnumPartsOutgoing(out inc) == 0 && inc != null)
                    {
                        try
                        {
                            uint n; inc.GetCount(out n);
                            for (uint i = 0; i < n; i++) { IPart ip; if (inc.GetPart(i, out ip) == 0 && ip != null) queue.Enqueue(ip); }
                        }
                        finally { Rel(inc); }
                    }
                    if (part != start) Rel(part);
                }
                while (queue.Count > 0) Rel(queue.Dequeue());
            }
            finally { Rel(devConn); Rel(epConn); Rel(topo); }
            return res;
        }

        internal static IMMDeviceEnumerator CreateEnumerator()
        {
            try { return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))); }
            catch (Exception e) { throw new DeviceException("Windows audio is not available (" + e.Message + ")."); }
        }

        static IPolicyConfig CreatePolicyConfig()
        {
            try { return (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"))); }
            catch (Exception e) { throw new DeviceException("Windows audio settings are not available (" + e.Message + ")."); }
        }

        /// <summary>Failed HRESULT -> short DeviceException (same wording as CoreAudio.Error; this file builds on its own).</summary>
        static void Check(int hr)
        {
            if (hr >= 0) return;
            if (hr == unchecked((int)0x80070490) || hr == unchecked((int)0x88890004) || hr == unchecked((int)0x80010108))   // E_NOTFOUND, AUDCLNT_E_DEVICE_INVALIDATED, RPC_E_DISCONNECTED
                throw new DeviceException("That audio device is no longer available.");
            if (hr == unchecked((int)0x88890010)) throw new DeviceException("The Windows audio service is not running.");   // AUDCLNT_E_SERVICE_NOT_RUNNING
            if (hr == unchecked((int)0x80070005)) throw new DeviceException("Windows refused the audio setting (access denied).");
            throw new DeviceException("Windows audio refused the request (0x" + hr.ToString("X8") + ").");
        }
        internal static void Rel(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

        // ---- COM declarations (private; mmdeviceapi.h, endpointvolume.h, devicetopology.h, propsys.h) -----------

        const uint DEVICE_STATE_ACTIVE = 1, DEVICE_STATEMASK_ALL = 0xF, CLSCTX_ALL = 23, STGM_READ = 0;
        const ushort VT_EMPTY = 0, VT_I4 = 3, VT_BOOL = 11, VT_UI4 = 19, VT_LPWSTR = 31, VT_CLSID = 72;

        internal enum EDataFlow { Render = 0, Capture = 1, All = 2 }

        [StructLayout(LayoutKind.Sequential)]
        internal struct PROPERTYKEY { public Guid fmtid; public int pid; public PROPERTYKEY(Guid g, int p) { fmtid = g; pid = p; } }

        // 16 bytes on x86, 24 on x64 (the real PROPVARIANT sizes); only the first union member is used.
        [StructLayout(LayoutKind.Explicit)]
        internal struct PROPVARIANT
        {
            [FieldOffset(0)] public ushort vt;
            [FieldOffset(8)] public IntPtr p;
            [FieldOffset(8)] public int i4;
            [FieldOffset(8)] public short i2;
            [FieldOffset(8)] public long i8;
            [FieldOffset(16)] public IntPtr pad;
        }

        [DllImport("ole32.dll")] static extern int PropVariantClear(ref PROPVARIANT pv);

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(EDataFlow flow, uint stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow flow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore properties);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out uint state);
        }

        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPropertyStore
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetAt(uint index, out PROPERTYKEY key);
            [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetValue(ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int Commit();
        }

        [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPolicyConfig
        {
            [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr format);
            [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultFormat, out IntPtr format);
            [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id);
            [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr endpointFormat, IntPtr mixFormat);
            [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, int defaultPeriod, out long defPeriod, out long minPeriod);
            [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string id, ref long period);
            [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
            [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr mode);
            [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PROPERTYKEY key, out PROPVARIANT value);
            [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PROPERTYKEY key, ref PROPVARIANT value);
            [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
            [PreserveSig] int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string id, int visible);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid context);
            [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
            [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
            [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid context);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
            [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
            [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
            [PreserveSig] int VolumeStepUp(ref Guid context);
            [PreserveSig] int VolumeStepDown(ref Guid context);
            [PreserveSig] int QueryHardwareSupport(out uint mask);
            [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
        }

        [ComImport, Guid("2A07407E-6497-4A18-9787-32F79BD0D98F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IDeviceTopology
        {
            [PreserveSig] int GetConnectorCount(out uint count);
            [PreserveSig] int GetConnector(uint index, out IConnector connector);
            [PreserveSig] int GetSubunitCount(out uint count);
            [PreserveSig] int GetSubunit(uint index, out IntPtr subunit);
            [PreserveSig] int GetPartById(uint id, out IPart part);
            [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSignalPath(IPart from, IPart to, [MarshalAs(UnmanagedType.Bool)] bool rejectMixedPaths, out IPartsList parts);
        }

        [ComImport, Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IConnector
        {
            [PreserveSig] int GetConnectorType(out int type);
            [PreserveSig] int GetDataFlow(out int flow);
            [PreserveSig] int ConnectTo(IConnector to);
            [PreserveSig] int Disconnect();
            [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
            [PreserveSig] int GetConnectedTo(out IConnector to);
            [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string id);
        }

        [ComImport, Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPart
        {
            [PreserveSig] int GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int GetLocalId(out uint id);
            [PreserveSig] int GetGlobalId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetPartType(out int type);
            [PreserveSig] int GetSubType(out Guid subType);
            [PreserveSig] int GetControlInterfaceCount(out uint count);
            [PreserveSig] int GetControlInterface(uint index, out IntPtr control);
            [PreserveSig] int EnumPartsIncoming(out IPartsList parts);
            [PreserveSig] int EnumPartsOutgoing(out IPartsList parts);
            [PreserveSig] int GetTopologyObject(out IDeviceTopology topology);
            [PreserveSig] int Activate(uint clsCtx, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int RegisterControlChangeCallback(ref Guid iid, IntPtr notify);
            [PreserveSig] int UnregisterControlChangeCallback(IntPtr notify);
        }

        [ComImport, Guid("6DAA848C-5EB0-45CC-AEA5-998A2CDA1FFB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IPartsList
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int GetPart(uint index, out IPart part);
        }

        // IAudioVolumeLevel derives from IPerChannelDbLevel and adds nothing.
        [ComImport, Guid("7FB7B48F-531D-44A2-BCB3-5AD5A134B3DC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IAudioVolumeLevel
        {
            [PreserveSig] int GetChannelCount(out uint count);
            [PreserveSig] int GetLevelRange(uint channel, out float minDb, out float maxDb, out float stepDb);
            [PreserveSig] int GetLevel(uint channel, out float levelDb);
            [PreserveSig] int SetLevel(uint channel, float levelDb, ref Guid context);
            [PreserveSig] int SetLevelUniform(float levelDb, ref Guid context);
            [PreserveSig] int SetLevelAllChannels([MarshalAs(UnmanagedType.LPArray)] float[] levelsDb, uint count, ref Guid context);
        }
    }
}
