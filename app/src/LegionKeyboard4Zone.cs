// LegionKeyboard4Zone.cs - Lenovo Legion / LOQ / IdeaPad Gaming 4-zone RGB keyboards (ITE, USB 048D:C9xx, 33-byte feature report 0xCC).
// C# 5 / .NET Framework 4.x. Protocol ported from:
//   BartoszCichecki/LenovoLegionToolkit (master):
//     LenovoLegionToolkit.Lib/Native.cs                                   LENOVO_RGB_KEYBOARD_STATE (33 bytes, Pack=1)
//     LenovoLegionToolkit.Lib/Controllers/RGBKeyboardBacklightController.cs  Convert() / CreateOffState() / SendToDevice (HidD_SetFeature)
//     LenovoLegionToolkit.Lib/System/Devices.cs                           GetRGBKeyboard: VID 0x048D, PID & 0xFF00 == 0xC900, FeatureReportByteLength == 0x21
//   4JX/L5P-Keyboard-RGB (main): driver/src/lib.rs                       KNOWN_DEVICE_INFOS (PIDs, usage page 0xFF89 usage 0xCC), build_payload()
//   OpenRGB (gitlab CalcProgrammer1/OpenRGB): Controllers/LenovoControllers/Lenovo4ZoneUSBController/* (same frame), LenovoDevices.h (Spectrum PIDs)
// Frame: [CC 16 effect speed brightness  z1RGB z2RGB z3RGB z4RGB  00 waveLTR waveRTL  00 x13]  (byte 0 = report ID 0xCC).
// The protocol is WRITE-ONLY: none of the sources reads the state back, so this module never sends a GetFeature and only
// remembers what Perifericious itself last wrote (LastSet). Nothing here touches firmware or flash.
// SAFETY: TryOpen never opens a PID that has a Spectrum (960-byte) collection or is a known Spectrum PID, and never sends on open.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    /// <summary>4-zone effects (LLT RGBKeyboardBacklightEffect / L5P BaseEffects). Values are the wire byte 2.</summary>
    public enum FourZoneEffect : byte { Static = 1, Breathing = 3, Wave = 4, Smooth = 6 }

    /// <summary>Wave direction. LeftToRight sets byte 18 (LLT WaveLTR, L5P RightWave); RightToLeft sets byte 19 (LLT WaveRTL, L5P LeftWave).</summary>
    public enum FourZoneDirection : byte { None = 0, LeftToRight = 1, RightToLeft = 2 }

    /// <summary>A 4-zone lighting state as Perifericious last wrote it (the keyboard cannot report its state).</summary>
    public sealed class FourZoneState
    {
        public bool Off;                 // true = the LLT "Off" frame was sent (all zero)
        public FourZoneEffect Effect;
        public int Speed;                // 1..4 (ignored by Static, sent as 0)
        public int Brightness;           // 1 = low, 2 = high
        public Color[] Zones;            // 4 colours, left to right (used by Static and Breathing only)
        public FourZoneDirection Direction;
        public DateTime SetAt;           // local time of the write
        public override string ToString()
        {
            if (Off) return "Off";
            return string.Format(CultureInfo.InvariantCulture, "{0} speed={1} brightness={2} dir={3} zones=[{4}]", Effect, Speed, Brightness, Direction,
                Zones == null ? "" : string.Join(",", Zones.Select(c => string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B)).ToArray()));
        }
    }

    public enum LegionKeyboardFamily { None, Spectrum, FourZone }

    /// <summary>Passive detection across both Legion keyboard families (HID enumeration only, nothing is sent).</summary>
    public static class LegionKeyboards
    {
        /// <summary>Which Legion keyboard family is attached. Spectrum wins when both kinds of collection exist.</summary>
        public static LegionKeyboardFamily DetectFamily()
        {
            if (LegionKeyboard.IsPresent()) return LegionKeyboardFamily.Spectrum;
            if (LegionKeyboard4Zone.IsPresent()) return LegionKeyboardFamily.FourZone;
            return LegionKeyboardFamily.None;
        }

        /// <summary>Catalog entries of both families.</summary>
        public static IEnumerable<SupportedModel> Models
        {
            get { return LegionKeyboard.Models.Concat(LegionKeyboard4Zone.Models); }
        }

        /// <summary>USB product ID from a HID path ("...vid_048d&amp;pid_c988..."), or -1.</summary>
        public static int PidFromPath(string path) { return LegionKeyboard.PidFromPath(path); }
    }

    public sealed class LegionKeyboard4Zone : IDisposable
    {
        public const int Vid = 0x048D;
        public const byte ReportId = 0xCC;
        public const int ReportLen = 0x21;                 // 33, includes the report ID byte (LLT descriptorLength 0x21)
        public const int MinSpeed = 1, MaxSpeed = 4;       // L5P SPEED_RANGE 1..=4; LLT Slowest=1 .. Fastest=4
        public const int MinBrightness = 1, MaxBrightness = 2;   // L5P BRIGHTNESS_RANGE 1..=2; LLT Low=1, High=2
        public const int ZoneCount = 4;

        // L5P-Keyboard-RGB driver/src/lib.rs KNOWN_DEVICE_INFOS (all usage page 0xFF89, usage 0xCC), with its labels.
        // (now the model packs devices\legion-4zone\*.json; used only to try named PIDs first)
        static int[] KnownPids { get { return Models.SelectMany(m => m.Pids).ToArray(); } }
        // Per-key Spectrum PIDs (OpenRGB LenovoDevices.h, Gen7/8/9 = same 07/CB protocol as LLT Spectrum). Never treated as 4-zone.
        // Hard floor kept in code (safety): these can never become 4-zone candidates even if a pack is missing or broken.
        static readonly int[] BuiltInSpectrumPids = { 0xC977, 0xC978, 0xC987, 0xC988, 0xC997, 0xC998 };
        internal static int[] SpectrumPids
        {
            get { return BuiltInSpectrumPids.Concat(LegionKeyboard.Models.SelectMany(m => m.Pids)).Distinct().ToArray(); }
        }

        readonly object sync = new object();
        HidDevice dev;
        FourZoneState last;

        LegionKeyboard4Zone(HidDevice d) { dev = d; }

        public string Kind { get { return "4-zone RGB"; } }
        public string Product { get { var d = dev; return d == null ? null : d.Info.Product; } }
        public int Pid { get { var d = dev; return d == null ? -1 : LegionKeyboards.PidFromPath(d.Info.Path); } }
        /// <summary>Always false: the 4-zone protocol has no read request. Show LastSet as "last set by Perifericious".</summary>
        public bool CanReadState { get { return false; } }
        /// <summary>The state Perifericious last wrote in this session, or null. NOT read from the keyboard.</summary>
        public FourZoneState LastSet { get { lock (sync) return last; } }

        // ---------------- detection (passive) ----------------

        /// <summary>True when a HID collection matches LLT's 4-zone rule and is not a Spectrum keyboard.</summary>
        internal static bool IsCandidate(HidInfo info, ICollection<int> spectrumPidsPresent)
        {
            if (info == null || info.FeatureLen != ReportLen) return false;
            if (info.Path == null || info.Path.IndexOf("vid_048d", StringComparison.OrdinalIgnoreCase) < 0) return false;
            int pid = LegionKeyboards.PidFromPath(info.Path);
            if (pid < 0 || (pid & 0xFF00) != 0xC900) return false;
            if (SpectrumPids.Contains(pid) || spectrumPidsPresent.Contains(pid)) return false;
            // L5P additionally requires usage page 0xFF89 / usage 0xCC on Windows; accept LLT's rule but reject other vendor pages.
            if (info.UsagePage != 0 && info.UsagePage != 0xFF89) return false;
            return true;
        }

        static List<HidInfo> Candidates()
        {
            List<HidInfo> all;
            try { all = Hid.Find("vid_048d", "pid_c9"); } catch { return new List<HidInfo>(); }
            var spectrum = new HashSet<int>(all.Where(i => i.FeatureLen == 960).Select(i => LegionKeyboards.PidFromPath(i.Path)));
            // known PIDs first
            return all.Where(i => IsCandidate(i, spectrum))
                      .OrderBy(i => KnownPids.Contains(LegionKeyboards.PidFromPath(i.Path)) ? 0 : 1).ToList();
        }

        /// <summary>Passive: a 4-zone keyboard collection is present (nothing is opened or sent).</summary>
        public static bool IsPresent() { return Candidates().Count > 0; }

        /// <summary>Opens the 4-zone keyboard, or null. Sends nothing (the device state is left untouched).</summary>
        public static LegionKeyboard4Zone TryOpen()
        {
            foreach (var info in Candidates())
            {
                var d = HidDevice.Open(info);
                if (d != null) return new LegionKeyboard4Zone(d);
            }
            return null;
        }

        // ---------------- codec ----------------

        /// <summary>
        /// Encodes one 33-byte frame exactly as LLT RGBKeyboardBacklightController.Convert(): zones default FF FF FF and are only
        /// filled for Static/Breathing; speed is 0 for Static; wave direction in bytes 18 (LTR) / 19 (RTL).
        /// </summary>
        public static byte[] EncodeState(FourZoneEffect effect, int speed, int brightness, Color[] zones, FourZoneDirection direction)
        {
            if (!Enum.IsDefined(typeof(FourZoneEffect), effect)) throw new ArgumentOutOfRangeException("effect");
            if (brightness < MinBrightness || brightness > MaxBrightness) throw new ArgumentOutOfRangeException("brightness", "Brightness must be 1 (low) or 2 (high)");
            if (effect != FourZoneEffect.Static && (speed < MinSpeed || speed > MaxSpeed)) throw new ArgumentOutOfRangeException("speed", "Speed must be 1-4");
            bool usesZones = effect == FourZoneEffect.Static || effect == FourZoneEffect.Breathing;
            if (usesZones && (zones == null || zones.Length != ZoneCount)) throw new ArgumentException("Four zone colours are needed", "zones");
            if (effect == FourZoneEffect.Wave && direction == FourZoneDirection.None) direction = FourZoneDirection.LeftToRight;

            var b = new byte[ReportLen];
            b[0] = ReportId; b[1] = 0x16;
            b[2] = (byte)effect;
            b[3] = effect == FourZoneEffect.Static ? (byte)0 : (byte)speed;
            b[4] = (byte)brightness;
            for (int z = 0; z < ZoneCount; z++)
            {
                int o = 5 + 3 * z;
                if (usesZones) { b[o] = zones[z].R; b[o + 1] = zones[z].G; b[o + 2] = zones[z].B; }
                else { b[o] = 0xFF; b[o + 1] = 0xFF; b[o + 2] = 0xFF; }
            }
            b[17] = 0;   // Padding
            b[18] = (byte)(effect == FourZoneEffect.Wave && direction == FourZoneDirection.LeftToRight ? 1 : 0);
            b[19] = (byte)(effect == FourZoneEffect.Wave && direction == FourZoneDirection.RightToLeft ? 1 : 0);
            return b;   // bytes 20..32 Unused = 0
        }

        /// <summary>LLT CreateOffState(): CC 16 followed by 31 zero bytes (effect 0, brightness 0).</summary>
        public static byte[] EncodeOff()
        {
            var b = new byte[ReportLen];
            b[0] = ReportId; b[1] = 0x16;
            return b;
        }

        // ---------------- device ----------------

        void Send(byte[] frame)
        {
            if (dev == null) throw new DeviceException("Keyboard connection is closed");
            if (!dev.SetFeature(frame)) throw new DeviceException("Keyboard lighting did not respond - it may be in use by Lenovo Vantage");
        }

        /// <summary>
        /// Sets the whole keyboard. effect Static/Breathing use the 4 zone colours (left to right); Wave/Smooth ignore them.
        /// speed 1..4 (ignored by Static), brightness 1 (low) / 2 (high), direction only for Wave (None = left to right).
        /// </summary>
        public void SetState(FourZoneEffect effect, int speed, int brightness, Color[] zones, FourZoneDirection direction)
        {
            var frame = EncodeState(effect, speed, brightness, zones, direction);   // validates
            lock (sync)
            {
                Send(frame);
                last = new FourZoneState
                {
                    Effect = effect, Speed = effect == FourZoneEffect.Static ? 0 : speed, Brightness = brightness,
                    Zones = zones == null ? null : (Color[])zones.Clone(),
                    Direction = effect == FourZoneEffect.Wave ? (direction == FourZoneDirection.None ? FourZoneDirection.LeftToRight : direction) : FourZoneDirection.None,
                    SetAt = DateTime.Now
                };
            }
        }

        /// <summary>One static colour on all four zones.</summary>
        public void SetStaticColor(Color c, int brightness)
        {
            SetState(FourZoneEffect.Static, MinSpeed, brightness, new[] { c, c, c, c }, FourZoneDirection.None);
        }

        /// <summary>Backlight off (LLT "Off" preset frame).</summary>
        public void Off()
        {
            lock (sync)
            {
                Send(EncodeOff());
                last = new FourZoneState { Off = true, SetAt = DateTime.Now };
            }
        }

        /// <summary>Re-sends the last state written by Perifericious (e.g. to undo Off). False when nothing was set yet.</summary>
        public bool ReapplyLast()
        {
            FourZoneState s = LastSet;
            if (s == null) return false;
            if (s.Off) Off();
            else SetState(s.Effect, s.Effect == FourZoneEffect.Static ? MinSpeed : s.Speed, s.Brightness, s.Zones, s.Direction);
            return true;
        }

        public void Dispose()
        {
            lock (sync) { if (dev != null) { dev.Dispose(); dev = null; } }
        }

        // ---------------- catalog ----------------

        const string Src4 = "LenovoLegionToolkit Lib/Controllers/RGBKeyboardBacklightController.cs + Native.cs; L5P-Keyboard-RGB driver/src/lib.rs";
        const string Caps4 = "4-zone RGB: static, breathing, wave (L/R), smooth; speed 1-4; brightness low/high; off. Write-only (no read-back)";

        static SupportedModel M(string name, int pid)
        {
            return new SupportedModel
            {
                Vendor = "Lenovo", Name = name, Kind = DeviceKind.Keyboard, Vid = Vid, Pids = new[] { pid }, Module = "legion-4zone",
                VerifiedOnHardware = false, Capabilities = Caps4, Source = Src4
            };
        }

        /// <summary>Driver / model-pack family id.</summary>
        public const string DriverId = "legion-4zone";

        static readonly object modelSync = new object();
        static List<SupportedModel> models;

        /// <summary>4-zone models: model packs devices\legion-4zone\*.json (PIDs and labels from L5P-Keyboard-RGB
        /// KNOWN_DEVICE_INFOS). None tested on hardware by Perifericious.</summary>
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

        /// <summary>Validates one pack entry ("pids": 048D:C9xx, never a Spectrum PID) into a catalog entry.</summary>
        public static SupportedModel FromPack(PackEntry e)
        {
            e.AllowOnly("pids");
            var m = e.NewModel(DeviceKind.Keyboard, DriverId);
            if (m.Vid != Vid) throw new PackException("\"vid\" must be 0x048D for Legion keyboards");
            if (m.Kind != DeviceKind.Keyboard) throw new PackException("the legion-4zone driver only drives keyboards");
            var pids = e.Ints("pids");
            if (pids == null || pids.Length == 0) throw new PackException("missing \"pids\"");
            var spectrum = SpectrumPids;
            foreach (var p in pids)
            {
                if ((p & 0xFF00) != 0xC900) throw new PackException(string.Format("PID 0x{0:X4} is outside LLT's 4-zone range (0xC9xx)", p));
                if (spectrum.Contains(p)) throw new PackException(string.Format("PID 0x{0:X4} is a Spectrum per-key keyboard", p));
            }
            m.Pids = pids.Distinct().ToArray();
            if (string.IsNullOrEmpty(m.Capabilities)) m.Capabilities = Caps4;
            if (string.IsNullOrEmpty(m.Source)) m.Source = Src4;
            return m;
        }

        /// <summary>Catalog entry for a 4-zone keyboard whose PID no pack names.</summary>
        public static SupportedModel UnlistedModel(int pid)
        {
            var m = M(string.Format("Legion 4-zone keyboard (048D:{0:X4}, not in the catalog)", pid), pid);
            m.Driver = DriverId;
            return m;
        }

        /// <summary>Opens one candidate collection (sends nothing).</summary>
        public static LegionKeyboard4Zone Open(HidInfo info)
        {
            var d = HidDevice.Open(info);
            return d == null ? null : new LegionKeyboard4Zone(d);
        }
    }
}
