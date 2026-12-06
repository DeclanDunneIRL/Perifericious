// HeadsetsCommon.cs - catalog, discovery and shared plumbing for non-Corsair headsets ported from HeadsetControl (C# 5).
//
// Reference: Sapd/HeadsetControl @ beab03c6f762da875bc312ff2e5d1e667d1ed56e (2026-12-01)
//   lib/device_registry.cpp            - which device classes exist
//   lib/devices/*.hpp                  - per-device frames (cited in each Headsets<Vendor>.cs)
//   lib/devices/device_utils.hpp       - map(), mapSidetoneToDiscrete<N>()
//   lib/utility.cpp                    - spline_battery_level()
//   lib/hid_utility.cpp get_hid_path() - collection selection (usage page/usage first, then interface number)
//   README.md device table             - capability matrix
//
// Transport semantics are kept identical to hidapi on Windows, which HeadsetControl uses:
//   write : byte 0 is the report ID, the buffer is zero-padded to the collection's output report length.
//   read  : if the report ID byte is 0 it is stripped (hidapi does this), and at most maxLen bytes are returned.
// Safety: discovery is HID enumeration only (no traffic). Matching is by exact VID + PID; the Corsair (1B1C),
// Lenovo/ITE keyboard (048D) and any Logitech receiver (046D:C5xx, e.g. the LIGHTSPEED C53F) can never be opened.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows.Media;

namespace Perifericious
{
    /// <summary>Protocol family = one port of one HeadsetControl device class.</summary>
    public enum HcFamily
    {
        SsArctis1, SsArctis7, SsArctis9, SsArctisProWireless, SsNovaProWireless, SsNova3, SsNova7, SsNova7P,
        SsArctis7Plus, SsNova5, SsNova3P, SsNovaProOmni,
        HxCloudAlphaWireless, HxCloudAlpha2Wireless, HxCloud2Wireless, HxCloud2WirelessKingston, HxCloudFlight, HxCloud3,
        LgG533, LgG535, LgG633, LgGPro, LgG432, LgG930,
        RcEloAir, RcEloUsb
    }

    /// <summary>Which HID collection of the device to talk to (HeadsetControl getCapabilityDetail()).</summary>
    public sealed class HcSel
    {
        public int UsagePage, Usage;   // both non-zero: match these first (like get_hid_path)
        public int Interface;          // > 0: USB interface number (path "&mi_XX"); 0 = any
        public int MinOut, MinFeature; // preferred minimum report lengths when several collections qualify
        public bool Feature;           // the family talks through feature reports
        public override string ToString()
        {
            return string.Format("usage {0:X4}:{1:X4} if {2}", UsagePage, Usage, Interface);
        }
    }

    /// <summary>One catalog row. Info is what the UI shows; the rest drives the protocol code.</summary>
    public sealed class HcModel : IHostEqSource
    {
        public SupportedModel Info;
        public HcFamily Family;
        public HcSel Main;
        public HcSel SidetoneSel;      // null = same collection as Main
        public HeadsetCaps Caps;
        public string Route;           // "Wireless" or "USB cable"
        public int SidetoneSteps;      // number of distinct device sidetone values incl. off (2 = on/off only)
        public bool SidetoneReadable;  // ReadStatus fills SidetoneKnown
        public string Notes;           // caveats for docs/UI tooltips
        public int[] BatteryStepsPids = new int[0];   // Nova 7 family: PIDs that report battery as 0-4 steps ("battery_steps_pids")
        public bool SidetoneSave;      // Nova 7 family: send the 00 09 save frame after sidetone ("sidetone_save")
        public string EqDevice;        // Windows playback device name for the host EQ ("eq_device"); null = no EQ card
        public string EqDeviceName { get { return EqDevice; } }
        public override string ToString() { return Info.ToString(); }
    }

    /// <summary>I/O seam: the real implementation wraps HidDevice; tests use a recording fake.</summary>
    public interface IHcIo : IDisposable
    {
        void Flush();
        bool Write(byte[] frame);                 // frame[0] = report ID
        byte[] Read(int timeoutMs, int maxLen);   // hidapi-normalised input report, null on timeout
        bool SetFeature(byte[] frame);
        byte[] GetFeature(byte reportId);         // full buffer, [0] = report ID; null on failure
        int OutputLength { get; }
    }

