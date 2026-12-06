// Core\HeadsetDevice.cs - adapter from the older IHeadset contract (Devices.cs) to IDevice + capabilities (C# 5).
// Used by the corsair-bragi and HeadsetControl drivers. A capability object exists only when HeadsetCaps says the model has it.
// Reads share one IHeadset.ReadStatus() per ~0.7 s (one status read fills every capability of one UI refresh); writes clear it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class HeadsetDevice : IDevice, ICapabilityProvider
    {
        static readonly int[] DefaultAutoOff = { 0, 5, 10, 15, 30, 60, 90 };
        const int CacheMs = 700;

        readonly IHeadset hs;
        readonly string driverId, key;
        readonly Dictionary<Type, object> caps = new Dictionary<Type, object>();
        readonly object sync = new object();
        HeadsetStatus cached; DateTime cachedAt;
        string state = "Connected";
        readonly bool demo;

        /// <param name="sidetoneSteps">distinct sidetone values incl. off (101 = 0-100 %, 2 = on/off)</param>
        /// <param name="sidetoneReadable">ReadStatus fills SidetoneKnown</param>
        /// <param name="autoOffReadable">ReadStatus fills AutoOffKnown</param>
        /// <param name="lightingOnOff">lighting is on/off only (HeadsetControl ports)</param>
        public HeadsetDevice(IHeadset headset, string driverId, string key, int sidetoneSteps, bool sidetoneReadable, bool autoOffReadable, bool lightingOnOff)
            : this(headset, driverId, key, sidetoneSteps, sidetoneReadable, autoOffReadable, lightingOnOff, false) { }

        /// <param name="isDemo">DemoDriver: the headset is a fake in memory (Route "Demo", IsDemo true)</param>
        public HeadsetDevice(IHeadset headset, string driverId, string key, int sidetoneSteps, bool sidetoneReadable, bool autoOffReadable, bool lightingOnOff, bool isDemo)
        {
            hs = headset; this.driverId = driverId; this.key = key; demo = isDemo;
            if (demo) state = "Demo device (not real hardware)";
            var c = headset.Caps ?? new HeadsetCaps();
            if (c.Battery || c.Charging) caps[typeof(IBattery)] = new Battery(this);
            if (c.Firmware) caps[typeof(IFirmwareInfo)] = new Firmware(this);
            if (c.Sidetone) caps[typeof(ISidetone)] = new Sidetone(this, sidetoneSteps, sidetoneReadable);
            if (c.AutoOff) caps[typeof(IAutoOff)] = new AutoOff(this, c.AutoOffChoices ?? DefaultAutoOff, autoOffReadable);
            if (c.MicState) caps[typeof(IMicState)] = new Mic(this);
            if (c.ChatMix) caps[typeof(IChatMix)] = new ChatMix(this);
            if (c.Lighting && c.LightingZones != null && c.LightingZones.Length > 0) caps[typeof(IZoneLighting)] = new Lighting(this, c.LightingZones, lightingOnOff);
            // Host EQ needs the Windows playback device name Equalizer APO matches; it comes from the model pack ("eq_device").
            var eqSrc = headset.Model != null ? headset.Model.Protocol as IHostEqSource : null;
            if (c.Eq && eqSrc != null && !string.IsNullOrEmpty(eqSrc.EqDeviceName)) caps[typeof(IHostEq)] = new HostEq(eqSrc.EqDeviceName);
            var cm = headset as IHeadsetControlMode;
            if (cm != null && cm.ReportsControlMode) caps[typeof(IControlMode)] = new ControlMode(this);
            if (headset is IStateSnapshot) caps[typeof(IStateSnapshot)] = new Snapshot(this);
        }

        /// <summary>The wrapped protocol object (UI adapters, tests).</summary>
        public IHeadset Inner { get { return hs; } }

        public SupportedModel Model { get { return hs.Model; } }
        public DeviceKind Kind { get { return DeviceKind.Headset; } }
        public string Route { get { return demo ? "Demo" : hs.Route; } }
        public string StateText { get { return state; } }
        public string Key { get { return key; } }
        public string DriverId { get { return driverId; } }
        public bool IsDemo { get { return demo; } }

        public object GetCapability(Type t) { object o; return caps.TryGetValue(t, out o) ? o : null; }

        /// <summary>Full status (one device round trip, cached briefly). Throws DeviceException when the headset does not answer.</summary>
        public HeadsetStatus Status()
        {
            lock (sync)
            {
                if (cached != null && (DateTime.UtcNow - cachedAt).TotalMilliseconds < CacheMs) return cached;
                try { cached = hs.ReadStatus(); cachedAt = DateTime.UtcNow; if (!demo) state = "Connected"; return cached; }
                catch (DeviceException ex) { cached = null; state = ex.Message; throw; }
            }
        }

        void Invalidate() { lock (sync) cached = null; }

        void Write(Action a)
        {
            try { a(); if (!demo) state = "Connected"; }
            catch (DeviceException ex) { state = ex.Message; throw; }
            finally { Invalidate(); }
        }

        public override string ToString() { return hs.ToString(); }
        public void Dispose() { hs.Dispose(); }

        // ------------------------------------------------------------------ capability objects

        sealed class Battery : IBattery
        {
            readonly HeadsetDevice d; public Battery(HeadsetDevice d) { this.d = d; }
            public BatteryReading ReadBattery()
            {
                var s = d.Status();
                var r = new BatteryReading();
                if (s.BatteryKnown) r.Percent = Reading<double>.Of(s.BatteryPercent); else r.Percent = Reading<double>.Unknown("not reported");
                if (s.ChargingKnown) r.Charging = Reading<bool>.Of(s.Charging);
                return r;
            }
        }

        sealed class Firmware : IFirmwareInfo
        {
            readonly HeadsetDevice d; public Firmware(HeadsetDevice d) { this.d = d; }
            public Reading<string> ReadFirmware()
            {
                var f = d.Status().Firmware;
                return string.IsNullOrEmpty(f) || f == "n/a" ? Reading<string>.Unknown("not reported") : Reading<string>.Of(f);
            }
        }

        sealed class Sidetone : ISidetone
        {
            readonly HeadsetDevice d; readonly int steps; readonly bool readable;
            public Sidetone(HeadsetDevice d, int steps, bool readable) { this.d = d; this.steps = steps; this.readable = readable; }
            public int SidetoneSteps { get { return steps; } }
            public bool SidetoneReadable { get { return readable; } }
            public Reading<int> ReadSidetone()
            {
                if (!readable) return Reading<int>.Unknown("this model cannot report sidetone");
                var s = d.Status();
                if (!s.SidetoneKnown) return Reading<int>.Unknown("the headset did not report it");
                return Reading<int>.Of(s.SidetoneOn ? Math.Max(1, s.SidetonePercent) : 0);
            }
            public void SetSidetone(int percent) { d.Write(() => d.hs.SetSidetone(percent)); }
        }

        sealed class AutoOff : IAutoOff
        {
            readonly HeadsetDevice d; readonly int[] choices; readonly bool readable;
            public AutoOff(HeadsetDevice d, int[] choices, bool readable) { this.d = d; this.choices = choices; this.readable = readable; }
            public int[] AutoOffChoices { get { return (int[])choices.Clone(); } }
            public bool AutoOffReadable { get { return readable; } }
            public Reading<int> ReadAutoOff()
            {
                if (!readable) return Reading<int>.Unknown("this model cannot report auto-off");
                var s = d.Status();
                return s.AutoOffKnown ? Reading<int>.Of(s.AutoOffMinutes) : Reading<int>.Unknown("not answering");
            }
            public void SetAutoOff(int minutes) { d.Write(() => d.hs.SetAutoOff(minutes)); }
        }

        sealed class Mic : IMicState
        {
            readonly HeadsetDevice d; public Mic(HeadsetDevice d) { this.d = d; }
            public Reading<bool> ReadMicMuted() { var s = d.Status(); return s.MicKnown ? Reading<bool>.Of(s.MicBoomUp) : Reading<bool>.Unknown("not answering"); }
        }

        sealed class ChatMix : IChatMix
        {
            readonly HeadsetDevice d; public ChatMix(HeadsetDevice d) { this.d = d; }
            public Reading<int> ReadChatMix() { var s = d.Status(); return s.ChatMixKnown ? Reading<int>.Of(s.ChatMix) : Reading<int>.Unknown("not reported"); }
        }

        sealed class Lighting : IZoneLighting
        {
            readonly HeadsetDevice d; readonly string[] zones; readonly bool onOff;
            public Lighting(HeadsetDevice d, string[] zones, bool onOff) { this.d = d; this.zones = (string[])zones.Clone(); this.onOff = onOff; }
            public string[] Zones { get { return (string[])zones.Clone(); } }
            public bool OnOffOnly { get { return onOff; } }
            public bool LightingReadable { get { return false; } }
            public bool LightingVerified { get { return d.Model.VerifiedOnHardware && !onOff; } }
            public Reading<Color[]> ReadZones() { return Reading<Color[]>.Unknown("the headset cannot report its colours"); }
            public void SetZones(Color[] colors, int brightness) { d.Write(() => d.hs.SetLighting(colors, brightness)); }
            public void ReleaseLighting() { d.Write(() => d.hs.ReleaseLighting()); }
            // on/off-only ports (HeadsetControl) have no "hand back to the device" command: ReleaseLighting is a no-op there
            public bool CanReleaseLighting { get { return !onOff; } }
            public int BrightnessLevels { get { return onOff ? 1 : 0; } }
        }

        sealed class HostEq : IHostEq
        {
            readonly string name;
            public HostEq(string name) { this.name = name; }
            public string AudioDeviceName { get { return name; } }
        }

        sealed class ControlMode : IControlMode
        {
            readonly HeadsetDevice d; public ControlMode(HeadsetDevice d) { this.d = d; }
            public Reading<bool> ReadAppControl() { var s = d.Status(); return s.ModeKnown ? Reading<bool>.Of(s.SoftwareMode) : Reading<bool>.Unknown("not reported"); }
        }

        sealed class Snapshot : IStateSnapshot
        {
            readonly HeadsetDevice d; public Snapshot(HeadsetDevice d) { this.d = d; }
            public StateSnapshot CaptureState() { return ((IStateSnapshot)d.hs).CaptureState(); }
            public void RestoreState(StateSnapshot s) { d.Write(() => ((IStateSnapshot)d.hs).RestoreState(s)); }
        }
    }

    /// <summary>Optional on the protocol model object (SupportedModel.Protocol): the Windows audio device name for host EQ.</summary>
    public interface IHostEqSource { string EqDeviceName { get; } }

    /// <summary>Optional on an IHeadset: ReadStatus fills ModeKnown / SoftwareMode (Corsair Bragi).</summary>
    public interface IHeadsetControlMode { bool ReportsControlMode { get; } }
}
