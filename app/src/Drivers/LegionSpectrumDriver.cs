// Drivers\LegionSpectrumDriver.cs - plug-in for Lenovo Legion "Spectrum" per-key RGB keyboards (ITE 8258, 048D:C9xx, 960-byte
// feature report 7). Protocol: src\LegionKeyboard.cs; models: devices\legion-spectrum\*.json.
// References: BartoszCichecki/LenovoLegionToolkit LenovoLegionToolkit.Lib/Controllers/SpectrumKeyboardBacklightController.cs,
// Native.cs (#region Spectrum Keyboard), System/Devices.cs (GetSpectrumRGBKeyboard); OpenRGB LenovoDevices.h (PIDs).
// Detect : passive - LLT's rule on the snapshot: VID 048D, (PID & 0xFF00) == 0xC900, FeatureReportByteLength == 960.
// Open   : LLT's compatibility query (op D1, read-only) plus the key map reads, exactly like LegionKeyboard.TryOpen.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class LegionSpectrumDriver : IDeviceDriver, IFrameVectors, IUsesModelPacks, IDemoSource
    {
        public string Id { get { return LegionKeyboard.DriverId; } }
        public string DisplayName { get { return "Lenovo Legion Spectrum per-key keyboards"; } }
        public int Priority { get { return 100; } }
        public IEnumerable<SupportedModel> Models { get { return LegionKeyboard.Models; } }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            foreach (var i in present.HidOf(0x048D).Where(LegionKeyboard.IsSpectrumCollection))
            {
                int pid = LegionKeyboard.PidFromPath(i.Path);
                var model = LegionKeyboard.Models.FirstOrDefault(m => m.Pids.Contains(pid)) ?? LegionKeyboard.UnlistedModel(pid);
                yield return new DeviceCandidate
                {
                    Key = i.Path, Label = model.Name + " (" + UsbIds.Format(0x048D, pid) + ")", Model = model,
                    Kind = DeviceKind.Keyboard, Vid = 0x048D, Pid = pid, Interfaces = new List<HidInfo> { i }, Tag = i
                };
            }
        }

        public IDevice Open(DeviceCandidate c)
        {
            var kb = LegionKeyboard.Open((HidInfo)c.Tag);
            if (kb == null) throw new DeviceException("Keyboard lighting did not answer - it may be in use by Lenovo Vantage");
            return new SpectrumDevice(kb, c.Model, Id, c.Key);
        }

        // ------------------------------------------------------------------ --demo (IDemoSource)
        public IDevice CreateDemo(SupportedModel model, string key)
        {
            var kb = new DemoSpectrum();
            return new DemoDevice(model, key).Add<IBrightness>(kb).Add<IPerKeyEffects>(kb);
        }

        /// <summary>In-memory Spectrum keyboard: brightness 0-9, 6 profiles, effects stored as text.</summary>
        sealed class DemoSpectrum : IBrightness, IPerKeyEffects
        {
            int brightness = 6, profile = 1; bool logo = true;
            readonly Dictionary<int, string> effects = new Dictionary<int, string>();
            public int MinBrightness { get { return LegionKeyboard.MinBrightness; } }
            public int MaxBrightness { get { return LegionKeyboard.MaxBrightness; } }
            public Reading<int> ReadBrightness() { return Reading<int>.Of(brightness); }
            public void SetBrightness(int level) { if (level < MinBrightness || level > MaxBrightness) throw new ArgumentOutOfRangeException("level"); brightness = level; }
            public int MinProfile { get { return LegionKeyboard.MinProfile; } }
            public int MaxProfile { get { return LegionKeyboard.MaxProfile; } }
            public Reading<int> ReadProfile() { return Reading<int>.Of(profile); }
            public void SetProfile(int p) { if (p < MinProfile || p > MaxProfile) throw new ArgumentOutOfRangeException("profile"); profile = p; }
            public string[] EffectNames { get { return Enum.GetNames(typeof(EffectKind)); } }
            public int MinSpeed { get { return LegionKeyboard.MinSpeed; } }
            public int MaxSpeed { get { return LegionKeyboard.MaxSpeed; } }
            public string LayoutSummary { get { return ""; } }
            public byte[] ReadProfileRaw(int p) { return System.Text.Encoding.ASCII.GetBytes(Stored(p)); }
            public bool CanRestore(byte[] raw) { return raw != null; }
            public void RestoreProfileRaw(byte[] raw) { effects[profile] = System.Text.Encoding.ASCII.GetString(raw); }
            string Stored(int p) { string s; return effects.TryGetValue(p, out s) ? s : "RainbowWave 2"; }
            public string DescribeProfile(int p) { return Info(Stored(p)).Description; }
            public PerKeyProfileInfo ReadProfileInfo(int p) { return Info(Stored(p)); }
            public PerKeyProfileInfo ParseProfileRaw(byte[] raw) { return raw == null ? null : Info(System.Text.Encoding.ASCII.GetString(raw)); }
            static PerKeyProfileInfo Info(string s)
            {
                var parts = s.Split(' ');
                int sp; int.TryParse(parts.Length > 1 ? parts[1] : "", out sp);
                Color? c = Colors.Transparent;
                int rgb;
                if (parts.Length > 2 && parts[2].Length == 7 && int.TryParse(parts[2].Substring(1), System.Globalization.NumberStyles.HexNumber, null, out rgb))
                    c = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
                return new PerKeyProfileInfo { Description = SpectrumText.Words(parts[0]) + (parts.Length > 2 ? " " + parts[2] : ""), Layers = 1, FirstEffect = parts[0], FirstSpeed = sp, FirstColor = c };
            }
            public void SetStaticColor(Color c) { effects[profile] = string.Format("Static 0 #{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B); }
            public void SetEffect(string e, Color? c, int speed) { effects[profile] = e + " " + speed + (c.HasValue ? string.Format(" #{0:X2}{1:X2}{2:X2}", c.Value.R, c.Value.G, c.Value.B) : ""); }
            public Reading<bool> ReadLogo() { return Reading<bool>.Of(logo); }
            public void SetLogo(bool on) { logo = on; }
        }

        // ------------------------------------------------------------------ dry-run vectors (tests\driverkit.cs)
        // Expected bytes assembled by hand from LLT Native.cs (#region Spectrum Keyboard): every request is
        // [07][op][C0][03][args] padded to 960 (LENOVO_SPECTRUM_HEADER); op CB = LENOVO_SPECTRUM_EFFECT_CHANGE with
        // [profile][01][01] then per effect [no][06 01 type][02 speed][03 clockwise][04 direction][05 colourMode][06 00]
        // [nColours][RGB..][nKeys][key LE..]; header byte 2 = length % 255 (SpectrumKeyboardBacklightController).
        public IEnumerable<FrameVector> FrameVectors()
        {
            const string Src = "LLT Native.cs Spectrum structs + SpectrumKeyboardBacklightController.cs";
            return new[]
            {
                FrameVector.Of("compatibility query (op D1)", Src, 960, () => new[] { LegionKeyboard.Request(0xD1, null) }, "07 D1 C0 03"),
                FrameVector.Of("set brightness 5 (op CE)", Src, 960, () => new[] { LegionKeyboard.Request(0xCE, new byte[] { 5 }) }, "07 CE C0 03 05"),
                FrameVector.Of("effect change: profile 1, Always red on all keys (op CB)", Src, 960, () =>
                {
                    var e = new KeyboardEffect { Type = KeyboardEffectType.Always, ColorMode = 2 };
                    e.Colors.Add(new Rgb(0xFF, 0, 0));
                    return new[] { LegionKeyboard.EncodeEffects(1, new[] { e }) };
                }, "07 CB 1C 03 01 01 01 01 06 01 0B 02 00 03 00 04 00 05 02 06 00 01 FF 00 00 01 65 00"),
            };
        }
    }

    /// <summary>IDevice over LegionKeyboard. Brightness 0-9 and the 6 Fn+Space profiles are readable, so writes can be undone.</summary>
    public sealed class SpectrumDevice : IDevice, IBrightness, IPerKeyEffects
    {
        readonly LegionKeyboard kb;
        readonly SupportedModel model;
        readonly string driverId, key;
        string state = "Connected";

        public SpectrumDevice(LegionKeyboard kb, SupportedModel model, string driverId, string key)
        {
            this.kb = kb; this.model = model; this.driverId = driverId; this.key = key;
        }

        public LegionKeyboard Inner { get { return kb; } }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return DeviceKind.Keyboard; } }
        public string Route { get { return "Built-in (USB)"; } }
        public string StateText { get { return state; } }
        public string Key { get { return key; } }
        public string DriverId { get { return driverId; } }
        public bool IsDemo { get { return false; } }

        T Io<T>(Func<T> f) { try { var r = f(); state = "Connected"; return r; } catch (DeviceException ex) { state = ex.Message; throw; } }
        void Io(Action a) { Io(() => { a(); return true; }); }
        Reading<T> Try<T>(Func<T> f) { try { return Reading<T>.Of(Io(f)); } catch (DeviceException ex) { return Reading<T>.Unknown(ex.Message); } }

        // IBrightness
        public int MinBrightness { get { return LegionKeyboard.MinBrightness; } }
        public int MaxBrightness { get { return LegionKeyboard.MaxBrightness; } }
        public Reading<int> ReadBrightness() { return Try(() => kb.GetBrightness()); }
        public void SetBrightness(int level) { Io(() => kb.SetBrightness(level)); }

        // IPerKeyEffects
        public int MinProfile { get { return LegionKeyboard.MinProfile; } }
        public int MaxProfile { get { return LegionKeyboard.MaxProfile; } }
        public Reading<int> ReadProfile() { return Try(() => kb.GetProfile()); }
        public void SetProfile(int profile) { Io(() => kb.SetProfile(profile)); }
        public string[] EffectNames { get { return Enum.GetNames(typeof(EffectKind)); } }
        public int MinSpeed { get { return LegionKeyboard.MinSpeed; } }
        public int MaxSpeed { get { return LegionKeyboard.MaxSpeed; } }
        public byte[] ReadProfileRaw(int profile) { try { return Io(() => kb.GetProfileEffectsRaw(profile)); } catch (DeviceException) { return null; } }
        public bool CanRestore(byte[] raw) { return raw != null && LegionKeyboard.IsRestorable(raw); }
        public void RestoreProfileRaw(byte[] raw)
        {
            if (!CanRestore(raw)) throw new DeviceException("These effect bytes cannot be written back exactly");
            Io(() => kb.SetProfileEffectsRaw(raw));
        }
        public string DescribeProfile(int profile) { return ReadProfileInfo(profile).Description; }
        public PerKeyProfileInfo ReadProfileInfo(int profile) { return SpectrumText.Info(Io(() => kb.GetProfileEffects(profile))); }
        public PerKeyProfileInfo ParseProfileRaw(byte[] raw)
        {
            if (raw == null) return null;
            try { int pp; return SpectrumText.Info(LegionKeyboard.ParseEffects(raw, out pp)); } catch { return null; }
        }
        public string LayoutSummary { get { return kb.KeyboardLayout + " layout; " + (kb.KeyCodes.Length + kb.ExtraKeyCodes.Length) + " keys"; } }
        public void SetStaticColor(Color c) { Io(() => kb.SetStaticColor(c)); }
        public void SetEffect(string effect, Color? color, int speed)
        {
            EffectKind k;
            if (!Enum.TryParse(effect, true, out k)) throw new ArgumentOutOfRangeException("effect", "Unknown effect " + effect);
            Rgb? rgb = null;
            if (color.HasValue) rgb = new Rgb(color.Value.R, color.Value.G, color.Value.B);
            Io(() => kb.SetEffect(k, rgb, speed));
        }
        public Reading<bool> ReadLogo() { return Try(() => kb.GetLogo()); }
        public void SetLogo(bool on) { Io(() => kb.SetLogo(on)); }

        public override string ToString() { return model.Name; }
        public void Dispose() { kb.Dispose(); }
    }

    /// <summary>Legion Spectrum effect lists in words, and their first effect for the UI (moved out of the UI so it stays generic).</summary>
    static class SpectrumText
    {
        static string Name(KeyboardEffectType t)
        {
            switch (t)
            {
                case KeyboardEffectType.RainbowScrew: return "Rainbow spiral";
                case KeyboardEffectType.RainbowWave: return "Rainbow wave";
                case KeyboardEffectType.ColorChange: return "Color change";
                case KeyboardEffectType.ColorPulse: return "Breathing";
                case KeyboardEffectType.ColorWave: return "Wave";
                case KeyboardEffectType.Smooth: return "Smooth";
                case KeyboardEffectType.Rain: return "Rain";
                case KeyboardEffectType.Ripple: return "Ripple";
                case KeyboardEffectType.AudioBounce: return "Audio bounce";
                case KeyboardEffectType.AudioRipple: return "Audio ripple";
                case KeyboardEffectType.Always: return "Static";
                case KeyboardEffectType.Type: return "Typing";
                case KeyboardEffectType.AuraSync: return "Screen sync";
                default: return "Unknown";
            }
        }

        /// <summary>"RainbowWave" -> "Rainbow wave".</summary>
        public static string Words(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var b = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (i > 0 && char.IsUpper(s[i])) { b.Append(' '); b.Append(char.ToLowerInvariant(s[i])); }
                else b.Append(s[i]);
            }
            return b.ToString();
        }

        public static string Describe(List<KeyboardEffect> effects)
        {
            if (effects == null || effects.Count == 0) return "no effects";
            var names = effects.Select(e =>
            {
                string n = Name(e.Type);
                if (e.ColorMode == 2 && e.Colors.Count == 1) n += " in " + ColorName(e.Colors[0]);
                return n;
            }).Distinct().ToArray();
            return string.Join(" + ", names);
        }

        static readonly string[] Names = { "white", "red", "orange", "yellow", "green", "teal", "cyan", "blue", "purple", "pink", "black" };
        static readonly int[] Rgbs = { 0xFFFFFF, 0xFF3B30, 0xFF9500, 0xFFD60A, 0x34C759, 0x00C7BE, 0x32ADE6, 0x0A5CFF, 0xAF52DE, 0xFF2D78, 0x000000 };

        /// <summary>A colour in words for the UI ("red"): the nearest of the app's palette colours (no hex codes for users).</summary>
        public static string ColorName(Rgb c)
        {
            int best = 0; long bestD = long.MaxValue;
            for (int i = 0; i < Rgbs.Length; i++)
            {
                long dr = c.R - ((Rgbs[i] >> 16) & 0xFF), dg = c.G - ((Rgbs[i] >> 8) & 0xFF), db = c.B - (Rgbs[i] & 0xFF);
                long d = 3 * dr * dr + 4 * dg * dg + 2 * db * db;
                if (d < bestD) { bestD = d; best = i; }
            }
            return Names[best];
        }

        public static PerKeyProfileInfo Info(List<KeyboardEffect> effects)
        {
            var info = new PerKeyProfileInfo { Description = Describe(effects), Layers = effects == null ? 0 : effects.Count };
            if (effects == null || effects.Count == 0) return info;
            var e = effects[0];
            EffectKind? k = null;
            switch (e.Type)
            {
                case KeyboardEffectType.Always: k = EffectKind.Static; break;
                case KeyboardEffectType.ColorPulse: k = EffectKind.Breathing; break;
                case KeyboardEffectType.ColorWave: k = EffectKind.Wave; break;
                case KeyboardEffectType.RainbowWave: k = EffectKind.RainbowWave; break;
                case KeyboardEffectType.RainbowScrew: k = EffectKind.RainbowSpiral; break;
                case KeyboardEffectType.ColorChange: k = EffectKind.ColorChange; break;
                case KeyboardEffectType.Smooth: k = EffectKind.Smooth; break;
                case KeyboardEffectType.Rain: k = EffectKind.Rain; break;
                case KeyboardEffectType.Ripple: k = EffectKind.Ripple; break;
                case KeyboardEffectType.Type: k = EffectKind.Typing; break;
            }
            if (k == null) return info;
            info.FirstEffect = k.Value.ToString();
            info.FirstSpeed = (int)e.Speed;
            info.FirstColor = Colors.Transparent;   // keep the current colour choice
            if (e.ColorMode == 2 && e.Colors.Count > 0) info.FirstColor = Color.FromRgb(e.Colors[0].R, e.Colors[0].G, e.Colors[0].B);
            else if (e.ColorMode == 1 && k.Value != EffectKind.Static) info.FirstColor = null;
            return info;
        }
    }
}