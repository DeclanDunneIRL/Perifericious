// Drivers\LogitechHidppDriver.cs - plug-in for Logitech HID++ 2.0 mice on LIGHTSPEED / Unifying / Bolt / Nano receivers and
// on a cable (protocol: src\LogitechMouse.cs + src\LogitechReceivers.cs; models: devices\logitech-hidpp\*.json).
// References: pwr-Solaar/Solaar @ e7304c4 lib/logitech_receiver/{base,base_usb,receiver,hidpp10,hidpp20,settings_templates}.py,
// libratbag @ 1aec93b src/hidpp20.c (see the module headers and docs\Mouse.md).
// Detect : passive - VID 046D usage page 0xFF00 short (7-byte) / long (20-byte) HID++ collections of a known receiver PID or a
//          wired-mouse candidate PID (LogitechReceivers.EnumerateInterfaces rules). One candidate per receiver / wired interface.
// Open   : per slot - pairing-register read 0x2B5, HID++ ping, feature discovery (read-only), exactly as LogitechMouse.OpenAll.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class LogitechHidppDriver : IMultiDeviceDriver, IFrameVectors, IUsesModelPacks, IDemoSource
    {
        public string Id { get { return LogitechReceivers.DriverId; } }
        public string DisplayName { get { return "Logitech HID++ 2.0 mice"; } }
        public int Priority { get { return 100; } }
        public IEnumerable<SupportedModel> Models { get { return LogitechReceivers.Models; } }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            foreach (var i in LogitechReceivers.EnumerateInterfaces(present.HidOf(LogitechReceivers.Vid)))
            {
                SupportedModel model = null;
                if (!i.IsReceiver) { var cat = LogitechReceivers.FindByUsbPid(i.Pid); if (cat != null) model = cat.Info; }
                var claims = new List<HidInfo> { i.Long };
                if (i.Short != null) claims.Add(i.Short);
                yield return new DeviceCandidate
                {
                    Key = i.Key, Label = i.ToString(), Model = model, Kind = DeviceKind.Mouse,
                    Vid = LogitechReceivers.Vid, Pid = i.Pid, Interfaces = claims, Tag = i
                };
            }
        }

        public IDevice Open(DeviceCandidate c)
        {
            var l = OpenAll(c, new string[0]);
            for (int i = 1; i < l.Count; i++) l[i].Dispose();
            return l.Count > 0 ? l[0] : null;
        }

        public IList<IDevice> OpenAll(DeviceCandidate c, ICollection<string> alreadyOpen)
        {
            var iface = (HidppInterface)c.Tag;
            var slots = new List<LogitechMouseSlot>();
            var skip = alreadyOpen.Select(k => k.StartsWith(Id + ":") ? k.Substring(Id.Length + 1) : k).ToList();
            var mice = LogitechMouse.OpenInterface(iface, skip, slots);
            var asleep = slots.Where(s => s.State == "asleep" && s.Kind != "touchpad").ToList();
            c.Waiting = asleep.Count == 0 ? null
                : string.Join(", ", asleep.Select(s => (s.Name ?? "mouse") + " is asleep - move it to wake it up"));
            if (mice.Count == 0 && alreadyOpen.Count == 0)
            {
                var err = slots.FirstOrDefault(s => s.State != null && s.State.StartsWith("error"));
                if (c.Waiting != null) throw new DeviceException(c.Waiting);
                if (err != null) throw new DeviceException(iface.ConnectionName + ": " + err.State);
                throw new DeviceException(iface.IsReceiver ? "No mouse answered on the " + iface.ConnectionName + " - move it to wake it up"
                                                           : "Mouse did not answer");
            }
            return mice.Select(m => (IDevice)new MouseDevice(m, Id)).ToList();
        }
        // ------------------------------------------------------------------ --demo (IDemoSource): capabilities from the pack's features
        public IDevice CreateDemo(SupportedModel model, string key)
        {
            var lm = model.Protocol as LogitechMouseModel;
            var f = lm != null && lm.Features != null ? lm.Features : new[] { 0x1004, 0x2201, 0x8060, 0x8100 };
            var d = new DemoDevice(model, key);
            var mouse = new DemoMouse(f.Contains(0x8061));
            if (f.Contains(0x2201) || f.Contains(0x2202)) d.Add<IDpi>(mouse);
            if (f.Contains(0x8060) || f.Contains(0x8061)) d.Add<IReportRate>(mouse);
            if (f.Contains(0x8100)) d.Add<IOnboardProfiles>(mouse);
            if (f.Contains(0x1000) || f.Contains(0x1001) || f.Contains(0x1004)) d.Add<IBattery>(new DemoBattery(72, false));
            if ((lm == null || lm.LightingAllowed) && (f.Contains(0x8070) || f.Contains(0x8071)))
                d.Add<IZoneLighting>(new DemoLighting(new[] { "Primary" }, false, false, true, 0));
            d.Add<IFirmwareInfo>(new DemoFirmware("U1 12.2.5"));
            return d;
        }

        sealed class DemoMouse : IDpi, IReportRate, IOnboardProfiles
        {
            readonly int[] rates;
            int dpi = 1600, rate = 1000; bool onboard = true;
            public DemoMouse(bool extended) { rates = extended ? new[] { 125, 250, 500, 1000, 2000, 4000, 8000 } : new[] { 1000, 2000, 4000, 8000 }; }
            public int[] ReadDpiChoices() { return Enumerable.Range(2, 255).Select(i => i * 50).ToArray(); }   // 100-12800 in 50s
            public Reading<int> ReadDpi() { return Reading<int>.Of(dpi); }
            public int SetDpi(int v) { dpi = ReadDpiChoices().OrderBy(x => Math.Abs(x - v)).First(); return dpi; }
            public int[] ReadRateChoicesUs() { return (int[])rates.Clone(); }
            public Reading<int> ReadRateUs() { return Reading<int>.Of(rate); }
            public int SetRateUs(int us, bool allowHostMode)
            {
                if (!rates.Contains(us)) throw new ArgumentOutOfRangeException("us");
                if (onboard && !allowHostMode) throw new DeviceException("Report rate can only be changed with onboard profiles off (host mode)");
                onboard = false; rate = us; return rate;
            }
            public Reading<bool> ReadOnboardMode() { return Reading<bool>.Of(onboard); }
            public void SetOnboardMode(bool on) { onboard = on; }
            public Reading<int> ReadActiveProfile() { return Reading<int>.Of(1); }
        }

        // ------------------------------------------------------------------ dry-run vectors (tests\driverkit.cs)
        // Expected bytes from Solaar base.py write() framing ([10|11][devIdx][feature idx][fn<<4 | swid][params], short 7 / long 20),
        // hidpp10.py pairing register 0x2B5, settings_templates.py ExtendedAdjustableDpi.prepare_write, LEDZoneSetting (0x8070) and
        // RGBEffectSetting (0x8071). Software id 0x0A; feature indexes are examples. Same values as tests\mouse.cs.
        public IEnumerable<FrameVector> FrameVectors()
        {
            const string Src = "Solaar lib/logitech_receiver base.py, hidpp10.py, settings_templates.py";
            return new[]
            {
                FrameVector.Of("0x2B5 pairing read, LIGHTSPEED slot 1", Src, 7,
                    () => new[] { LogitechReceivers.BuildPacket(false, 0xFF, 0x83, 0xB5, new[] { (byte)LogitechReceivers.PairingSubRegister(LogitechLinkKind.Lightspeed, 1) }) },
                    "10 FF 83 B5 20"),
                FrameVector.Of("0x2B5 pairing read, Bolt slot 2", Src, 7,
                    () => new[] { LogitechReceivers.BuildPacket(false, 0xFF, 0x83, 0xB5, new[] { (byte)LogitechReceivers.PairingSubRegister(LogitechLinkKind.Bolt, 2) }) },
                    "10 FF 83 B5 52"),
                FrameVector.Of("0x2202 setSensorDpi 800 (no Y, no LOD)", Src, 20,
                    () => new[] { LogitechReceivers.BuildPacket(true, 0x01, 0x09, 0x6A, LogitechMouse.ExtendedDpiParams(800, 0, 0)) },
                    "11 01 09 6A 00 03 20 00 00 00"),
                FrameVector.Of("0x2202 setSensorDpi 3200 with Y and LOD", Src, 20,
                    () => new[] { LogitechReceivers.BuildPacket(true, 0x01, 0x09, 0x6A, LogitechMouse.ExtendedDpiParams(3200, 3200, 1)) },
                    "11 01 09 6A 00 0C 80 0C 80 01"),
                FrameVector.Of("0x8070 setZoneEffect static #123456", Src, 20,
                    () => new[] { LogitechReceivers.BuildPacket(true, 0x01, 0x06, 0x3A, LogitechMouse.ColorLedStaticParams(0, 1, 0x12, 0x34, 0x56)) },
                    "11 01 06 3A 00 01 12 34 56"),
                FrameVector.Of("0x8071 setRgbClusterEffect static #AABBCC", Src, 20,
                    () => new[] { LogitechReceivers.BuildPacket(true, 0x01, 0x09, 0x1A, LogitechMouse.RgbEffectsStaticParams(1, 0, 0xAA, 0xBB, 0xCC)) },
                    "11 01 09 1A 01 00 AA BB CC 00 00 00 00 00 00 00 01"),
            };
        }
    }

    /// <summary>IDevice over LogitechMouse. Capabilities come from the features found at open (cached, no I/O to decide).</summary>
    public sealed class MouseDevice : IDevice, ICapabilityProvider, IDpi, IReportRate, IOnboardProfiles, IBattery, IFirmwareInfo
    {
        readonly LogitechMouse m;
        readonly string driverId;
        readonly Dictionary<Type, object> caps = new Dictionary<Type, object>();
        readonly SupportedModel model;
        string state = "Connected";

        public MouseDevice(LogitechMouse mouse, string driverId)
        {
            m = mouse; this.driverId = driverId; model = mouse.Model;
            if (m.HasDpi) caps[typeof(IDpi)] = this;
            if (m.HasReportRate) caps[typeof(IReportRate)] = this;
            if (m.HasOnboardProfiles) caps[typeof(IOnboardProfiles)] = this;
            if (m.HasBattery) caps[typeof(IBattery)] = this;
            caps[typeof(IFirmwareInfo)] = this;
            var lm = model != null ? model.Protocol as LogitechMouseModel : null;
            if (m.HasLighting && (lm == null || lm.LightingAllowed)) caps[typeof(IZoneLighting)] = new Lighting(this);
        }

        public LogitechMouse Inner { get { return m; } }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return DeviceKind.Mouse; } }
        public string Route { get { return m.ConnectionName; } }
        public string StateText { get { return state; } }
        public string Key { get { return driverId + ":" + m.Key; } }
        public string DriverId { get { return driverId; } }
        public bool IsDemo { get { return false; } }
        public object GetCapability(Type t) { object o; return caps.TryGetValue(t, out o) ? o : null; }

        T Io<T>(Func<T> f)
        {
            try { var r = f(); state = "Connected"; return r; }
            catch (DeviceException ex) { state = ex.Message; throw; }
        }

        Reading<T> Try<T>(Func<T> f)
        {
            try { return Reading<T>.Of(Io(f)); }
            catch (DeviceException ex) { return Reading<T>.Unknown(ex.Message); }
        }

        // IDpi
        public int[] ReadDpiChoices() { return Io(() => m.GetDpiOptions().Values.ToArray()); }
        public Reading<int> ReadDpi() { return Try(() => m.GetDpi()); }
        public int SetDpi(int dpi) { return Io(() => m.SetDpi(dpi)); }

        // IReportRate
        public int[] ReadRateChoicesUs() { return Io(() => m.GetReportRateOptionsUs().ToArray()); }
        public Reading<int> ReadRateUs() { return Try(() => m.GetReportRateUs()); }
        public int SetRateUs(int us, bool allowHostMode) { return Io(() => m.SetReportRateUs(us, allowHostMode)); }

        // IOnboardProfiles (mode switch only: 0x8100 setMode; profile memory is never written)
        // GetOnboardMode / GetActiveProfile return 0 when the mouse does not report them: unknown, never "host mode" / "profile 0"
        public Reading<bool> ReadOnboardMode()
        {
            var r = Try(() => m.GetOnboardMode());
            if (!r.Known) return Reading<bool>.Unknown(r.Why);
            return r.Value == 0 ? Reading<bool>.Unknown("not reported") : Reading<bool>.Of(r.Value == LogitechMouse.ModeOnboard);
        }
        public void SetOnboardMode(bool onboard) { Io(() => { m.SetOnboardMode(onboard ? LogitechMouse.ModeOnboard : LogitechMouse.ModeHost); return true; }); }
        public Reading<int> ReadActiveProfile()
        {
            var r = Try(() => m.GetActiveProfile());
            return r.Known && r.Value == 0 ? Reading<int>.Unknown("not reported") : r;
        }

        // IBattery
        public BatteryReading ReadBattery()
        {
            var r = new BatteryReading();
            var b = Io(() => m.ReadBattery());
            if (b == null) { r.Percent = Reading<double>.Unknown("not reported"); return r; }
            r.Percent = Reading<double>.Of(b.Percent);
            if (b.Charging.HasValue) r.Charging = Reading<bool>.Of(b.Charging.Value); else r.Charging = Reading<bool>.Unknown("not applicable");
            if (b.VoltageMv > 0) r.VoltageMv = Reading<int>.Of(b.VoltageMv);
            return r;
        }

        // IFirmwareInfo (read at open)
        public Reading<string> ReadFirmware() { return string.IsNullOrEmpty(m.Firmware) ? Reading<string>.Unknown("not reported") : Reading<string>.Of(m.Firmware); }

        public override string ToString() { return m.Name + " (" + m.ConnectionName + ")"; }
        public void Dispose() { m.Dispose(); }

        /// <summary>0x8070 / 0x8071 static colour (RAM only). NOT verified on hardware; the protocol cannot read colours back.</summary>
        sealed class Lighting : IZoneLighting
        {
            readonly MouseDevice d;
            public Lighting(MouseDevice d) { this.d = d; }
            public string[] Zones { get { return d.m.LightingZones.Where(z => z.StaticEffectIndex >= 0).Select(z => z.LocationName).ToArray(); } }
            public bool OnOffOnly { get { return false; } }
            public bool LightingReadable { get { return false; } }
            public bool LightingVerified { get { return d.m.LightingVerifiedOnHardware; } }
            public Reading<Color[]> ReadZones() { return Reading<Color[]>.Unknown("the mouse cannot report its colours"); }
            public void SetZones(Color[] colors, int brightness)
            {
                var zones = d.m.LightingZones.Where(z => z.StaticEffectIndex >= 0).ToList();
                brightness = Math.Max(0, Math.Min(100, brightness));
                for (int i = 0; i < zones.Count; i++)
                {
                    var c = colors != null && i < colors.Length ? colors[i] : Colors.Black;
                    int zi = zones[i].Index;
                    d.Io(() => { d.m.SetStaticColor(zi, (byte)(c.R * brightness / 100), (byte)(c.G * brightness / 100), (byte)(c.B * brightness / 100)); return true; });
                }
            }
            public void ReleaseLighting() { d.Io(() => { d.m.ReleaseLighting(); return true; }); }
            public bool CanReleaseLighting { get { return true; } }
            public int BrightnessLevels { get { return 0; } }
        }
    }
}