    sealed class HcHidIo : IHcIo
    {
        readonly HidDevice dev;
        public HcHidIo(HidDevice d) { dev = d; }
        public int OutputLength { get { return dev.Info.OutputLen; } }
        public void Flush() { dev.Flush(); }
        public bool Write(byte[] frame) { return dev.Write(frame); }
        public byte[] Read(int timeoutMs, int maxLen) { return Hc.HidapiNormalize(dev.Read(timeoutMs), maxLen); }
        public bool SetFeature(byte[] frame) { return dev.SetFeature(frame); }
        public byte[] GetFeature(byte reportId) { return dev.GetFeature(reportId); }
        public void Dispose() { dev.Dispose(); }
    }

    /// <summary>Arithmetic helpers ported 1:1 from HeadsetControl so frames match byte-for-byte.</summary>
    public static class Hc
    {
        /// <summary>device_utils.hpp map(): clamp to the input range, then out_min + (v - in_min) * out_range / in_range (C++ truncation).</summary>
        public static int Map(int value, int inMin, int inMax, int outMin, int outMax)
        {
            if (inMax == inMin) return outMin;
            int v = Math.Max(inMin, Math.Min(inMax, value));
            long r = (long)(v - inMin) * (outMax - outMin) / (inMax - inMin);
            return (int)(outMin + r);
        }

        /// <summary>map&lt;uint8_t&gt;(): same, result truncated to a byte.</summary>
        public static byte MapU8(int value, int inMin, int inMax, int outMin, int outMax)
        {
            return unchecked((byte)Map(value, inMin, inMax, outMin, outMax));
        }

        /// <summary>device_utils.hpp mapSidetoneToDiscrete&lt;N&gt;().</summary>
        public static byte Discrete(int n, int level)
        {
            if (level == 0) return 0;
            int step = (byte)(128 / n);
            for (int i = 1; i < n; i++) if (level < step * i) return (byte)(i - 1);
            return (byte)(n - 1);
        }

        /// <summary>utility.cpp spline_battery_level() (float maths, explicit float rounding at each step).</summary>
        public static int Spline(int[] percentages, int[] voltages, int voltage)
        {
            int size = Math.Min(percentages.Length, voltages.Length), percent = 0;
            for (int i = 0; i < size; i++)
            {
                if (voltage >= voltages[i]) { percent = percentages[i]; break; }
                if (i < size - 1 && voltage >= voltages[i + 1])
                {
                    int diff = voltages[i] - voltages[i + 1];
                    if (diff == 0) percent = percentages[i + 1];
                    else
                    {
                        float fraction = (float)((float)(voltage - voltages[i + 1]) / (float)diff);
                        percent = percentages[i + 1] + (int)(float)(fraction * (float)(percentages[i] - percentages[i + 1]));
                    }
                    break;
                }
            }
            return percent;
        }

        /// <summary>Perifericious percent (0-100) -> HeadsetControl sidetone level (0-128), rounded.</summary>
        public static int PercentToLevel(int percent) { return (Math.Max(0, Math.Min(100, percent)) * 128 + 50) / 100; }

        /// <summary>HeadsetControl level (0-128) -> percent, rounded.</summary>
        public static int LevelToPercent(int level) { return (Math.Max(0, Math.Min(128, level)) * 100 + 64) / 128; }

        /// <summary>Zero-padded copy of the given bytes (HeadsetControl's std::array&lt;uint8_t, N&gt; { ... }).</summary>
        public static byte[] Frame(int length, params int[] bytes)
        {
            var f = new byte[Math.Max(length, bytes.Length)];
            for (int i = 0; i < bytes.Length; i++) f[i] = (byte)bytes[i];
            return f;
        }

        /// <summary>hidapi (Windows) hid_read semantics on a raw Windows input report (raw[0] = report ID).</summary>
        public static byte[] HidapiNormalize(byte[] raw, int maxLen)
        {
            if (raw == null) return null;
            int skip = raw.Length > 0 && raw[0] == 0 ? 1 : 0;
            int n = Math.Min(raw.Length - skip, maxLen);
            var r = new byte[Math.Max(0, n)];
            Array.Copy(raw, skip, r, 0, r.Length);
            return r;
        }

        public static string Hex(byte[] b, int n = -1)
        {
            if (b == null) return "(null)";
            if (n < 0 || n > b.Length) n = b.Length;
            return string.Join(" ", b.Take(n).Select(x => x.ToString("X2")));
        }
    }

