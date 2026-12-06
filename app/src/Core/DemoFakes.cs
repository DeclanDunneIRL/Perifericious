// Core\DemoFakes.cs - in-memory building blocks for IDemoSource.CreateDemo (C# 5). Drivers use these to build a demo device
// with the same capabilities as the real one; DemoDriver only asks the model's driver (no per-driver switch). Nothing here
// touches hardware. Values are plausible, not real readings.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    /// <summary>A demo device: a capability bag. Route "Demo", IsDemo true, DriverId "demo".</summary>
    public sealed class DemoDevice : IDevice, ICapabilityProvider
    {
        readonly SupportedModel model; readonly string key;
        readonly Dictionary<Type, object> caps = new Dictionary<Type, object>();
        public DemoDevice(SupportedModel m, string key) { model = m; this.key = key; }
        public DemoDevice Add<T>(object o) where T : class { if (o != null) caps[typeof(T)] = (T)o; return this; }
        public object GetCapability(Type t) { object o; return caps.TryGetValue(t, out o) ? o : null; }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return model.Kind; } }
        public string Route { get { return "Demo"; } }
        public string StateText { get { return "Demo device (not real hardware)"; } }
        public string Key { get { return key; } }
        /// <summary>DemoDriver.DriverId (kept here so Core builds without the Drivers folder).</summary>
        public const string DemoDriverId = "demo";
        public string DriverId { get { return DemoDriverId; } }
        public bool IsDemo { get { return true; } }
        public override string ToString() { return "Demo " + model; }
        public void Dispose() { }
    }

    /// <summary>IHeadset over memory, so headset demos go through the same HeadsetDevice adapter as real headsets.</summary>
    public sealed class DemoHeadset : IHeadset, IHeadsetControlMode, IStateSnapshot
    {
        readonly SupportedModel model; readonly HeadsetCaps caps; readonly string route; readonly bool reportsMode;
        readonly object sync = new object();
        int sidetone = StartSidetone > 0 ? StartSidetone : 40; bool sidetoneOn = StartSidetone > 0; int autoOff = 30; bool appControl = true;
        readonly bool micMuted = StartMicMuted;

        // Testing knobs from the command line (screenshots): --demo-sidetone <0-100> (default 40), --demo-mic-muted (boom up).
        static readonly int StartSidetone = ArgInt("--demo-sidetone", 40, 0, 100);
        static readonly bool StartMicMuted = Array.Exists(Environment.GetCommandLineArgs(), a => string.Equals(a, "--demo-mic-muted", StringComparison.OrdinalIgnoreCase));

        static int ArgInt(string name, int def, int min, int max)
        {
            var args = Environment.GetCommandLineArgs();
            int v;
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out v) && v >= min && v <= max) return v;
            return def;
        }

        public DemoHeadset(SupportedModel m, HeadsetCaps c, string route, bool reportsControlMode)
        {
            model = m; caps = c ?? new HeadsetCaps(); this.route = route; reportsMode = reportsControlMode;
        }

        public SupportedModel Model { get { return model; } }
        public HeadsetCaps Caps { get { return caps; } }
        public string Route { get { return route; } }
        public bool ReportsControlMode { get { return reportsMode; } }

        public HeadsetStatus ReadStatus()
        {
            lock (sync)
            {
                var s = new HeadsetStatus { Route = route, Firmware = caps.Firmware ? "5.12.0" : "n/a" };
                if (caps.Battery) { s.BatteryKnown = true; s.BatteryPercent = 81; }
                if (caps.Charging) { s.ChargingKnown = true; s.Charging = false; }
                if (caps.Sidetone) { s.SidetoneKnown = true; s.SidetoneOn = sidetoneOn; s.SidetonePercent = sidetone; }
                if (caps.AutoOff) { s.AutoOffKnown = true; s.AutoOffMinutes = autoOff; s.AutoOffStoredMinutes = autoOff == 0 ? 30 : autoOff; }
                if (caps.MicState) { s.MicKnown = true; s.MicBoomUp = micMuted; }
                if (caps.ChatMix) { s.ChatMixKnown = true; s.ChatMix = 64; }
                if (reportsMode) { s.ModeKnown = true; s.SoftwareMode = appControl; }
                return s;
            }
        }

        public void SetSidetone(int percent)
        {
            if (!caps.Sidetone) throw new NotSupportedException();
            if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException("percent");
            lock (sync) { sidetoneOn = percent > 0; if (percent > 0) sidetone = percent; }
        }

        public void SetAutoOff(int minutes)
        {
            if (!caps.AutoOff) throw new NotSupportedException();
            if (minutes < 0 || minutes > 255) throw new ArgumentOutOfRangeException("minutes");
            lock (sync) autoOff = minutes;
        }

        public void SetLighting(Color[] zoneColors, int brightness) { if (!caps.Lighting) throw new NotSupportedException(); lock (sync) appControl = true; }
        public void ReleaseLighting() { lock (sync) appControl = false; }

        public StateSnapshot CaptureState()
        {
            lock (sync)
                return new StateSnapshot { Complete = true, Data = new[] { sidetone, sidetoneOn ? 1 : 0, autoOff, appControl ? 1 : 0 },
                    Text = "sidetone " + (sidetoneOn ? sidetone + "%" : "off (" + sidetone + "%)") + ", auto-off " + autoOff + " min, " + (appControl ? "app" : "device") + " control" };
        }

        public void RestoreState(StateSnapshot s)
        {
            var v = s != null ? s.Data as int[] : null;
            if (v == null || v.Length != 4 || !s.Complete) throw new DeviceException("Nothing to restore");
            lock (sync) { sidetone = v[0]; sidetoneOn = v[1] != 0; autoOff = v[2]; appControl = v[3] != 0; }
        }

        public override string ToString() { return "Demo " + model.Name; }
        public void Dispose() { }
    }

    public sealed class DemoBattery : IBattery
    {
        readonly int pct; readonly bool? charging;
        public DemoBattery(int pct, bool? charging) { this.pct = pct; this.charging = charging; }
        public BatteryReading ReadBattery()
        {
            var r = new BatteryReading { Percent = Reading<double>.Of(pct) };
            if (charging.HasValue) r.Charging = Reading<bool>.Of(charging.Value);
            return r;
        }
    }

    public sealed class DemoFirmware : IFirmwareInfo
    {
        readonly string v; public DemoFirmware(string v) { this.v = v; }
        public Reading<string> ReadFirmware() { return Reading<string>.Of(v); }
    }

    public sealed class DemoLighting : IZoneLighting
    {
        readonly string[] zones; readonly bool onOff, readable, canRelease; readonly int levels; Color[] colors;
        public DemoLighting(string[] zones, bool onOff, bool readable, bool canRelease, int brightnessLevels)
        {
            this.zones = zones; this.onOff = onOff; this.readable = readable; this.canRelease = canRelease; levels = brightnessLevels;
            colors = zones.Select(z => Colors.Teal).ToArray();
        }
        public string[] Zones { get { return (string[])zones.Clone(); } }
        public bool OnOffOnly { get { return onOff; } }
        public bool LightingReadable { get { return readable; } }
        public bool LightingVerified { get { return false; } }
        public bool CanReleaseLighting { get { return canRelease; } }
        public int BrightnessLevels { get { return levels; } }
        public Reading<Color[]> ReadZones() { return readable ? Reading<Color[]>.Of((Color[])colors.Clone()) : Reading<Color[]>.Unknown("this device cannot report its colours"); }
        public void SetZones(Color[] c, int brightness) { colors = zones.Select((z, i) => c != null && i < c.Length ? c[i] : Colors.Black).ToArray(); }
        public void ReleaseLighting() { }
    }
}
