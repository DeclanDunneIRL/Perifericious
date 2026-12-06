// Audio\Mixer.cs - volume mixer: output endpoints and per-app sessions (C# 5, no UI types). Interop: Audio\CoreAudio.cs.
//
// Use
//   var mixer = new Mixer();                        // starts one MTA worker thread; cheap (~1 ms)
//   mixer.Changed += (s, e) => dispatcher.BeginInvoke(...);   // raised on the worker thread: marshal it yourself
//   List<AudioEndpointInfo> outs = mixer.GetEndpoints();
//   List<AudioSessionInfo> apps = mixer.GetSessions(outs[0].Id);  // starts watching that endpoint's sessions
//   mixer.SetSessionVolume(endpointId, app.Key, 40);
//   mixer.ReadPeaks(peaks);                         // poll ~20 Hz only while the mixer is on screen
//   mixer.Dispose();                                // unregisters every callback, releases every COM object, ends the thread
//
// Every public method may be called from any thread: it runs on the mixer's MTA worker and blocks until done (a few ms at most;
// DeviceException "Windows audio is not responding." after 5 s). Methods throw DeviceException (short user-facing text) for
// audio problems, e.g. "That audio device is no longer available.".
// Nothing runs while nobody calls: no timers, no polling. Peak meters are read only inside ReadPeaks.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Perifericious
{
    /// <summary>One active audio endpoint (snapshot).</summary>
    public sealed class AudioEndpointInfo
    {
        /// <summary>Endpoint id ("{0.0.0.00000000}.{guid}"); stable across reboots. Use it for every call.</summary>
        public string Id { get; internal set; }
        /// <summary>What Windows shows: "Headphones (CORSAIR VOID WIRELESS v2)".</summary>
        public string Name { get; internal set; }
        /// <summary>Endpoint description: "Headphones", "Speakers" (user-renamable).</summary>
        public string Description { get; internal set; }
        /// <summary>Adapter name: "CORSAIR VOID WIRELESS v2" (what Equalizer APO and IHostEq.AudioDeviceName use).</summary>
        public string DeviceName { get; internal set; }
        /// <summary>Icon reference "file,index" (see CoreAudio.NormalizeIconPath), or null.</summary>
        public string IconPath { get; internal set; }
        public EDataFlow Flow { get; internal set; }
        /// <summary>Default device for apps (console + multimedia roles; Windows sets both together).</summary>
        public bool IsDefault { get; internal set; }
        /// <summary>Default communications device.</summary>
        public bool IsDefaultCommunications { get; internal set; }
        /// <summary>Master volume 0-100 (rounded VolumeScalar).</summary>
        public int Volume { get; internal set; }
        /// <summary>Master volume 0..1 exactly as Windows reports it (use it to restore a value exactly).</summary>
        public float VolumeScalar { get; internal set; }
        public bool Muted { get; internal set; }
        public override string ToString() { return Name + (IsDefault ? " [default]" : "") + (IsDefaultCommunications ? " [comms]" : "") + " vol=" + Volume + (Muted ? " muted" : ""); }
    }

    /// <summary>One app in the mixer (snapshot): every session of the same executable on one endpoint, or the system sounds.</summary>
    public sealed class AudioSessionInfo
    {
        /// <summary>Group key, stable while the app runs: "system", "app:&lt;exe path lower-case&gt;" or "pid:&lt;n&gt;".</summary>
        public string Key { get; internal set; }
        public string EndpointId { get; internal set; }
        /// <summary>Executable name without ".exe" ("chrome"); "System sounds" for the system sounds group.</summary>
        public string ProcessName { get; internal set; }
        /// <summary>Friendly name: the session's display name, else the exe's FileDescription ("Google Chrome"), else ProcessName.</summary>
        public string DisplayName { get; internal set; }
        /// <summary>Icon reference "file" or "file,index": the session's icon, else the exe path. Null if unknown.</summary>
        public string IconPath { get; internal set; }
        /// <summary>Full exe path, or null (protected process / system sounds).</summary>
        public string ExePath { get; internal set; }
        public int[] ProcessIds { get; internal set; }
        /// <summary>Number of Windows audio sessions in the group.</summary>
        public int SessionCount { get; internal set; }
        public bool IsSystemSounds { get; internal set; }
        /// <summary>Active if any session of the group is playing a stream right now, else Inactive.</summary>
        public AudioSessionState State { get; internal set; }
        public bool IsActive { get { return State == AudioSessionState.Active; } }
        /// <summary>0-100 (rounded VolumeScalar). For a group: the first active session's volume (else the first session's).</summary>
        public int Volume { get; internal set; }
        public float VolumeScalar { get; internal set; }
        /// <summary>True when every session of the group is muted.</summary>
        public bool Muted { get; internal set; }
        public override string ToString()
        {
            return DisplayName + " (" + ProcessName + ", " + SessionCount + " session" + (SessionCount == 1 ? "" : "s") + ", " + State + ") vol=" + Volume + (Muted ? " muted" : "");
        }
    }

    public enum MixerChange
    {
        /// <summary>Endpoint added / removed / enabled / disabled / renamed, or the default changed. Call GetEndpoints again.</summary>
        Endpoints,
        /// <summary>Master volume or mute of EndpointId changed (VolumeScalar, Volume, Muted are set).</summary>
        EndpointVolume,
        /// <summary>An app appeared / went away / started or stopped playing / changed name on EndpointId. Call GetSessions again.</summary>
        Sessions,
        /// <summary>Volume or mute of the app SessionKey on EndpointId changed (VolumeScalar, Volume, Muted are set).</summary>
        SessionVolume
    }

    public sealed class MixerChangedEventArgs : EventArgs
    {
        public MixerChange Kind { get; internal set; }
        public string EndpointId { get; internal set; }
        public string SessionKey { get; internal set; }
        public float VolumeScalar { get; internal set; }
        public int Volume { get; internal set; }
        public bool Muted { get; internal set; }
        /// <summary>True when the change was made through this process (event context = Mixer.EventContext). The UI can skip echoing it.</summary>
        public bool FromThisApp { get; internal set; }
        public override string ToString() { return Kind + " " + EndpointId + (SessionKey != null ? " " + SessionKey : "") + (Kind == MixerChange.EndpointVolume || Kind == MixerChange.SessionVolume ? " vol=" + Volume + (Muted ? " muted" : "") + (FromThisApp ? " (us)" : "") : ""); }
    }

    /// <summary>Peak levels 0..1, filled by Mixer.ReadPeaks. Reuse one instance: the dictionaries are cleared and refilled, not reallocated.</summary>
    public sealed class MixerPeaks
    {
        /// <summary>Endpoint id -> peak, for every endpoint returned by the last GetEndpoints.</summary>
        public readonly Dictionary<string, float> Endpoints = new Dictionary<string, float>();
        /// <summary>Endpoint id -> (session key -> peak), for every endpoint whose sessions are watched (GetSessions).</summary>
        public readonly Dictionary<string, Dictionary<string, float>> Sessions = new Dictionary<string, Dictionary<string, float>>();

        public float Endpoint(string endpointId) { float v; return endpointId != null && Endpoints.TryGetValue(endpointId, out v) ? v : 0f; }
        public float Session(string endpointId, string key)
        {
            Dictionary<string, float> d; float v;
            return endpointId != null && key != null && Sessions.TryGetValue(endpointId, out d) && d.TryGetValue(key, out v) ? v : 0f;
        }
    }

    /// <summary>The volume mixer. See the file header and docs\Audio.md.</summary>
    public sealed class Mixer : IDisposable
    {
        /// <summary>Event context passed with every change this process makes; notifications carrying it have FromThisApp = true.</summary>
        public static readonly Guid EventContext = new Guid("5b8f1c2e-7d0a-4f43-9a51-0e7c3b6a9d21");

        /// <summary>Raised on the mixer's worker thread. Marshal to your UI thread; do not block in the handler.</summary>
        public event EventHandler<MixerChangedEventArgs> Changed;

        readonly MtaWorker worker;
        IMMDeviceEnumerator enumerator;
        EndpointNotifications notifications;
        readonly Dictionary<string, Endpoint> endpoints = new Dictionary<string, Endpoint>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, SessionSet> sets = new Dictionary<string, SessionSet>(StringComparer.OrdinalIgnoreCase);
        int endpointsPending;
        bool disposed;

        public Mixer()
        {
            worker = new MtaWorker("Perifericious audio");
            worker.PostError = e => Debug.WriteLine("Mixer: " + e.Message);
            try
            {
                worker.Invoke(() =>
                {
                    enumerator = CoreAudio.CreateEnumerator();
                    notifications = new EndpointNotifications(this);
                    CoreAudio.Check(enumerator.RegisterEndpointNotificationCallback(notifications), "watch devices");
                });
            }
            catch
            {
                worker.Dispose(Cleanup);
                throw;
            }
        }

        // ------------------------------------------------------------ endpoints

        /// <summary>Active output endpoints.</summary>
        public List<AudioEndpointInfo> GetEndpoints() { return GetEndpoints(EDataFlow.eRender); }

        /// <summary>Active endpoints of one direction (eRender = outputs, eCapture = microphones).</summary>
        public List<AudioEndpointInfo> GetEndpoints(EDataFlow flow)
        {
            if (flow == EDataFlow.eAll) throw new ArgumentOutOfRangeException("flow");
            return worker.Invoke(() =>
            {
                Alive();
                string defId = DefaultId(flow, ERole.eMultimedia);
                string commId = DefaultId(flow, ERole.eCommunications);
                var list = new List<AudioEndpointInfo>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                IMMDeviceCollection col;
                CoreAudio.Check(enumerator.EnumAudioEndpoints(flow, DeviceState.Active, out col), "list devices");
                try
                {
                    int n;
                    CoreAudio.Check(col.GetCount(out n), "list devices");
                    for (int i = 0; i < n; i++)
                    {
                        IMMDevice d;
                        if (col.Item(i, out d) != CoreAudio.S_OK || d == null) continue;
                        string id = CoreAudio.GetId(d);
                        Endpoint ep;
                        if (id == null) { CoreAudio.Release(d); continue; }
                        if (endpoints.TryGetValue(id, out ep)) CoreAudio.Release(d);
                        else
                        {
                            try { ep = OpenEndpoint(id, d, flow); }
                            catch (DeviceException) { continue; }   // OpenEndpoint released d
                        }
                        seen.Add(id);
                        try { list.Add(Describe(ep, defId, commId)); }
                        catch (DeviceException) { }
                    }
                }
                finally { CoreAudio.Release(col); }
                foreach (var gone in endpoints.Values.Where(e => e.Flow == flow && !seen.Contains(e.Id)).ToList()) CloseEndpoint(gone);
                return list;
            });
        }

        /// <summary>One endpoint by id (it need not have been listed before).</summary>
        public AudioEndpointInfo GetEndpoint(string endpointId)
        {
            return worker.Invoke(() =>
            {
                Alive();
                var ep = Need(endpointId);
                return Describe(ep, DefaultId(ep.Flow, ERole.eMultimedia), DefaultId(ep.Flow, ERole.eCommunications));
            });
        }

        /// <summary>Id of the default endpoint for a role, or null when there is none.</summary>
        public string GetDefaultEndpointId(EDataFlow flow, ERole role)
        {
            return worker.Invoke(() => { Alive(); return DefaultId(flow, role); });
        }

        /// <summary>Sets the master volume, 0-100. Never call it from a test with a value above the original.</summary>
        public void SetEndpointVolume(string endpointId, int volume)
        {
            if (volume < 0 || volume > 100) throw new ArgumentOutOfRangeException("volume");
            SetEndpointVolumeScalar(endpointId, volume / 100f);
        }

        /// <summary>Sets the master volume as a 0..1 scalar (exact restore of VolumeScalar).</summary>
        public void SetEndpointVolumeScalar(string endpointId, float scalar)
        {
            if (!(scalar >= 0f && scalar <= 1f)) throw new ArgumentOutOfRangeException("scalar");
            worker.Invoke(() =>
            {
                Alive();
                Guid ctx = EventContext;
                CoreAudio.Check(Need(endpointId).Volume.SetMasterVolumeLevelScalar(scalar, ref ctx), "set volume");
            });
        }

        public void SetEndpointMute(string endpointId, bool mute)
        {
            worker.Invoke(() =>
            {
                Alive();
                Guid ctx = EventContext;
                CoreAudio.Check(Need(endpointId).Volume.SetMute(mute, ref ctx), "mute");
            });
        }

        /// <summary>
        /// Makes the endpoint the default device through the undocumented IPolicyConfig (see CoreAudio.cs for the sources):
        /// console + multimedia roles, and the communications role too when includeCommunications is true.
        /// Throws DeviceException when Windows does not offer IPolicyConfig.
        /// </summary>
        public void SetDefaultEndpoint(string endpointId, bool includeCommunications)
        {
            SetDefaultEndpoint(endpointId, ERole.eConsole);
            SetDefaultEndpoint(endpointId, ERole.eMultimedia);
            if (includeCommunications) SetDefaultEndpoint(endpointId, ERole.eCommunications);
        }

        /// <summary>Makes the endpoint the default for one role (IPolicyConfig.SetDefaultEndpoint).</summary>
        public void SetDefaultEndpoint(string endpointId, ERole role)
        {
            if (string.IsNullOrEmpty(endpointId)) throw new ArgumentNullException("endpointId");
            worker.Invoke(() =>
            {
                Alive();
                object o = null;
                try
                {
                    try { o = new PolicyConfigClientComObject(); }
                    catch (COMException) { throw new DeviceException("Switching the default device is not supported on this version of Windows."); }
                    var pc = o as IPolicyConfig;
                    if (pc == null) throw new DeviceException("Switching the default device is not supported on this version of Windows.");
                    CoreAudio.Check(pc.SetDefaultEndpoint(endpointId, role), "set default device");
                }
                finally { CoreAudio.Release(o); }
            });
        }

        // ------------------------------------------------------------ sessions

        /// <summary>
        /// Apps playing (or able to play) on the endpoint, grouped by executable; system sounds are one entry, listed first,
        /// then by name. The first call starts watching that endpoint (Sessions / SessionVolume events) until StopSessions or Dispose.
        /// </summary>
        public List<AudioSessionInfo> GetSessions(string endpointId)
        {
            return worker.Invoke(() =>
            {
                Alive();
                var set = OpenSet(endpointId);
                var groups = new Dictionary<string, List<Member>>();
                var order = new List<string>();
                foreach (var m in set.Members.Values.ToList())
                {
                    AudioSessionState st;
                    if (m.Control.GetState(out st) != CoreAudio.S_OK) st = AudioSessionState.Inactive;
                    if (st == AudioSessionState.Expired) { RemoveMember(set, m); continue; }
                    m.State = st;
                    List<Member> g;
                    if (!groups.TryGetValue(m.GroupKey, out g)) { groups[m.GroupKey] = g = new List<Member>(); order.Add(m.GroupKey); }
                    g.Add(m);
                }
                var list = new List<AudioSessionInfo>();
                foreach (var key in order)
                {
                    var g = groups[key];
                    var first = g[0];
                    var lead = g.FirstOrDefault(m => m.State == AudioSessionState.Active) ?? first;
                    float vol; bool allMuted = true;
                    if (lead.Volume.GetMasterVolume(out vol) != CoreAudio.S_OK) vol = 0f;
                    foreach (var m in g) { bool mu; if (m.Volume.GetMute(out mu) != CoreAudio.S_OK || !mu) { allMuted = false; break; } }
                    list.Add(new AudioSessionInfo
                    {
                        Key = key, EndpointId = set.EndpointId, ProcessName = first.ProcessName, DisplayName = first.DisplayName,
                        IconPath = first.IconPath, ExePath = first.ExePath, IsSystemSounds = first.IsSystem,
                        ProcessIds = g.Select(m => m.Pid).Distinct().ToArray(), SessionCount = g.Count,
                        State = g.Any(m => m.State == AudioSessionState.Active) ? AudioSessionState.Active : AudioSessionState.Inactive,
                        VolumeScalar = vol, Volume = ToPercent(vol), Muted = allMuted
                    });
                }
                return list.OrderBy(s => s.IsSystemSounds ? 0 : 1).ThenBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToList();
            });
        }

        /// <summary>Stops watching the sessions of an endpoint and releases them.</summary>
        public void StopSessions(string endpointId)
        {
            worker.Invoke(() =>
            {
                SessionSet set;
                if (!disposed && endpointId != null && sets.TryGetValue(endpointId, out set)) CloseSet(set);
            });
        }

        /// <summary>Sets the volume (0-100) of every session of the app.</summary>
        public void SetSessionVolume(string endpointId, string key, int volume)
        {
            if (volume < 0 || volume > 100) throw new ArgumentOutOfRangeException("volume");
            SetSessionVolumeScalar(endpointId, key, volume / 100f);
        }

        /// <summary>Sets the volume (0..1 scalar) of every session of the app.</summary>
        public void SetSessionVolumeScalar(string endpointId, string key, float scalar)
        {
            if (!(scalar >= 0f && scalar <= 1f)) throw new ArgumentOutOfRangeException("scalar");
            worker.Invoke(() =>
            {
                Guid ctx = EventContext;
                foreach (var m in Group(endpointId, key)) CoreAudio.Check(m.Volume.SetMasterVolume(scalar, ref ctx), "set app volume");
            });
        }

        /// <summary>Mutes or unmutes every session of the app.</summary>
        public void SetSessionMute(string endpointId, string key, bool mute)
        {
            worker.Invoke(() =>
            {
                Guid ctx = EventContext;
                foreach (var m in Group(endpointId, key)) CoreAudio.Check(m.Volume.SetMute(mute, ref ctx), "mute app");
            });
        }

        // ------------------------------------------------------------ peaks

        /// <summary>
        /// Fills peaks (0..1) for every endpoint from the last GetEndpoints and every app on watched endpoints (max over its sessions).
        /// One hop to the worker and one GetPeakValue call per endpoint / session; no allocation once the dictionaries are warm.
        /// Call it only while a meter is visible (the UI polls at ~20 Hz). Values are after the app / endpoint volume.
        /// </summary>
        public void ReadPeaks(MixerPeaks into)
        {
            if (into == null) throw new ArgumentNullException("into");
            worker.Invoke(() =>
            {
                Alive();
                into.Endpoints.Clear();
                foreach (var ep in endpoints.Values)
                {
                    if (ep.Meter == null && !ep.MeterFailed)
                    {
                        try { ep.Meter = CoreAudio.Activate<IAudioMeterInformation>(ep.Device); }
                        catch (DeviceException) { ep.MeterFailed = true; }
                    }
                    float p;
                    if (ep.Meter != null && ep.Meter.GetPeakValue(out p) == CoreAudio.S_OK) into.Endpoints[ep.Id] = p;
                }
                foreach (var key in into.Sessions.Keys.Where(k => !sets.ContainsKey(k)).ToList()) into.Sessions.Remove(key);
                foreach (var set in sets.Values)
                {
                    Dictionary<string, float> d;
                    if (!into.Sessions.TryGetValue(set.EndpointId, out d)) into.Sessions[set.EndpointId] = d = new Dictionary<string, float>();
                    d.Clear();
                    foreach (var m in set.Members.Values)
                    {
                        float p, old;
                        if (m.Meter == null || m.Meter.GetPeakValue(out p) != CoreAudio.S_OK) p = 0f;
                        if (!d.TryGetValue(m.GroupKey, out old) || p > old) d[m.GroupKey] = p;
                    }
                }
                return true;
            });
        }

        // ------------------------------------------------------------ lifetime

        /// <summary>Unregisters every callback, releases every COM object and ends the worker thread. Safe to call twice.</summary>
        public void Dispose()
        {
            Changed = null;
            worker.Dispose(Cleanup);
        }

        void Cleanup()
        {
            if (disposed) return;
            disposed = true;
            foreach (var s in sets.Values.ToList()) CloseSet(s);
            foreach (var e in endpoints.Values.ToList()) CloseEndpoint(e);
            if (enumerator != null && notifications != null) enumerator.UnregisterEndpointNotificationCallback(notifications);
            CoreAudio.Release(enumerator);
            enumerator = null; notifications = null;
        }

        void Alive() { if (disposed) throw new DeviceException("The audio mixer is closed."); }

        // ------------------------------------------------------------ internals (worker thread only)

        sealed class Endpoint
        {
            public string Id;
            public EDataFlow Flow;
            public IMMDevice Device;
            public IAudioEndpointVolume Volume;
            public VolumeCallback Callback;
            public IAudioMeterInformation Meter;
            public bool MeterFailed;
        }

        sealed class SessionSet
        {
            public string EndpointId;
            public IAudioSessionManager2 Manager;
            public SessionNotifications Notifications;
            public readonly Dictionary<string, Member> Members = new Dictionary<string, Member>(StringComparer.Ordinal);
            public bool Closed;
        }

        sealed class Member
        {
            public string InstanceId;
            public IAudioSessionControl2 Control;   // the RCW; Volume and Meter are casts of it (no extra release)
            public ISimpleAudioVolume Volume;
            public IAudioMeterInformation Meter;
            public SessionEvents Events;
            public int Pid;
            public bool IsSystem;
            public string GroupKey, ProcessName, DisplayName, IconPath, ExePath;
            public AudioSessionState State;
            public bool Removed;
        }

        static int ToPercent(float s) { return Math.Max(0, Math.Min(100, (int)Math.Round(s * 100f))); }

        string DefaultId(EDataFlow flow, ERole role)
        {
            IMMDevice d;
            if (enumerator.GetDefaultAudioEndpoint(flow, role, out d) != CoreAudio.S_OK || d == null) return null;
            try { return CoreAudio.GetId(d); } finally { CoreAudio.Release(d); }
        }

        /// <summary>Takes ownership of d (released on failure).</summary>
        Endpoint OpenEndpoint(string id, IMMDevice d, EDataFlow flow)
        {
            var ep = new Endpoint { Id = id, Flow = flow, Device = d };
            try
            {
                ep.Volume = CoreAudio.Activate<IAudioEndpointVolume>(d);
                ep.Callback = new VolumeCallback(this, id);
                if (ep.Volume.RegisterControlChangeNotify(ep.Callback) != CoreAudio.S_OK) ep.Callback = null;
            }
            catch
            {
                CoreAudio.Release(ep.Volume);
                CoreAudio.Release(d);
                throw;
            }
            endpoints[id] = ep;
            return ep;
        }

        Endpoint Need(string id)
        {
            if (string.IsNullOrEmpty(id)) throw new ArgumentNullException("endpointId");
            Endpoint ep;
            if (endpoints.TryGetValue(id, out ep)) return ep;
            IMMDevice d;
            CoreAudio.Check(enumerator.GetDevice(id, out d), "open device");
            DeviceState state;
            if (d.GetState(out state) != CoreAudio.S_OK || state != DeviceState.Active)
            {
                CoreAudio.Release(d);
                throw new DeviceException("That audio device is not active.");
            }
            EDataFlow flow = EDataFlow.eRender;
            var mme = d as IMMEndpoint;
            if (mme != null) mme.GetDataFlow(out flow);
            return OpenEndpoint(id, d, flow);
        }

        AudioEndpointInfo Describe(Endpoint ep, string defId, string commId)
        {
            var s = CoreAudio.GetStrings(ep.Device, PKey.Device_FriendlyName, PKey.Device_DeviceDesc, PKey.DeviceInterface_FriendlyName, PKey.DeviceClass_IconPath);
            float vol; bool mute;
            CoreAudio.Check(ep.Volume.GetMasterVolumeLevelScalar(out vol), "read volume");
            CoreAudio.Check(ep.Volume.GetMute(out mute), "read mute");
            return new AudioEndpointInfo
            {
                Id = ep.Id, Name = s[0] ?? s[1] ?? ep.Id, Description = s[1], DeviceName = s[2], IconPath = CoreAudio.NormalizeIconPath(s[3]),
                Flow = ep.Flow, IsDefault = string.Equals(ep.Id, defId, StringComparison.OrdinalIgnoreCase),
                IsDefaultCommunications = string.Equals(ep.Id, commId, StringComparison.OrdinalIgnoreCase),
                VolumeScalar = vol, Volume = ToPercent(vol), Muted = mute
            };
        }

        void CloseEndpoint(Endpoint ep)
        {
            SessionSet set;
            if (sets.TryGetValue(ep.Id, out set)) CloseSet(set);
            if (ep.Callback != null) ep.Volume.UnregisterControlChangeNotify(ep.Callback);
            CoreAudio.Release(ep.Meter);
            CoreAudio.Release(ep.Volume);
            CoreAudio.Release(ep.Device);
            ep.Meter = null; ep.Volume = null; ep.Device = null; ep.Callback = null;
            endpoints.Remove(ep.Id);
        }

        SessionSet OpenSet(string endpointId)
        {
            SessionSet set;
            if (endpointId != null && sets.TryGetValue(endpointId, out set)) return set;
            var ep = Need(endpointId);
            set = new SessionSet { EndpointId = ep.Id };
            set.Manager = CoreAudio.Activate<IAudioSessionManager2>(ep.Device);
            try
            {
                IAudioSessionEnumerator en;
                CoreAudio.Check(set.Manager.GetSessionEnumerator(out en), "list apps");
                try
                {
                    int n;
                    CoreAudio.Check(en.GetCount(out n), "list apps");
                    for (int i = 0; i < n; i++)
                    {
                        IAudioSessionControl c;
                        if (en.GetSession(i, out c) == CoreAudio.S_OK && c != null) Adopt(set, c);
                    }
                }
                finally { CoreAudio.Release(en); }
                set.Notifications = new SessionNotifications(this, set);
                if (set.Manager.RegisterSessionNotification(set.Notifications) != CoreAudio.S_OK) set.Notifications = null;
            }
            catch
            {
                CloseSet(set);
                throw;
            }
            sets[ep.Id] = set;
            return set;
        }

        void CloseSet(SessionSet set)
        {
            set.Closed = true;
            if (set.Notifications != null && set.Manager != null) set.Manager.UnregisterSessionNotification(set.Notifications);
            foreach (var m in set.Members.Values.ToList()) RemoveMember(set, m);
            CoreAudio.Release(set.Manager);
            set.Manager = null; set.Notifications = null;
            SessionSet cur;
            if (sets.TryGetValue(set.EndpointId, out cur) && cur == set) sets.Remove(set.EndpointId);
        }

        /// <summary>Takes ownership of c (one acquisition).</summary>
        void Adopt(SessionSet set, IAudioSessionControl c)
        {
            var c2 = c as IAudioSessionControl2;
            string inst;
            AudioSessionState st;
            if (set.Closed || c2 == null || c2.GetSessionInstanceIdentifier(out inst) != CoreAudio.S_OK || inst == null || set.Members.ContainsKey(inst)
                || c2.GetState(out st) != CoreAudio.S_OK || st == AudioSessionState.Expired)
            {
                CoreAudio.Release(c);
                return;
            }
            var m = new Member { InstanceId = inst, Control = c2, Volume = c as ISimpleAudioVolume, Meter = c as IAudioMeterInformation, State = st };
            if (m.Volume == null) { CoreAudio.Release(c); return; }
            int pid;
            if (c2.GetProcessId(out pid) < 0) pid = 0;   // AUDCLNT_S_NO_SINGLE_PROCESS is a success code
            m.Pid = pid;
            m.IsSystem = c2.IsSystemSoundsSession() == CoreAudio.S_OK;
            string dn, ip;
            if (c2.GetDisplayName(out dn) != CoreAudio.S_OK) dn = null;
            if (c2.GetIconPath(out ip) != CoreAudio.S_OK) ip = null;
            Identify(m, dn, ip);
            m.Events = new SessionEvents(this, set, m);
            if (c2.RegisterAudioSessionNotification(m.Events) != CoreAudio.S_OK) m.Events = null;
            set.Members[inst] = m;
        }

        void RemoveMember(SessionSet set, Member m)
        {
            if (m.Removed) return;
            m.Removed = true;
            if (m.Events != null) m.Control.UnregisterAudioSessionNotification(m.Events);
            CoreAudio.Release(m.Control);
            m.Control = null; m.Volume = null; m.Meter = null; m.Events = null;
            set.Members.Remove(m.InstanceId);
        }

        List<Member> Group(string endpointId, string key)
        {
            Alive();
            if (key == null) throw new ArgumentNullException("key");
            var set = OpenSet(endpointId);
            var g = set.Members.Values.Where(m => m.GroupKey == key).ToList();
            if (g.Count == 0) throw new DeviceException("That app is no longer playing audio.");
            return g;
        }

        // ---- app identity

        static readonly Dictionary<string, string> descriptionCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static void Identify(Member m, string displayName, string iconPath)
        {
            string name = CoreAudio.ResolveIndirect(displayName);
            if (name != null) name = name.Trim();
            if (m.IsSystem)
            {
                m.GroupKey = "system";
                m.ProcessName = "System sounds";
                m.DisplayName = string.IsNullOrEmpty(name) ? "System sounds" : name;
                m.IconPath = CoreAudio.NormalizeIconPath(iconPath) ?? CoreAudio.NormalizeIconPath("%SystemRoot%\\System32\\AudioSrv.dll,-203");
                return;
            }
            string path = m.Pid > 0 ? ImagePath(m.Pid) : null;
            m.ExePath = path;
            m.ProcessName = path != null ? Path.GetFileNameWithoutExtension(path) : ProcessNameOf(m.Pid);
            m.GroupKey = path != null ? "app:" + path.ToLowerInvariant() : "pid:" + m.Pid;
            if (string.IsNullOrEmpty(name)) name = Description(path);
            m.DisplayName = string.IsNullOrEmpty(name) ? m.ProcessName : name;
            m.IconPath = CoreAudio.NormalizeIconPath(iconPath) ?? path;
        }

        static string Description(string path)
        {
            if (path == null) return null;
            lock (descriptionCache)
            {
                string d;
                if (descriptionCache.TryGetValue(path, out d)) return d;
                try { d = FileVersionInfo.GetVersionInfo(path).FileDescription; } catch (Exception) { d = null; }
                if (d != null) { d = d.Trim(); if (d.Length == 0) d = null; }
                if (descriptionCache.Count > 256) descriptionCache.Clear();
                descriptionCache[path] = d;
                return d;
            }
        }

        static string ProcessNameOf(int pid)
        {
            if (pid <= 0) return "Unknown";
            try { using (var p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch (Exception) { return "Process " + pid; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder exeName, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        /// <summary>Full exe path of a process (works across bitness and for most elevated processes), or null.</summary>
        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        // ---- events (callbacks arrive on audio-service threads; everything is posted to the worker)

        void Raise(MixerChangedEventArgs e)
        {
            if (disposed) return;
            var h = Changed;
            if (h != null) h(this, e);
        }

        void EndpointsChangedSoon(string removedOrChangedId)
        {
            if (Interlocked.Exchange(ref endpointsPending, 1) == 1) return;
            if (!worker.Post(() =>
            {
                Interlocked.Exchange(ref endpointsPending, 0);
                if (disposed) return;
                foreach (var ep in endpoints.Values.ToList())
                {
                    DeviceState st;
                    if (ep.Device.GetState(out st) != CoreAudio.S_OK || st != DeviceState.Active) CloseEndpoint(ep);
                }
                Raise(new MixerChangedEventArgs { Kind = MixerChange.Endpoints, EndpointId = removedOrChangedId });
            })) Interlocked.Exchange(ref endpointsPending, 0);
        }

        sealed class EndpointNotifications : IMMNotificationClient
        {
            readonly Mixer owner;
            public EndpointNotifications(Mixer o) { owner = o; }
            public int OnDeviceStateChanged(string id, DeviceState s) { owner.EndpointsChangedSoon(id); return 0; }
            public int OnDeviceAdded(string id) { owner.EndpointsChangedSoon(id); return 0; }
            public int OnDeviceRemoved(string id) { owner.EndpointsChangedSoon(id); return 0; }
            public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string id) { owner.EndpointsChangedSoon(id); return 0; }
            public int OnPropertyValueChanged(string id, PropertyKey key)
            {
                // Windows fires this often (volume, format...). Only names and icons change what the mixer shows.
                if (key.Matches(PKey.Device_FriendlyName) || key.Matches(PKey.Device_DeviceDesc) ||
                    key.Matches(PKey.DeviceInterface_FriendlyName) || key.Matches(PKey.DeviceClass_IconPath))
                    owner.EndpointsChangedSoon(id);
                return 0;
            }
        }

        sealed class VolumeCallback : IAudioEndpointVolumeCallback
        {
            readonly Mixer owner;
            readonly string id;
            public VolumeCallback(Mixer o, string id) { owner = o; this.id = id; }
            public int OnNotify(IntPtr data)
            {
                if (data == IntPtr.Zero) return 0;
                Guid ctx; bool muted; float vol;
                CoreAudio.ReadVolumeNotification(data, out ctx, out muted, out vol);
                var e = new MixerChangedEventArgs { Kind = MixerChange.EndpointVolume, EndpointId = id, VolumeScalar = vol, Volume = ToPercent(vol), Muted = muted, FromThisApp = ctx == EventContext };
                owner.worker.Post(() => owner.Raise(e));
                return 0;
            }
        }

        sealed class SessionNotifications : IAudioSessionNotification
        {
            readonly Mixer owner;
            readonly SessionSet set;
            public SessionNotifications(Mixer o, SessionSet s) { owner = o; set = s; }
            public int OnSessionCreated(IAudioSessionControl newSession)
            {
                if (newSession == null) return 0;
                // The RCW is free-threaded (AudioSes is ThreadingModel=Both, we are MTA): hand it to the worker.
                if (!owner.worker.Post(() =>
                {
                    if (set.Closed || owner.disposed) { CoreAudio.Release(newSession); return; }
                    owner.Adopt(set, newSession);
                    owner.Raise(new MixerChangedEventArgs { Kind = MixerChange.Sessions, EndpointId = set.EndpointId });
                })) CoreAudio.Release(newSession);
                return 0;
            }
        }

        sealed class SessionEvents : IAudioSessionEvents
        {
            readonly Mixer owner;
            readonly SessionSet set;
            readonly Member m;
            public SessionEvents(Mixer o, SessionSet s, Member m) { owner = o; set = s; this.m = m; }

            void SessionsChanged(Action before)
            {
                owner.worker.Post(() =>
                {
                    if (set.Closed || m.Removed) return;
                    if (before != null) before();
                    owner.Raise(new MixerChangedEventArgs { Kind = MixerChange.Sessions, EndpointId = set.EndpointId, SessionKey = m.GroupKey });
                });
            }

            public int OnDisplayNameChanged(string name, IntPtr ctx)
            {
                SessionsChanged(() => { string ip; if (m.Control.GetIconPath(out ip) != 0) ip = null; Identify(m, name, ip); });
                return 0;
            }
            public int OnIconPathChanged(string path, IntPtr ctx)
            {
                SessionsChanged(() => { string dn; if (m.Control.GetDisplayName(out dn) != 0) dn = null; Identify(m, dn, path); });
                return 0;
            }
            public int OnSimpleVolumeChanged(float vol, bool mute, IntPtr ctx)
            {
                var e = new MixerChangedEventArgs
                {
                    Kind = MixerChange.SessionVolume, EndpointId = set.EndpointId, SessionKey = m.GroupKey,
                    VolumeScalar = vol, Volume = ToPercent(vol), Muted = mute, FromThisApp = CoreAudio.ReadGuid(ctx) == EventContext
                };
                owner.worker.Post(() => { if (!set.Closed && !m.Removed) owner.Raise(e); });
                return 0;
            }
            public int OnChannelVolumeChanged(int count, IntPtr volumes, int changed, IntPtr ctx) { return 0; }
            public int OnGroupingParamChanged(IntPtr param, IntPtr ctx) { return 0; }
            public int OnStateChanged(AudioSessionState state)
            {
                SessionsChanged(() => { m.State = state; if (state == AudioSessionState.Expired) owner.RemoveMember(set, m); });
                return 0;
            }
            public int OnSessionDisconnected(AudioSessionDisconnectReason reason)
            {
                SessionsChanged(() => owner.RemoveMember(set, m));
                return 0;
            }
        }
    }
}