    /// <summary>Base for every ported headset: locking, capability checks, collection handling.</summary>
    public abstract class HcHeadset : IHeadset
    {
        protected readonly object Sync = new object();
        internal readonly HcModel Def;
        internal readonly int Pid;
        internal IHcIo Io;                       // main collection
        IHcIo sideIo;
        readonly Func<IHcIo> sideOpener;         // opens the sidetone collection on demand (null = use Io)
        bool disposed;
        protected const int Timeout = 2000;      // HeadsetControl default is 5000 ms; 2 s keeps the UI responsive

        protected HcHeadset(HcModel def, int pid, IHcIo io, Func<IHcIo> sidetoneOpener)
        {
            Def = def; Pid = pid; Io = io; sideOpener = sidetoneOpener;
        }

        public SupportedModel Model { get { return Def.Info; } }
        public HeadsetCaps Caps { get { return Def.Caps; } }
        public string Route { get { return Def.Route; } }
        /// <summary>USB product ID that was matched (several share one catalog entry).</summary>
        public int ProductId { get { return Pid; } }
        /// <summary>Distinct sidetone settings incl. off (2 = on/off only). The slider should snap accordingly.</summary>
        public int SidetoneSteps { get { return Def.SidetoneSteps; } }
        /// <summary>Lighting is on/off only on every ported model: SetLighting turns it on when any colour is non-black and brightness &gt; 0.</summary>
        public bool LightingOnOffOnly { get { return true; } }

        public HeadsetStatus ReadStatus()
        {
            lock (Sync)
            {
                CheckOpen();
                var s = new HeadsetStatus { Route = Def.Route, Firmware = "n/a" };
                ReadInto(s);
                return s;
            }
        }

        public void SetSidetone(int percent)
        {
            if (!Caps.Sidetone) throw new NotSupportedException(Model + " has no sidetone control");
            if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException("percent");
            lock (Sync) { CheckOpen(); DoSidetone(percent); }
        }

        public void SetAutoOff(int minutes)
        {
            if (!Caps.AutoOff) throw new NotSupportedException(Model + " has no auto-off setting");
            if (minutes < 0 || minutes > 255) throw new ArgumentOutOfRangeException("minutes");
            lock (Sync) { CheckOpen(); DoAutoOff(minutes); }
        }

        public void SetLighting(Color[] zoneColors, int brightness)
        {
            if (!Caps.Lighting) throw new NotSupportedException(Model + " has no lighting control");
            bool on = brightness > 0 && zoneColors != null && zoneColors.Any(c => (c.R | c.G | c.B) != 0);
            lock (Sync) { CheckOpen(); DoLights(on); }
        }

        /// <summary>No-op on models with on/off lights (the state is stored in the headset; there is no host mode to leave).</summary>
        public void ReleaseLighting()
        {
            if (!Caps.Lighting) throw new NotSupportedException(Model + " has no lighting control");
        }

        protected abstract void ReadInto(HeadsetStatus s);
        protected virtual void DoSidetone(int percent) { throw new NotSupportedException(); }
        protected virtual void DoAutoOff(int minutes) { throw new NotSupportedException(); }
        protected virtual void DoLights(bool on) { throw new NotSupportedException(); }

        // ------------------------------------------------------------------ I/O helpers
        protected IHcIo SideIo
        {
            get
            {
                if (sideIo == null)
                {
                    sideIo = sideOpener == null ? Io : sideOpener();
                    if (sideIo == null) throw new DeviceException("Headset sidetone interface is not available");
                }
                return sideIo;
            }
        }

        protected static void Send(IHcIo io, byte[] frame)
        {
            if (!io.Write(frame)) throw new DeviceException("Headset did not accept the command (unplugged?)");
        }

        protected static void SendFeature(IHcIo io, byte[] frame)
        {
            if (!io.SetFeature(frame)) throw new DeviceException("Headset did not accept the command (unplugged?)");
        }

        /// <summary>Flush, write, read one report (hidapi-normalised, at most maxLen bytes). Null on timeout.</summary>
        protected static byte[] Request(IHcIo io, byte[] frame, int maxLen, int timeoutMs)
        {
            io.Flush();
            Send(io, frame);
            return io.Read(timeoutMs, maxLen);
        }

