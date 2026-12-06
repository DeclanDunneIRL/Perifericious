// Drivers\Legion4ZoneDriver.cs - plug-in for Lenovo Legion / LOQ / IdeaPad Gaming 4-zone RGB keyboards (048D:C9xx, 33-byte
// feature report 0xCC). Protocol: src\LegionKeyboard4Zone.cs; models: devices\legion-4zone\*.json.
// References: LenovoLegionToolkit Lib/Controllers/RGBKeyboardBacklightController.cs + Native.cs (LENOVO_RGB_KEYBOARD_STATE),
// System/Devices.cs (GetRGBKeyboard); 4JX/L5P-Keyboard-RGB driver/src/lib.rs (KNOWN_DEVICE_INFOS, build_payload).
// Detect : passive - LegionKeyboard4Zone.IsCandidate (VID 048D, C9xx, 33-byte feature report, vendor page 0xFF89 or none,
//          never a Spectrum PID or a PID that also has a 960-byte Spectrum collection).
// Open   : handle only, nothing is sent. The protocol is WRITE-ONLY: colours are never readable (LastSet = what Perifericious wrote).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class Legion4ZoneDriver : IDeviceDriver, IFrameVectors, IUsesModelPacks, IDemoSource
    {
        public string Id { get { return LegionKeyboard4Zone.DriverId; } }
        public string DisplayName { get { return "Lenovo Legion 4-zone keyboards"; } }
        public int Priority { get { return 90; } }    // below Spectrum: a 960-byte Spectrum keyboard is never a 4-zone one
        public IEnumerable<SupportedModel> Models { get { return LegionKeyboard4Zone.Models; } }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            var all = present.HidOf(LegionKeyboard4Zone.Vid);
            var spectrum = new HashSet<int>(all.Where(i => i.FeatureLen == 960).Select(i => LegionKeyboards.PidFromPath(i.Path)));
            foreach (var i in all.Where(x => LegionKeyboard4Zone.IsCandidate(x, spectrum)))
            {
                int pid = LegionKeyboards.PidFromPath(i.Path);
                var model = LegionKeyboard4Zone.Models.FirstOrDefault(m => m.Pids.Contains(pid)) ?? LegionKeyboard4Zone.UnlistedModel(pid);
                yield return new DeviceCandidate
                {
                    Key = i.Path, Label = model.Name + " (" + UsbIds.Format(LegionKeyboard4Zone.Vid, pid) + ")", Model = model,
                    Kind = DeviceKind.Keyboard, Vid = LegionKeyboard4Zone.Vid, Pid = pid, Interfaces = new List<HidInfo> { i }, Tag = i
                };
            }
        }

        public IDevice Open(DeviceCandidate c)
        {
            var kb = LegionKeyboard4Zone.Open((HidInfo)c.Tag);
            if (kb == null) throw new DeviceException("Keyboard lighting could not be opened");
            return new FourZoneDevice(kb, c.Model, Id, c.Key);
        }

        // ------------------------------------------------------------------ --demo (IDemoSource)
        public IDevice CreateDemo(SupportedModel model, string key)
        {
            var z = new DemoFourZone();
            return new DemoDevice(model, key).Add<IZoneLighting>(z).Add<IZoneEffects>(z);
        }

        /// <summary>In-memory 4-zone keyboard with the real limits (two brightness levels, write-only, no hand-back).</summary>
        sealed class DemoFourZone : IZoneLighting, IZoneEffects
        {
            string last;
            public string[] Zones { get { return new[] { "Zone 1 (left)", "Zone 2", "Zone 3", "Zone 4 (right)" }; } }
            public bool OnOffOnly { get { return false; } }
            public bool LightingReadable { get { return false; } }
            public bool LightingVerified { get { return false; } }
            public bool CanReleaseLighting { get { return false; } }
            public int BrightnessLevels { get { return 2; } }
            public Reading<Color[]> ReadZones() { return Reading<Color[]>.Unknown("write-only keyboard (no source has a read request)"); }
            public void SetZones(Color[] colors, int brightness) { last = brightness <= 0 ? "Off" : "Static, " + (brightness > 50 ? "high" : "low"); }
            public void ReleaseLighting() { }
            public string[] EffectNames { get { return Enum.GetNames(typeof(FourZoneEffect)); } }
            public int MinSpeed { get { return LegionKeyboard4Zone.MinSpeed; } }
            public int MaxSpeed { get { return LegionKeyboard4Zone.MaxSpeed; } }
            public int MinLevel { get { return LegionKeyboard4Zone.MinBrightness; } }
            public int MaxLevel { get { return LegionKeyboard4Zone.MaxBrightness; } }
            public string[] Directions { get { return new[] { "LeftToRight", "RightToLeft" }; } }
            public Reading<string> LastSet { get { return last == null ? Reading<string>.Unknown("not set by Perifericious yet") : Reading<string>.Of("last set by Perifericious: " + last); } }
            public void SetEffect(string effect, int speed, int level, Color[] zones, string direction) { last = effect + " speed " + speed + " level " + level; }
            public void LightsOff() { last = "Off"; }
        }

        // ------------------------------------------------------------------ dry-run vectors (tests\driverkit.cs)
        // Expected 33-byte frames written out by hand from LLT Native.cs LENOVO_RGB_KEYBOARD_STATE + RGBKeyboardBacklightController
        // Convert()/CreateOffState() and L5P-Keyboard-RGB driver/src/lib.rs build_payload (same values as tests\keyboard4zone.cs).
        public IEnumerable<FrameVector> FrameVectors()
        {
            const string Src = "LLT Native.cs LENOVO_RGB_KEYBOARD_STATE / L5P-Keyboard-RGB lib.rs build_payload";
            var rgbw = new[] { Color.FromRgb(0xFF, 0, 0), Color.FromRgb(0, 0xFF, 0), Color.FromRgb(0, 0, 0xFF), Color.FromRgb(0xFF, 0xFF, 0xFF) };
            var grad = new[] { Color.FromRgb(0x0A, 0x14, 0x1E), Color.FromRgb(0x28, 0x32, 0x3C), Color.FromRgb(0x46, 0x50, 0x5A), Color.FromRgb(0xA0, 0xB0, 0xC0) };
            return new[]
            {
                FrameVector.Of("Static RGBW speed 3 high", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 3, 2, rgbw, FourZoneDirection.None) },
                               "CC 16 01 00 02 FF 00 00 00 FF 00 00 00 FF FF FF FF"),
                FrameVector.Of("Breathing gradient speed 3 low", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeState(FourZoneEffect.Breathing, 3, 1, grad, FourZoneDirection.None) },
                               "CC 16 03 03 01 0A 14 1E 28 32 3C 46 50 5A A0 B0 C0"),
                FrameVector.Of("Wave left-to-right speed 4 high", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 4, 2, null, FourZoneDirection.LeftToRight) },
                               "CC 16 04 04 02 FF FF FF FF FF FF FF FF FF FF FF FF 00 01 00"),
                FrameVector.Of("Wave right-to-left speed 1 low", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 1, 1, rgbw, FourZoneDirection.RightToLeft) },
                               "CC 16 04 01 01 FF FF FF FF FF FF FF FF FF FF FF FF 00 00 01"),
                FrameVector.Of("Smooth speed 2 high", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeState(FourZoneEffect.Smooth, 2, 2, null, FourZoneDirection.None) },
                               "CC 16 06 02 02 FF FF FF FF FF FF FF FF FF FF FF FF"),
                FrameVector.Of("Lights off", Src, 33, () => new[] { LegionKeyboard4Zone.EncodeOff() }, "CC 16"),
            };
        }
    }

    /// <summary>IDevice over LegionKeyboard4Zone: 4 zones + device effects, write-only.</summary>
    public sealed class FourZoneDevice : IDevice, IZoneLighting, IZoneEffects
    {
        static readonly string[] ZoneNames = { "Zone 1 (left)", "Zone 2", "Zone 3", "Zone 4 (right)" };
        readonly LegionKeyboard4Zone kb;
        readonly SupportedModel model;
        readonly string driverId, key;
        string state = "Connected";

        public FourZoneDevice(LegionKeyboard4Zone kb, SupportedModel model, string driverId, string key)
        {
            this.kb = kb; this.model = model; this.driverId = driverId; this.key = key;
        }

        public LegionKeyboard4Zone Inner { get { return kb; } }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return DeviceKind.Keyboard; } }
        public string Route { get { return "Built-in (USB)"; } }
        public string StateText { get { return state; } }
        public string Key { get { return key; } }
        public string DriverId { get { return driverId; } }
        public bool IsDemo { get { return false; } }

        void Io(Action a) { try { a(); state = "Connected"; } catch (DeviceException ex) { state = ex.Message; throw; } }

        // IZoneLighting: static colours; brightness 0 = off, 1-50 = low, 51-100 = high (the device has two levels)
        public string[] Zones { get { return (string[])ZoneNames.Clone(); } }
        public bool OnOffOnly { get { return false; } }
        public bool LightingReadable { get { return false; } }
        public bool LightingVerified { get { return false; } }
        public Reading<Color[]> ReadZones() { return Reading<Color[]>.Unknown("write-only keyboard (no source has a read request)"); }
        public void SetZones(Color[] colors, int brightness)
        {
            if (brightness <= 0) { LightsOff(); return; }
            var z = new Color[LegionKeyboard4Zone.ZoneCount];
            for (int i = 0; i < z.Length; i++) z[i] = colors != null && i < colors.Length ? colors[i] : Colors.Black;
            int level = brightness > 50 ? LegionKeyboard4Zone.MaxBrightness : LegionKeyboard4Zone.MinBrightness;
            Io(() => kb.SetState(FourZoneEffect.Static, LegionKeyboard4Zone.MinSpeed, level, z, FourZoneDirection.None));
        }
        public void ReleaseLighting() { }   // there is no hardware mode to hand back to (Fn+Space keeps working)
        public bool CanReleaseLighting { get { return false; } }
        public int BrightnessLevels { get { return 2; } }   // LegionKeyboard4Zone.MinBrightness..MaxBrightness = low / high

        // IZoneEffects
        public string[] EffectNames { get { return Enum.GetNames(typeof(FourZoneEffect)); } }
        public int MinSpeed { get { return LegionKeyboard4Zone.MinSpeed; } }
        public int MaxSpeed { get { return LegionKeyboard4Zone.MaxSpeed; } }
        public int MinLevel { get { return LegionKeyboard4Zone.MinBrightness; } }
        public int MaxLevel { get { return LegionKeyboard4Zone.MaxBrightness; } }
        public string[] Directions { get { return new[] { "LeftToRight", "RightToLeft" }; } }
        public Reading<string> LastSet
        {
            get { var l = kb.LastSet; return l == null ? Reading<string>.Unknown("not set by Perifericious yet") : Reading<string>.Of("last set by Perifericious: " + l); }
        }
        public void SetEffect(string effect, int speed, int level, Color[] zones, string direction)
        {
            FourZoneEffect e; FourZoneDirection d = FourZoneDirection.None;
            if (!Enum.TryParse(effect, true, out e)) throw new ArgumentOutOfRangeException("effect", "Unknown effect " + effect);
            if (!string.IsNullOrEmpty(direction) && !Enum.TryParse(direction, true, out d)) throw new ArgumentOutOfRangeException("direction");
            Io(() => kb.SetState(e, speed, level, zones, d));
        }
        public void LightsOff() { Io(() => kb.Off()); }

        public override string ToString() { return model.Name; }
        public void Dispose() { kb.Dispose(); }
    }
}
