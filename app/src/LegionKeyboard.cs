// LegionKeyboard.cs - Lenovo Legion "Spectrum" per-key RGB keyboard (ITE 8258, USB 048D:C9xx, 960-byte feature report 7).
// C# 5 / .NET Framework 4.x. Protocol ported from Lenovo Legion Toolkit (MIT-style open source):
//   https://github.com/BartoszCichecki/LenovoLegionToolkit
//   LenovoLegionToolkit.Lib/Controllers/SpectrumKeyboardBacklightController.cs  (requests, key map, Compress/Convert)
//   LenovoLegionToolkit.Lib/Native.cs  (#region Spectrum Keyboard: LENOVO_SPECTRUM_* structs, op codes, effect encoding)
//   LenovoLegionToolkit.Lib/System/Devices.cs  (GetSpectrumRGBKeyboard: VID 0x048D, PID & 0xFF00 == 0xC900, FeatureReportByteLength == 0x3C0)
// Every request is: SetFeature([07, op, C0, 03, params...] padded to 960) then GetFeature(07) -> [07, op, len, ?, data...].
// Only op codes used by LLT are sent. Nothing here writes firmware or flash sectors.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Perifericious
{
    /// <summary>Device-side lighting effects (LENOVO_SPECTRUM_EFFECT_TYPE values).</summary>
    public enum KeyboardEffectType : byte
    {
        Unknown = 0,
        RainbowScrew = 1,   // rainbow spiral; uses Clockwise + Speed
        RainbowWave = 2,    // uses Direction + Speed
        ColorChange = 3,    // colours (or random) + Speed
        ColorPulse = 4,     // "breathing": colours (or random) + Speed
        ColorWave = 5,      // colours (or random) + Direction + Speed
        Smooth = 6,         // colours (or random) + Speed
        Rain = 7,           // colours (or random) + Speed
        Ripple = 8,         // colours (or random) + Speed, reacts to key presses
        AudioBounce = 9,    // all-lights effect driven by audio
        AudioRipple = 10,   // all-lights effect driven by audio
        Always = 11,        // static single colour
        Type = 12,          // lights keys as you type; colours (or random) + Speed
        AuraSync = 13       // host-driven (Aurora); needs the host to stream frames - not supported here
    }

    public enum KeyboardDirection : byte { None = 0, BottomToTop = 1, TopToBottom = 2, RightToLeft = 3, LeftToRight = 4 }
    public enum KeyboardClockwise : byte { None = 0, Clockwise = 1, CounterClockwise = 2 }

    /// <summary>Simple effect kinds for the UI.</summary>
    public enum EffectKind { Static, Breathing, Wave, RainbowWave, RainbowSpiral, ColorChange, Smooth, Rain, Ripple, Typing }

    public struct Rgb
    {
        public byte R, G, B;
        public Rgb(byte r, byte g, byte b) { R = r; G = g; B = b; }
        public override string ToString() { return string.Format("#{0:X2}{1:X2}{2:X2}", R, G, B); }
    }

    /// <summary>One effect of a Spectrum profile (applies to a set of key codes).</summary>
    public sealed class KeyboardEffect
    {
        public KeyboardEffectType Type;
        public byte Speed;                 // 0 = none, 1..3
        public KeyboardDirection Direction;
        public KeyboardClockwise Clockwise;
        public byte ColorMode;             // 0 none, 1 random, 2 colour list
        public List<Rgb> Colors = new List<Rgb>();
        public List<ushort> Keys = new List<ushort>();   // [0x65] = "all lights"

        public override string ToString()
        {
            return string.Format("{0} speed={1} dir={2} cw={3} mode={4} colors=[{5}] keys={6}",
                Type, Speed, Direction, Clockwise, ColorMode, string.Join(",", Colors.Select(c => c.ToString()).ToArray()), Keys.Count);
        }
    }

    public sealed class LegionKeyboard : IDisposable
    {
        // Op codes (LENOVO_SPECTRUM_OPERATION_TYPE in LLT Native.cs)
        const byte OpCompatibility = 0xD1, OpKeyCount = 0xC4, OpKeyPage = 0xC5, OpProfileChange = 0xC8, OpProfileDefault = 0xC9,
                   OpProfile = 0xCA, OpEffectChange = 0xCB, OpEffect = 0xCC, OpGetBrightness = 0xCD, OpBrightness = 0xCE,
                   OpGetLogo = 0xA5, OpLogo = 0xA6;
        const int ReportLen = 960;
        const ushort AllLightsKey = 0x65;

        public const int MinBrightness = 0, MaxBrightness = 9;
        public const int MinProfile = 1, MaxProfile = 6;
        public const int MinSpeed = 1, MaxSpeed = 3;

        readonly object sync = new object();
        HidDevice dev;
        int lastOnBrightness = MaxBrightness;
        int width, height;
        ushort[] keyCodes;          // main grid key codes (non-zero, unique)
        ushort[] extraKeyCodes;     // secondary page (light bar / logo zones) key codes

        public string Kind { get { return "Spectrum per-key"; } }
        public string Product { get { var d = dev; return d == null ? null : d.Info.Product; } }
        public int LayoutWidth { get { return width; } }
        public int LayoutHeight { get { return height; } }

        LegionKeyboard(HidDevice d) { dev = d; }

        /// <summary>
        /// LLT GetSpectrumRGBKeyboard rule: VID 0x048D, (PID &amp; 0xFF00) == 0xC900, FeatureReportByteLength == 0x3C0.
        /// Every such collection is a Spectrum candidate (not only C988); TryOpen then runs LLT's compatibility check (op D1).
        /// </summary>
        static List<HidInfo> SpectrumCandidates()
        {
            List<HidInfo> list;
            try { list = Hid.Find("vid_048d", "pid_c9"); } catch { return new List<HidInfo>(); }
            return list.Where(i =>
            {
                if (i.FeatureLen != ReportLen) return false;
                int pid = PidFromPath(i.Path);
                return pid >= 0 && (pid & 0xFF00) == 0xC900;
            }).ToList();
        }

        /// <summary>Passive check (HID enumeration only, nothing opened or sent): a Spectrum keyboard collection exists.</summary>
        public static bool IsPresent() { return SpectrumCandidates().Count > 0; }

        /// <summary>USB product ID parsed from a HID path ("...vid_048d&amp;pid_c988..."), or -1.</summary>
        public static int PidFromPath(string path)
        {
            if (path == null) return -1;
            int i = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
            int v;
            if (i < 0 || i + 8 > path.Length) return -1;
            return int.TryParse(path.Substring(i + 4, 4), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        // ---------------- catalog ----------------

        const string SrcSpectrum = "LenovoLegionToolkit Lib/Controllers/SpectrumKeyboardBacklightController.cs + Native.cs + System/Devices.cs; PIDs: OpenRGB Controllers/LenovoControllers/LenovoDevices.h";
        const string CapsSpectrum = "per-key RGB: 6 profiles, brightness 0-9, static/breathing/wave/rainbow/ripple/rain/typing effects, read-back + undo";

        static SupportedModel SpectrumModel(string name, int pid, bool verified)
        {
            return new SupportedModel
            {
                Vendor = "Lenovo", Name = name, Kind = DeviceKind.Keyboard, Vid = 0x048D, Pids = new[] { pid }, Module = "legion-spectrum",
                VerifiedOnHardware = verified, Capabilities = CapsSpectrum, Source = SrcSpectrum
            };
        }

        /// <summary>Driver / model-pack family id.</summary>
        public const string DriverId = "legion-spectrum";

        static readonly object modelSync = new object();
        static List<SupportedModel> models;

        /// <summary>
        /// Spectrum per-key models: model packs devices\legion-spectrum\*.json (built-in, then local). Detection is LLT's mask rule
        /// (any 048D:C9xx with a 960-byte feature report), so unlisted C9xx Spectrum keyboards are detected too; the packs only name
        /// them. Listed PIDs: OpenRGB's Gen 7/8/9 controller (same 07/CB/C0/03 frames). Only C988 was tested.
        /// </summary>
        public static IEnumerable<SupportedModel> Models
        {
            get
            {
                lock (modelSync)
                {
                    if (models != null) return models;
                    var l = new List<SupportedModel>();
                    var seen = new Dictionary<int, string>();
                    foreach (var m in ModelPacks.Parse(DriverId, FromPack))
                    {
                        var dup = m.Pids.FirstOrDefault(p => seen.ContainsKey(p));
                        if (dup != 0)
                        {
                            var e = ModelPacks.For(DriverId).FirstOrDefault(x => x.File == m.PackFile && x.Name == m.Name);
                            if (e != null) ModelPacks.Reject(e, string.Format("PID 0x{0:X4} is already used by {1}", dup, seen[dup]));
                            continue;
                        }
                        foreach (var p in m.Pids) seen[p] = m.Name;
                        l.Add(m);
                    }
                    models = l;
                    return models;
                }
            }
        }

        /// <summary>Validates one pack entry ("pids": 048D:C9xx IDs) into a catalog entry.</summary>
        public static SupportedModel FromPack(PackEntry e)
        {
            e.AllowOnly("pids");
            var m = e.NewModel(DeviceKind.Keyboard, DriverId);
            if (m.Vid != 0x048D) throw new PackException("\"vid\" must be 0x048D for Legion keyboards");
            if (m.Kind != DeviceKind.Keyboard) throw new PackException("the legion-spectrum driver only drives keyboards");
            var pids = e.Ints("pids");
            if (pids == null || pids.Length == 0) throw new PackException("missing \"pids\"");
            foreach (var p in pids) if ((p & 0xFF00) != 0xC900) throw new PackException(string.Format("PID 0x{0:X4} is outside LLT's Spectrum range (0xC9xx)", p));
            m.Pids = pids.Distinct().ToArray();
            if (string.IsNullOrEmpty(m.Capabilities)) m.Capabilities = CapsSpectrum;
            if (string.IsNullOrEmpty(m.Source)) m.Source = SrcSpectrum;
            return m;
        }

        /// <summary>Catalog entry for a Spectrum keyboard whose PID no pack names (it is still driven: LLT's mask rule).</summary>
        public static SupportedModel UnlistedModel(int pid)
        {
            var m = SpectrumModel(string.Format("Legion Spectrum keyboard (048D:{0:X4}, not in the catalog)", pid), pid, false);
            m.Driver = DriverId;
            return m;
        }

        /// <summary>LLT's passive rule on one collection: VID 048D, (PID &amp; 0xFF00) == 0xC900, 960-byte feature report.</summary>
        public static bool IsSpectrumCollection(HidInfo i)
        {
            if (i == null || i.FeatureLen != ReportLen || i.Path == null || i.Path.IndexOf("vid_048d", StringComparison.OrdinalIgnoreCase) < 0) return false;
            int pid = PidFromPath(i.Path);
            return pid >= 0 && (pid & 0xFF00) == 0xC900;
        }

        /// <summary>Opens this collection if it passes LLT's compatibility query (op D1, read-only); null otherwise.</summary>
        public static LegionKeyboard Open(HidInfo info)
        {
            var d = HidDevice.Open(info);
            if (d == null) return null;
            var kb = new LegionKeyboard(d);
            try
            {
                var r = kb.Query(OpCompatibility, null);
                if (r != null && r[4] == 0) { kb.LoadKeyMap(); return kb; }   // LLT: Compatibility byte == 0 => compatible
            }
            catch { }
            d.Dispose();
            return null;
        }

        /// <summary>Finds and opens the Spectrum keyboard. Returns null when absent / not compatible.</summary>
        public static LegionKeyboard TryOpen()
        {
            foreach (var info in SpectrumCandidates())
            {
                var d = HidDevice.Open(info);
                if (d == null) continue;
                var kb = new LegionKeyboard(d);
                try
                {
                    var r = kb.Query(OpCompatibility, null);
                    if (r != null && r[4] == 0) { kb.LoadKeyMap(); return kb; }   // LLT: Compatibility byte == 0 => compatible
                }
                catch { }
                d.Dispose();
            }
            return null;
        }

        // ---------------- transport ----------------

        internal static byte[] Request(byte op, byte[] args)
        {
            var b = new byte[ReportLen];
            b[0] = 7; b[1] = op; b[2] = 0xC0; b[3] = 3;
            if (args != null) Array.Copy(args, 0, b, 4, args.Length);
            return b;
        }

        void Send(byte[] report)
        {
            if (dev == null) throw new DeviceException("Keyboard connection is closed");
            if (!dev.SetFeature(report)) throw new DeviceException("Keyboard lighting did not respond - it may be in use by Lenovo Vantage");
        }

        /// <summary>Set request then read the 960-byte reply. Caller must hold 'sync'.</summary>
        byte[] Query(byte op, byte[] args)
        {
            Send(Request(op, args));   // throws DeviceException when closed
            var r = dev.GetFeature(7);
            if (r == null) throw new DeviceException("Keyboard lighting did not answer");
            if (r[1] != op) throw new DeviceException(string.Format("Keyboard lighting gave an unexpected reply (0x{0:X2} for 0x{1:X2})", r[1], op));
            return r;
        }

        /// <summary>Raw request/reply for diagnostics (read-type op codes only: D1, C4, C5, CA, CC, CD, A5).</summary>
        public byte[] RawQuery(byte op, params byte[] args)
        {
            if (op != OpCompatibility && op != OpKeyCount && op != OpKeyPage && op != OpProfile && op != OpEffect && op != OpGetBrightness && op != OpGetLogo)
                throw new ArgumentException("Only read op codes are allowed");
            lock (sync) return Query(op, args);
        }

        // ---------------- layout ----------------

        void LoadKeyMap()
        {
            lock (sync)
            {
                var kc = Query(OpKeyCount, new byte[] { 7 });
                height = kc[5]; width = kc[6];
                var main = new List<ushort>(); var extra = new List<ushort>();
                for (int y = 0; y < height; y++)
                {
                    var p = Query(OpKeyPage, new byte[] { 7, (byte)y });
                    for (int x = 0; x < width && x < 32; x++)
                    {
                        ushort k = (ushort)(p[6 + x * 3 + 1] | (p[6 + x * 3 + 2] << 8));
                        if (k > 0 && !main.Contains(k)) main.Add(k);
                    }
                }
                var s = Query(OpKeyPage, new byte[] { 8, 0 });
                for (int x = 0; x < width && x < 32; x++)
                {
                    ushort k = (ushort)(s[6 + x * 3 + 1] | (s[6 + x * 3 + 2] << 8));
                    if (k > 0 && !main.Contains(k) && !extra.Contains(k)) extra.Add(k);
                }
                keyCodes = main.ToArray(); extraKeyCodes = extra.ToArray();
            }
        }

        /// <summary>Key codes of the main grid (LLT key map).</summary>
        public ushort[] KeyCodes { get { return (ushort[])keyCodes.Clone(); } }
        /// <summary>Key codes from the secondary page (light bar / logo zones), may be empty.</summary>
        public ushort[] ExtraKeyCodes { get { return (ushort[])extraKeyCodes.Clone(); } }
        /// <summary>"Full" (22x9), "KeyboardAndFront" (20x8) or "KeyboardOnly" (20x7), as LLT names them.</summary>
        public string LayoutName
        {
            get
            {
                if (width == 22 && height == 9) return "Full";
                if (width == 20 && height == 8) return "KeyboardAndFront";
                return "KeyboardOnly";
            }
        }
        /// <summary>"ANSI", "ISO" or "JIS" (LLT: key 0xA9 => JIS, 0xA8 => ISO).</summary>
        public string KeyboardLayout
        {
            get
            {
                var all = keyCodes.Concat(extraKeyCodes);
                if (all.Contains((ushort)0xA9)) return "JIS";
                if (all.Contains((ushort)0xA8)) return "ISO";
                return "ANSI";
            }
        }

        // ---------------- brightness / profile / logo ----------------

        public int GetBrightness()
        {
            lock (sync) return Query(OpGetBrightness, null)[4];
        }

        /// <summary>0 (off) .. 9.</summary>
        public void SetBrightness(int level)
        {
            if (level < MinBrightness || level > MaxBrightness) throw new ArgumentOutOfRangeException("level", "Brightness must be 0-9");
            lock (sync)
            {
                Send(Request(OpBrightness, new byte[] { (byte)level }));
                if (level > 0) lastOnBrightness = level;
            }
        }

        /// <summary>Turns the backlight off (brightness 0), remembering the current level for On().</summary>
        public void Off()
        {
            lock (sync)
            {
                int cur = Query(OpGetBrightness, null)[4];
                if (cur > 0) lastOnBrightness = cur;
                Send(Request(OpBrightness, new byte[] { 0 }));
            }
        }

        /// <summary>Restores the brightness that was active before Off() (default 9).</summary>
        public void On()
        {
            lock (sync) Send(Request(OpBrightness, new byte[] { (byte)lastOnBrightness }));
        }

        /// <summary>Active profile 1..6 (the Fn+Space presets).</summary>
        public int GetProfile()
        {
            lock (sync) return Query(OpProfile, null)[4];
        }

        public void SetProfile(int profile)
        {
            if (profile < MinProfile || profile > MaxProfile) throw new ArgumentOutOfRangeException("profile", "Profile must be 1-6");
            lock (sync)
            {
                Send(Request(OpProfileChange, new byte[] { (byte)profile }));
                Thread.Sleep(100);   // LLT waits 100 ms after a profile change
            }
        }

        /// <summary>Resets a profile's effects to the factory default (LLT "Reset to default"). UNTESTED live.</summary>
        public void ResetProfileToDefault(int profile)
        {
            if (profile < MinProfile || profile > MaxProfile) throw new ArgumentOutOfRangeException("profile", "Profile must be 1-6");
            lock (sync) Send(Request(OpProfileDefault, new byte[] { (byte)profile }));
        }

        /// <summary>Lid/logo light status (LLT op A5). Not every model has a controllable logo.</summary>
        public bool GetLogo()
        {
            lock (sync) return Query(OpGetLogo, null)[4] == 1;
        }

        /// <summary>Lid/logo light on/off (LLT op A6). UNTESTED live.</summary>
        public void SetLogo(bool on)
        {
            lock (sync) Send(Request(OpLogo, new byte[] { (byte)(on ? 1 : 0) }));
        }

        // ---------------- effects ----------------

        // Firmware quirk observed live on 048D:C988 (Legion Pro 7 16IRX8):
        //  * the reply to op CC is the description requested by the PREVIOUS CC request (one-request lag);
        //  * a CC request for profile p also makes op CA report p (it selects that profile).
        // So: repeat the request until the reply's profile byte matches, and re-select the active profile afterwards.
        byte[] QueryEffect(int profile)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var r = Query(OpEffect, new byte[] { (byte)profile });
                if (r[4] == profile) return r;
                Thread.Sleep(15);
            }
            throw new DeviceException("Keyboard lighting returned the wrong profile");
        }

        /// <summary>Raw 960-byte effect description of a profile (reply to op CC). Leaves the active profile unchanged.</summary>
        public byte[] GetProfileEffectsRaw(int profile)
        {
            if (profile < MinProfile || profile > MaxProfile) throw new ArgumentOutOfRangeException("profile", "Profile must be 1-6");
            lock (sync)
            {
                int active = Query(OpProfile, null)[4];
                var r = QueryEffect(profile);
                if (profile != active && active >= MinProfile && active <= MaxProfile)
                {
                    Query(OpEffect, new byte[] { (byte)active });          // re-select (reply is the lagged one - ignored)
                    if (Query(OpProfile, null)[4] != active)
                    {
                        Send(Request(OpProfileChange, new byte[] { (byte)active }));
                        Thread.Sleep(100);
                    }
                }
                return r;
            }
        }

        public List<KeyboardEffect> GetProfileEffects(int profile)
        {
            int p;
            return ParseEffects(GetProfileEffectsRaw(profile), out p);
        }

        /// <summary>Writes a profile's effect list (op CB, encoded exactly as LLT's LENOVO_SPECTRUM_EFFECT_DESCRIPTION.ToBytes).</summary>
        public void SetProfileEffects(int profile, IList<KeyboardEffect> effects)
        {
            if (profile < MinProfile || profile > MaxProfile) throw new ArgumentOutOfRangeException("profile", "Profile must be 1-6");
            var bytes = EncodeEffects(profile, effects);
            lock (sync) Send(bytes);
        }

        /// <summary>
        /// Writes back a description previously returned by GetProfileEffectsRaw (e.g. for undo). The reply is re-sent as an
        /// op CB report with the same profile, effects and length byte; the effects are validated by re-encoding first.
        /// </summary>
        public void SetProfileEffectsRaw(byte[] ccReply)
        {
            string why = RestoreProblem(ccReply);
            if (why != null) throw new ArgumentException(why);
            var b = (byte[])ccReply.Clone();
            b[1] = OpEffectChange;
            lock (sync) Send(b);
        }

        /// <summary>True when a GetProfileEffectsRaw reply can be written back by SetProfileEffectsRaw (pure check, sends nothing).</summary>
        public static bool IsRestorable(byte[] ccReply) { return RestoreProblem(ccReply) == null; }

        static string RestoreProblem(byte[] ccReply)
        {
            if (ccReply == null || ccReply.Length != ReportLen || ccReply[0] != 7 || ccReply[1] != OpEffect) return "Not a profile description";
            int profile;
            List<KeyboardEffect> effects;
            byte[] check;
            try
            {
                effects = ParseEffects(ccReply, out profile);
                if (profile < MinProfile || profile > MaxProfile) return "Bad profile in description";
                check = EncodeEffects(profile, effects);
            }
            catch (Exception) { return "Description could not be validated"; }
            for (int i = 3; i < ReportLen; i++) if (check[i] != ccReply[i]) return "Description could not be validated";
            return null;
        }

        /// <summary>Whole keyboard one static colour, written into the active profile (persists in the keyboard).</summary>
        public void SetStaticColor(byte r, byte g, byte b)
        {
            SetEffect(EffectKind.Static, new Rgb(r, g, b), 2);
        }

        public void SetStaticColor(System.Windows.Media.Color c) { SetStaticColor(c.R, c.G, c.B); }

        /// <summary>
        /// Whole-keyboard effect written into the active profile. color: used by Static/Breathing/Wave/ColorChange/Smooth/Rain/Ripple/Typing
        /// (pass null for random colours where allowed; Static requires a colour). speed 1..3. Rainbow kinds ignore the colour.
        /// </summary>
        public void SetEffect(EffectKind kind, Rgb? color, int speed)
        {
            if (speed < MinSpeed || speed > MaxSpeed) speed = 2;
            var e = new KeyboardEffect();
            switch (kind)
            {
                case EffectKind.Static: e.Type = KeyboardEffectType.Always; break;
                case EffectKind.Breathing: e.Type = KeyboardEffectType.ColorPulse; break;
                case EffectKind.Wave: e.Type = KeyboardEffectType.ColorWave; e.Direction = KeyboardDirection.LeftToRight; break;
                case EffectKind.RainbowWave: e.Type = KeyboardEffectType.RainbowWave; e.Direction = KeyboardDirection.LeftToRight; break;
                case EffectKind.RainbowSpiral: e.Type = KeyboardEffectType.RainbowScrew; e.Clockwise = KeyboardClockwise.Clockwise; break;
                case EffectKind.ColorChange: e.Type = KeyboardEffectType.ColorChange; break;
                case EffectKind.Smooth: e.Type = KeyboardEffectType.Smooth; break;
                case EffectKind.Rain: e.Type = KeyboardEffectType.Rain; break;
                case EffectKind.Ripple: e.Type = KeyboardEffectType.Ripple; break;
                case EffectKind.Typing: e.Type = KeyboardEffectType.Type; break;
            }
            bool usesColor = kind != EffectKind.RainbowWave && kind != EffectKind.RainbowSpiral;
            if (kind == EffectKind.Static && !color.HasValue) throw new ArgumentException("Static needs a colour");
            if (usesColor && color.HasValue) e.Colors.Add(color.Value);
            // As LLT Convert(): Always = ColorList, no speed; rainbow kinds = mode None; others = ColorList if a colour is given, else RandomColor.
            e.Speed = kind == EffectKind.Static ? (byte)0 : (byte)speed;
            if (kind == EffectKind.Static) e.ColorMode = 2;
            else if (!usesColor) e.ColorMode = 0;
            else e.ColorMode = (byte)(e.Colors.Count > 0 ? 2 : 1);
            lock (sync)
            {
                e.Keys.AddRange(keyCodes); e.Keys.AddRange(extraKeyCodes);
                int profile = Query(OpProfile, null)[4];
                if (profile < MinProfile || profile > MaxProfile) throw new DeviceException("Keyboard reported an invalid profile");
                Send(EncodeEffects(profile, new[] { e }));
            }
        }

        // ---------------- codec (LLT Native.cs LENOVO_SPECTRUM_EFFECT_DESCRIPTION) ----------------

        /// <summary>Parses a reply to op CC (or an op CB report). Mirrors LLT FromBytes.</summary>
        public static List<KeyboardEffect> ParseEffects(byte[] b, out int profile)
        {
            var list = new List<KeyboardEffect>();
            profile = b[4];
            int i = 7, last = 1;
            while (i + 15 < b.Length)
            {
                int no = b[i];
                if (no < last) break;
                last = no;
                var e = new KeyboardEffect();
                // b[i+1]=06 b[i+2]=01 type 02 speed 03 cw 04 dir 05 mode 06 00
                e.Type = (KeyboardEffectType)b[i + 3];
                e.Speed = b[i + 5];
                e.Clockwise = (KeyboardClockwise)b[i + 7];
                e.Direction = (KeyboardDirection)b[i + 9];
                e.ColorMode = b[i + 11];
                i += 14;
                int nc = b[i++];
                for (int c = 0; c < nc && i + 2 < b.Length; c++, i += 3) e.Colors.Add(new Rgb(b[i], b[i + 1], b[i + 2]));
                if (i >= b.Length) break;
                int nk = b[i++];
                for (int k = 0; k < nk && i + 1 < b.Length; k++, i += 2) e.Keys.Add((ushort)(b[i] | (b[i + 1] << 8)));
                list.Add(e);
            }
            return list;
        }

        /// <summary>Encodes an op CB "effect change" report. Effects with more than 255 keys are split (count is one byte).</summary>
        public static byte[] EncodeEffects(int profile, IList<KeyboardEffect> effects)
        {
            var b = new byte[ReportLen];
            int i = 0;
            b[i++] = 7; b[i++] = OpEffectChange; b[i++] = 0; b[i++] = 3;
            b[i++] = (byte)profile; b[i++] = 1; b[i++] = 1;
            int no = 1;
            foreach (var src in effects)
            {
                var keys = src.Keys.Count == 0 ? new List<ushort> { AllLightsKey } : src.Keys;
                for (int start = 0; start < keys.Count; start += 255)
                {
                    int n = Math.Min(255, keys.Count - start);
                    int need = 15 + 3 * src.Colors.Count + 1 + 2 * n;
                    if (i + need > ReportLen) throw new DeviceException("Too many effects/keys for one keyboard profile");
                    b[i++] = (byte)no++;
                    b[i++] = 6; b[i++] = 1; b[i++] = (byte)src.Type; b[i++] = 2; b[i++] = src.Speed; b[i++] = 3; b[i++] = (byte)src.Clockwise;
                    b[i++] = 4; b[i++] = (byte)src.Direction; b[i++] = 5; b[i++] = src.ColorMode; b[i++] = 6; b[i++] = 0;
                    b[i++] = (byte)src.Colors.Count;
                    foreach (var c in src.Colors) { b[i++] = c.R; b[i++] = c.G; b[i++] = c.B; }
                    b[i++] = (byte)n;
                    for (int k = start; k < start + n; k++) { b[i++] = (byte)(keys[k] & 0xFF); b[i++] = (byte)(keys[k] >> 8); }
                }
            }
            b[2] = (byte)(i % 255);   // LLT writes position % 255 here
            return b;
        }

        public static string Hex(byte[] b, int count)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < count && i < b.Length; i++) sb.Append(b[i].ToString("X2")).Append(i % 32 == 31 ? "\n" : " ");
            return sb.ToString().TrimEnd();
        }

        public void Dispose()
        {
            lock (sync) { if (dev != null) { dev.Dispose(); dev = null; } }
        }
    }
}