        protected static DeviceException Offline() { return new DeviceException("Headset is off or out of range - turn it on"); }
        protected static DeviceException NoAnswer() { return new DeviceException("Headset is not answering"); }
        protected static DeviceException BadReply() { return new DeviceException("Headset sent an unexpected reply"); }

        protected static void SetBattery(HeadsetStatus s, int percent)
        {
            s.BatteryPercent = Math.Max(0, Math.Min(100, percent)); s.BatteryKnown = true;
        }

        protected static void Sleep(int ms) { System.Threading.Thread.Sleep(ms); }

        void CheckOpen() { if (disposed) throw new DeviceException("Headset connection is closed"); }

        public void Dispose()
        {
            lock (Sync)
            {
                if (disposed) return;
                disposed = true;
                if (sideIo != null && !ReferenceEquals(sideIo, Io)) sideIo.Dispose();
                if (Io != null) Io.Dispose();
            }
        }
    }

    /// <summary>Public entry point: catalog + discovery for the HeadsetControl ports (SteelSeries, HyperX, Logitech, ROCCAT).</summary>
    public static class OtherHeadsets
    {
        static List<HcModel> catalog;
        static readonly object catalogSync = new object();

        /// <summary>The data table (one row per catalog entry). Built once.</summary>
        public static IList<HcModel> Catalog
        {
            get { lock (catalogSync) { if (catalog == null) catalog = BuildCatalog(); return catalog.AsReadOnly(); } }
        }

        /// <summary>Catalog entries for the UI / README. None is verified on hardware.</summary>
        public static IEnumerable<SupportedModel> Models { get { return Catalog.Select(m => m.Info); } }

        /// <summary>True for VID/PIDs this module must never open (other agents' devices and Logitech receivers).</summary>
        public static bool IsForbidden(int vid, int pid)
        {
            if (vid == 0x1B1C) return true;                               // Corsair: owned by CorsairVoid.cs
            if (vid == 0x048D) return true;                               // ITE (Lenovo Legion keyboard)
            if (vid == 0x046D && (pid & 0xFF00) == 0xC500) return true;   // Logitech Unifying/LIGHTSPEED/Bolt receivers (C53F = the G305's)
            if (vid == 0x046D && (pid & 0xF000) == 0xC000) return true;   // Logitech mice/keyboards (Cxxx), never a headset here
            return false;
        }

        static string PathFragment(int vid) { return "vid_" + vid.ToString("x4"); }

        /// <summary>Picks the collection like HeadsetControl's get_hid_path(): usage page/usage first, then interface number.</summary>
        public static HidInfo SelectCollection(IList<HidInfo> all, HcSel sel)
        {
            if (all == null || all.Count == 0) return null;
            List<HidInfo> c = null;
            if (sel.UsagePage != 0 && sel.Usage != 0)
                c = all.Where(i => i.UsagePage == sel.UsagePage && i.Usage == sel.Usage).ToList();
            if (c == null || c.Count == 0)
            {
                if (sel.Interface > 0)
                {
                    string mi = "&mi_" + sel.Interface.ToString("x2");
                    c = all.Where(i => i.Path.Contains(mi)).ToList();
                }
                else
                {
                    // interface 0 = "first collection" in HeadsetControl; on Windows only a vendor collection can take
                    // these vendor reports, so prefer those, then anything with output/feature reports.
                    c = all.Where(i => i.UsagePage >= 0xFF00).ToList();
                    if (c.Count == 0) c = all.ToList();
                }
            }
            if (c.Count == 0) return null;
            Func<HidInfo, bool> fits = i => sel.Feature ? i.FeatureLen >= Math.Max(1, sel.MinFeature) : i.OutputLen >= Math.Max(1, sel.MinOut);
            return c.FirstOrDefault(fits) ?? c[0];
        }

        static HcHeadset Create(HcModel m, int pid, IHcIo io, Func<IHcIo> side)
        {
            switch (m.Family)
            {
                case HcFamily.HxCloudAlphaWireless: case HcFamily.HxCloudAlpha2Wireless: case HcFamily.HxCloud2Wireless:
                case HcFamily.HxCloud2WirelessKingston: case HcFamily.HxCloudFlight: case HcFamily.HxCloud3:
                    return new HyperXHeadset(m, pid, io);
                case HcFamily.LgG533: case HcFamily.LgG535: case HcFamily.LgG633: case HcFamily.LgGPro:
                case HcFamily.LgG432: case HcFamily.LgG930:
                    return new LogitechHeadset(m, pid, io, side);
                case HcFamily.RcEloAir: case HcFamily.RcEloUsb:
                    return new RoccatHeadset(m, pid, io);
                default:
                    return new SteelSeriesHeadset(m, pid, io);
            }
        }

        /// <summary>Test seam: builds the protocol object on top of fake I/O. Never touches hardware.</summary>
        public static HcHeadset CreateForTest(HcModel m, int pid, IHcIo io, IHcIo sidetoneIo)
        {
            return Create(m, pid, io, sidetoneIo == null ? (Func<IHcIo>)null : () => sidetoneIo);
        }

        /// <summary>Passive detection: catalog entries whose USB device is present (HID enumeration only, no traffic).</summary>
        public static List<KeyValuePair<HcModel, HidInfo>> Detect()
        {
            var found = new List<KeyValuePair<HcModel, HidInfo>>();
            // One enumeration per catalog vendor ID (5 in total). For VID 046D only the exact headset PIDs are described,
            // so the user's LIGHTSPEED receiver is never even queried for its caps.
            foreach (var vid in Catalog.Select(m => m.Info.Vid).Distinct())
            {
                var pids = Catalog.Where(m => m.Info.Vid == vid).SelectMany(m => m.Info.Pids).Where(p => !IsForbidden(vid, p)).ToList();
                List<HidInfo> present = new List<HidInfo>();
                try
                {
                    if (vid == 0x046D)
                        foreach (var p in pids) present.AddRange(Hid.Find(PathFragment(vid), "pid_" + p.ToString("x4")));
                    else present = Hid.Find(PathFragment(vid));
                }
                catch { continue; }
                foreach (var m in Catalog.Where(x => x.Info.Vid == vid))
                    foreach (var pid in m.Info.Pids)
                    {
                        if (IsForbidden(vid, pid)) continue;
                        string frag = "pid_" + pid.ToString("x4");
                        var info = SelectCollection(present.Where(i => i.Path.Contains(frag)).ToList(), m.Main);
                        if (info != null) found.Add(new KeyValuePair<HcModel, HidInfo>(m, info));
                    }
            }
            return found;
        }

        /// <summary>Opens every present supported headset (enumeration + handle open, no reports sent).</summary>
        public static List<IHeadset> OpenAll()
        {
            var list = new List<IHeadset>();
            foreach (var kv in Detect())
            {
                var h = Open(kv.Key, kv.Value);
                if (h != null) list.Add(h);
            }
            return list;
        }

        /// <summary>Opens one detected collection (handle open only, no report sent). Null when it cannot be opened.</summary>
        public static HcHeadset Open(HcModel m, HidInfo info)
        {
            int pid = PidOf(info.Path);
            if (pid < 0 || IsForbidden(m.Info.Vid, pid) || !m.Info.Pids.Contains(pid)) return null;
            var dev = HidDevice.Open(info);
            if (dev == null) return null;
            Func<IHcIo> side = null;
            if (m.SidetoneSel != null)
            {
                var sel = m.SidetoneSel; int vid = m.Info.Vid; int p = pid;
                side = () =>
                {
                    var si = SelectCollection(Hid.Find(PathFragment(vid), "pid_" + p.ToString("x4")), sel);
                    var sd = si == null ? null : HidDevice.Open(si);
                    return sd == null ? null : (IHcIo)new HcHidIo(sd);
                };
            }
            return Create(m, pid, new HcHidIo(dev), side);
        }

        static int PidOf(string path)
        {
            int i = path.IndexOf("pid_", StringComparison.Ordinal);
            if (i < 0 || i + 8 > path.Length) return -1;
            int v;
            return int.TryParse(path.Substring(i + 4, 4), System.Globalization.NumberStyles.HexNumber, null, out v) ? v : -1;
        }

        // ------------------------------------------------------------------ the table
        static readonly int[] DefaultChoices = { 0, 5, 10, 15, 30, 60, 90 };

        static HcSel Usage(int page, int usage, int iface, int minOut) { return new HcSel { UsagePage = page, Usage = usage, Interface = iface, MinOut = minOut }; }
        static HcSel Iface(int iface, int minOut) { return new HcSel { Interface = iface, MinOut = minOut }; }

        /// <summary>caps letters: b=battery c=charging s=sidetone a=auto-off m=chat-mix l=lights</summary>
        static HcModel M(string vendor, string name, int vid, int[] pids, HcFamily fam, string route, HcSel sel,
                         string caps, int sidetoneSteps, int[] autoOff, string source, string notes)
        {
            var hc = new HeadsetCaps
            {
                Battery = caps.Contains('b'), Charging = caps.Contains('c'), Sidetone = caps.Contains('s'),
                AutoOff = caps.Contains('a'), ChatMix = caps.Contains('m'), Lighting = caps.Contains('l'),
                MicState = false, Firmware = false, Eq = false,
                AutoOffChoices = caps.Contains('a') ? (autoOff ?? DefaultChoices) : null,
                LightingZones = caps.Contains('l') ? new[] { "Lights" } : null
            };
            var parts = new List<string>();
            if (hc.Battery) parts.Add(hc.Charging ? "battery (+charging)" : "battery");
            if (hc.Sidetone) parts.Add(sidetoneSteps == 2 ? "sidetone (on/off)" : "sidetone (" + (sidetoneSteps - 1) + " steps)");
            if (hc.AutoOff) parts.Add("auto-off");
            if (hc.ChatMix) parts.Add("chat-mix");
            if (hc.Lighting) parts.Add("lights (on/off)");
            return new HcModel
            {
                Info = new SupportedModel
                {
                    Vendor = vendor, Name = name, Kind = DeviceKind.Headset, Vid = vid, Pids = pids, Module = "headsetcontrol",
                    VerifiedOnHardware = false, Capabilities = string.Join(", ", parts),
                    Source = "Sapd/HeadsetControl lib/devices/" + source
                },
                Family = fam, Main = sel, Caps = hc, Route = route, SidetoneSteps = sidetoneSteps, Notes = notes
            };
        }

        // ------------------------------------------------------------------ model packs
        // The table is data: devices\hc-steelseries, hc-hyperx, hc-logitech, hc-roccat (*.json). A pack row names the
        // HeadsetControl device class ("protocol") and may only enable capabilities that class implements (FamilyCaps).

        /// <summary>Model-pack driver ids, one per vendor group of HeadsetControl device classes.</summary>
        public static readonly string[] DriverIds = { "hc-steelseries", "hc-hyperx", "hc-logitech", "hc-roccat" };

        /// <summary>Driver id that owns a protocol family.</summary>
        public static string DriverIdOf(HcFamily f)
        {
            string n = f.ToString();
            if (n.StartsWith("Ss")) return "hc-steelseries";
            if (n.StartsWith("Hx")) return "hc-hyperx";
            if (n.StartsWith("Lg")) return "hc-logitech";
            return "hc-roccat";
        }

        /// <summary>Capabilities each ported device class implements (b=battery c=charging s=sidetone a=auto-off m=chat-mix l=lights).</summary>
        public static readonly Dictionary<HcFamily, string> FamilyCaps = new Dictionary<HcFamily, string>
        {
            { HcFamily.SsArctis1, "bsa" }, { HcFamily.SsArctis7, "bsaml" }, { HcFamily.SsArctis9, "bcsam" }, { HcFamily.SsArctisProWireless, "bsa" },
            { HcFamily.SsNovaProWireless, "bcsal" }, { HcFamily.SsNova3, "s" }, { HcFamily.SsNova7, "bcsam" }, { HcFamily.SsNova7P, "bc" },
            { HcFamily.SsArctis7Plus, "bcsam" }, { HcFamily.SsNova5, "bcsam" }, { HcFamily.SsNova3P, "bcsa" }, { HcFamily.SsNovaProOmni, "bcs" },
            { HcFamily.HxCloudAlphaWireless, "bcsa" }, { HcFamily.HxCloudAlpha2Wireless, "bcsm" }, { HcFamily.HxCloud2Wireless, "bca" },
            { HcFamily.HxCloud2WirelessKingston, "bcsa" }, { HcFamily.HxCloudFlight, "bc" }, { HcFamily.HxCloud3, "s" },
            { HcFamily.LgG533, "bcsa" }, { HcFamily.LgG535, "bcsa" }, { HcFamily.LgG633, "bcsl" }, { HcFamily.LgGPro, "bcsa" },
            { HcFamily.LgG432, "s" }, { HcFamily.LgG930, "bs" }, { HcFamily.RcEloAir, "al" }, { HcFamily.RcEloUsb, "l" }
        };

        /// <summary>Families whose port can read sidetone back (pack key "sidetone_readable").</summary>
        static readonly HcFamily[] SidetoneReadableFamilies = { HcFamily.SsNova7, HcFamily.SsNova5, HcFamily.HxCloudAlpha2Wireless };

        public static readonly string[] PackKeys =
            { "pids", "protocol", "route", "collection", "sidetone_collection", "caps", "sidetone_steps", "auto_off_choices", "sidetone_readable",
              "battery_steps_pids", "sidetone_save", "eq_device" };

        /// <summary>USB vendor IDs each HeadsetControl driver may describe (a pack row with another VID is rejected, so an
        /// hc-* pack can never point the port at another vendor's device).</summary>
        public static readonly Dictionary<string, int[]> DriverVids = new Dictionary<string, int[]>
        {
            { "hc-steelseries", new[] { 0x1038 } },          // SteelSeries
            { "hc-hyperx", new[] { 0x0951, 0x03F0 } },        // Kingston (HyperX), HP (HyperX after 2021)
            { "hc-logitech", new[] { 0x046D } },              // Logitech
            { "hc-roccat", new[] { 0x1E7D } }                 // ROCCAT
        };

        static readonly Dictionary<string, char> CapLetters = new Dictionary<string, char>
            { { "battery", 'b' }, { "charging", 'c' }, { "sidetone", 's' }, { "auto-off", 'a' }, { "chat-mix", 'm' }, { "lights", 'l' } };

        static HcSel SelFromPack(Dictionary<string, object> o, string key)
        {
            if (o == null) return null;
            var allowed = new[] { "usage_page", "usage", "interface", "min_out", "min_feature", "feature" };
            foreach (var k in o.Keys) if (!allowed.Contains(k)) throw new PackException("\"" + key + "\": unknown key \"" + k + "\"");
            Func<string, int> n = k => Json.Get(o, k) == null ? 0 : Json.Int(Json.Get(o, k));
            var s = new HcSel { UsagePage = n("usage_page"), Usage = n("usage"), Interface = n("interface"), MinOut = n("min_out"), MinFeature = n("min_feature") };
            var f = Json.Get(o, "feature");
            if (f != null && !(f is bool)) throw new PackException("\"" + key + ".feature\" must be true or false");
            s.Feature = f != null && (bool)f;
            if (s.UsagePage < 0 || s.UsagePage > 0xFFFF || s.Usage < 0 || s.Usage > 0xFFFF || s.Interface < 0 || s.Interface > 31
                || s.MinOut < 0 || s.MinOut > 1024 || s.MinFeature < 0 || s.MinFeature > 1024)
                throw new PackException("\"" + key + "\" has a value out of range");
            return s;
        }

        /// <summary>Validates one pack entry of the given driver and builds its catalog row.</summary>
        public static HcModel FromPack(PackEntry e)
        {
            e.AllowOnly(PackKeys);
            var info = e.NewModel(DeviceKind.Headset, "headsetcontrol");
            if (info.Kind != DeviceKind.Headset) throw new PackException("HeadsetControl drivers only drive headsets");
            if (info.Vid <= 0 || info.Vid > 0xFFFF) throw new PackException("missing or bad \"vid\"");
            int[] vids;
            if (!DriverVids.TryGetValue(e.Driver ?? "", out vids) || !vids.Contains(info.Vid))
                throw new PackException(string.Format("\"vid\" 0x{0:X4} is not a vendor of the {1} driver ({2})", info.Vid, e.Driver,
                    vids == null ? "none" : string.Join(", ", vids.Select(v => "0x" + v.ToString("X4")))));
            var pids = e.Ints("pids");
            if (pids == null || pids.Length == 0) throw new PackException("missing \"pids\"");
            foreach (var p in pids)
            {
                if (p <= 0 || p > 0xFFFF) throw new PackException(string.Format("PID 0x{0:X} is out of range", p));
                if (IsForbidden(info.Vid, p)) throw new PackException(string.Format("{0:X4}:{1:X4} belongs to another driver (Corsair, Legion keyboard or Logitech receiver/mouse)", info.Vid, p));
            }
            HcFamily fam;
            string proto = e.Str("protocol", true);
            if (!Enum.TryParse(proto, false, out fam) || !Enum.IsDefined(typeof(HcFamily), fam)) throw new PackException("unknown \"protocol\" \"" + proto + "\"");
            if (DriverIdOf(fam) != e.Driver) throw new PackException("protocol " + proto + " belongs to the " + DriverIdOf(fam) + " driver");
            string route = e.Str("route", true);
            if (route != "Wireless" && route != "USB cable") throw new PackException("\"route\" must be \"Wireless\" or \"USB cable\"");
            var sel = SelFromPack(e.Obj("collection"), "collection");
            if (sel == null) throw new PackException("missing \"collection\"");
            var caps = new StringBuilder();
            foreach (var c in e.List("caps") ?? new List<object>())
            {
                char letter;
                if (!(c is string) || !CapLetters.TryGetValue((string)c, out letter)) throw new PackException("unknown capability \"" + Json.Str(c) + "\" (battery, charging, sidetone, auto-off, chat-mix, lights)");
                if (FamilyCaps[fam].IndexOf(letter) < 0) throw new PackException("protocol " + proto + " cannot do \"" + c + "\"");
                caps.Append(letter);
            }
            int steps = e.Int("sidetone_steps", 0);
            if (steps < 0 || steps > 256) throw new PackException("\"sidetone_steps\" must be 0-256");
            var choices = e.Ints("auto_off_choices");
            if (choices != null && (choices.Length == 0 || choices.Any(x => x < 0 || x > 255))) throw new PackException("\"auto_off_choices\" must be minutes 0-255");
            string file = e.Str("source", false) ?? "";
            if (file.IndexOf('/') >= 0 || !file.EndsWith(".hpp")) throw new PackException("\"source\" must name the HeadsetControl lib/devices/*.hpp file");
            var m = M(info.Vendor, info.Name, info.Vid, pids.Distinct().ToArray(), fam, route, sel, caps.ToString(), steps, choices, file, info.Notes);
            if (e.Has("sidetone_collection"))
            {
                if (fam != HcFamily.LgG533) throw new PackException("\"sidetone_collection\" only applies to protocol LgG533");
                m.SidetoneSel = SelFromPack(e.Obj("sidetone_collection"), "sidetone_collection");
            }
            if (e.Bool("sidetone_readable", false))
            {
                if (!SidetoneReadableFamilies.Contains(fam)) throw new PackException("protocol " + proto + " cannot read sidetone back");
                m.SidetoneReadable = true;
            }
            var steps4 = e.Ints("battery_steps_pids");
            if (steps4 != null)
            {
                if (fam != HcFamily.SsNova7 && fam != HcFamily.SsNova7P) throw new PackException("\"battery_steps_pids\" only applies to protocols SsNova7 and SsNova7P");
                if (steps4.Any(p => !pids.Contains(p))) throw new PackException("\"battery_steps_pids\" must be a subset of \"pids\"");
                m.BatteryStepsPids = steps4.Distinct().ToArray();
            }
            if (e.Bool("sidetone_save", false))
            {
                if (fam != HcFamily.SsNova7) throw new PackException("\"sidetone_save\" only applies to protocol SsNova7");
                m.SidetoneSave = true;
            }
            m.EqDevice = ModelPacks.EqDeviceName(e);
            m.Caps.Eq = m.EqDevice != null;
            var i = m.Info;
            i.Driver = e.Driver; i.PackFile = info.PackFile; i.FromLocalFile = info.FromLocalFile; i.VerifiedOnHardware = info.VerifiedOnHardware;
            if (!string.IsNullOrEmpty(info.Capabilities)) i.Capabilities = info.Capabilities;
            i.Protocol = m;
            return m;
        }

        static List<HcModel> BuildCatalog()
        {
            var l = new List<HcModel>();
            var seen = new Dictionary<string, string>();
            foreach (var id in DriverIds)
                foreach (var m in ModelPacks.Parse(id, FromPack))
                {
                    string clash = m.Info.Pids.Select(p => UsbIds.Format(m.Info.Vid, p)).FirstOrDefault(k => seen.ContainsKey(k));
                    if (clash != null)
                    {
                        var e = ModelPacks.For(id).FirstOrDefault(x => x.File == m.Info.PackFile && x.Name == m.Info.Name);
                        if (e != null) ModelPacks.Reject(e, clash + " is already used by " + seen[clash]);
                        continue;
                    }
                    foreach (var p in m.Info.Pids) seen[UsbIds.Format(m.Info.Vid, p)] = m.Info.Name;
                    l.Add(m);
                }
            return l;
        }
    }
}
