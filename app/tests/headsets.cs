// Console harness for Headsets*.cs (HeadsetControl ports). DRY-RUN ONLY: every protocol check runs against a recording
// fake (FakeIo); nothing is ever written to real hardware.
//   test-headsets.exe          dry-run frame/decoder checks + catalog safety checks + passive detection (HID enumeration only)
//   test-headsets.exe dry      dry-run + catalog checks only (no HID enumeration at all)
// Expected bytes are derived by hand from Sapd/HeadsetControl @ beab03c6 (lib/devices/*.hpp) and, where they exist, copied
// from its own unit tests (tests/test_steelseries_sidetone.cpp, tests/test_hyperx_cloud_alpha_2_wireless.cpp,
// tests/test_protocols.cpp). Each check names the source it was taken from.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Perifericious;

sealed class FakeIo : IHcIo
{
    public readonly List<string> Log = new List<string>();          // "W <hex>" / "F <hex>" / "G <id>"
    public readonly List<byte[]> Writes = new List<byte[]>();
    public readonly Queue<byte[]> Reads = new Queue<byte[]>();
    public readonly Queue<byte[]> Features = new Queue<byte[]>();
    public int OutLen = 64;
    public int OutputLength { get { return OutLen; } }
    public void Flush() { }
    public bool Write(byte[] f) { Writes.Add((byte[])f.Clone()); Log.Add("W " + Hc.Hex(f)); return true; }
    public byte[] Read(int timeoutMs, int maxLen)
    {
        if (Reads.Count == 0) return null;
        var r = Reads.Dequeue();
        return r.Take(maxLen).ToArray();
    }
    public bool SetFeature(byte[] f) { Writes.Add((byte[])f.Clone()); Log.Add("F " + Hc.Hex(f)); return true; }
    public byte[] GetFeature(byte id) { Log.Add("G " + id.ToString("X2")); return Features.Count > 0 ? Features.Dequeue() : null; }
    public void Dispose() { }
}

static class HeadsetsTest
{
    static int fails, passes;

    static void Check(bool ok, string what)
    {
        if (ok) passes++; else fails++;
        Console.WriteLine("  [{0}] {1}", ok ? "PASS" : "FAIL", what);
    }

    /// <summary>Expected frame = given hex prefix + zero padding to len.</summary>
    static bool Frame(byte[] got, int len, string hexPrefix)
    {
        var exp = hexPrefix.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)).ToList();
        while (exp.Count < len) exp.Add(0);
        bool ok = got != null && got.Length == len && got.SequenceEqual(exp);
        if (!ok) Console.WriteLine("        got      " + Hc.Hex(got) + "\n        expected " + Hc.Hex(exp.ToArray()));
        return ok;
    }

    static byte[] B(params int[] b) { return b.Select(x => (byte)x).ToArray(); }
    static byte[] Pad(int len, params int[] b) { return Hc.Frame(len, b); }

    static HcModel Find(string vendor, string name)
    {
        var m = OtherHeadsets.Catalog.FirstOrDefault(x => x.Info.Vendor == vendor && x.Info.Name == name);
        if (m == null) throw new Exception("catalog entry missing: " + vendor + " " + name);
        return m;
    }

    static HcHeadset Dev(string vendor, string name, int pid, FakeIo io, FakeIo side = null)
    {
        return OtherHeadsets.CreateForTest(Find(vendor, name), pid, io, side);
    }

    static bool Throws<T>(Action a) where T : Exception
    {
        try { a(); return false; } catch (T) { return true; } catch { return false; }
    }

    static int Main(string[] args)
    {
        bool dry = args.Length > 0 && args[0].Equals("dry", StringComparison.OrdinalIgnoreCase);
        Helpers();
        Catalog();
        SteelSeriesLegacy();
        SteelSeriesNova();
        HyperX();
        Logitech();
        Roccat();
        if (!dry) PassiveDetect();
        Console.WriteLine();
        Console.WriteLine("{0} passed, {1} failed", passes, fails);
        Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : fails + " CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ helpers (device_utils.hpp / utility.cpp)
    static void Helpers()
    {
        Console.WriteLine("== Helpers (device_utils.hpp, utility.cpp) ==");
        Check(Hc.Map(0, 0, 64, 0, -64) == 0 && Hc.Map(64, 0, 64, 0, -64) == -64, "map() negative range (tests/test_protocols.cpp)");
        Check(Hc.Map(80, 0, 100, 0, -64) == -51, "map() truncates toward zero like C++ (80 -> -51)");
        Check(Hc.Map(200, 0, 128, 0, 18) == 18 && Hc.Map(-5, 0, 128, 0, 18) == 0, "map() clamps input");
        Check(Hc.Discrete(4, 64) == 2 && Hc.Discrete(4, 128) == 3 && Hc.Discrete(4, 0) == 0, "mapSidetoneToDiscrete<4> doc examples 64->2, 128->3, 0->0");
        Check(Hc.Discrete(4, 43) == 1, "mapSidetoneToDiscrete<4>(43) = 1 (test_steelseries_sidetone.cpp)");
        Check(Hc.Discrete(11, 64) == 5 && Hc.Discrete(11, 128) == 10, "mapSidetoneToDiscrete<11>");
        Check(Hc.Spline(LogitechHeadset.G533Pct, LogitechHeadset.G533Mv, 3850) == 50, "spline G533 3850 mV = 50 %");
        Check(Hc.Spline(LogitechHeadset.G533Pct, LogitechHeadset.G533Mv, 4200) == 100, "spline G533 4200 mV = 100 %");
        Check(Hc.Spline(LogitechHeadset.G533Pct, LogitechHeadset.G533Mv, 3500) == 2, "spline G533 3500 mV = 2 % (0 + int(170/350*5))");
        Check(Hc.PercentToLevel(0) == 0 && Hc.PercentToLevel(50) == 64 && Hc.PercentToLevel(100) == 128 && Hc.PercentToLevel(34) == 44, "percent -> 0-128 level");
        Check(Hc.LevelToPercent(43) == 34 && Hc.LevelToPercent(128) == 100, "0-128 level -> percent");
        Check(Hc.Hex(Hc.HidapiNormalize(B(0x00, 0xB0, 0x01), 128)) == "B0 01", "hidapi read strips report ID 0");
        Check(Hc.Hex(Hc.HidapiNormalize(B(0x06, 0x12, 0x03), 2)) == "06 12", "hidapi read keeps non-zero report ID, truncates to buffer size");

        var a = new HidInfo { Path = "\\\\?\\hid#vid_1038&pid_12ad&mi_05&col01#x", UsagePage = 0x000C, Usage = 1, OutputLen = 0 };
        var b = new HidInfo { Path = "\\\\?\\hid#vid_1038&pid_12ad&mi_05&col02#x", UsagePage = 0xFF43, Usage = 0x0202, OutputLen = 32 };
        var c = new HidInfo { Path = "\\\\?\\hid#vid_1038&pid_12ad&mi_03#x", UsagePage = 0xFFC0, Usage = 1, OutputLen = 65 };
        var list = new List<HidInfo> { a, b, c };
        Check(OtherHeadsets.SelectCollection(list, new HcSel { UsagePage = 0xFF43, Usage = 0x0202, Interface = 5 }) == b, "collection: usage page/usage match first");
        Check(OtherHeadsets.SelectCollection(list, new HcSel { Interface = 3 }) == c, "collection: interface number via &mi_03");
        Check(OtherHeadsets.SelectCollection(list, new HcSel { UsagePage = 0xFF99, Usage = 1, Interface = 5, MinOut = 31 }) == b,
              "collection: usage miss falls back to interface, prefers one with an output report >= 31");
        Check(OtherHeadsets.SelectCollection(list, new HcSel()) == b, "collection: 'any' prefers a vendor page with output report");
    }

    // ------------------------------------------------------------------ catalog & safety
    static void Catalog()
    {
        Console.WriteLine("== Catalog / safety ==");
        var cat = OtherHeadsets.Catalog;
        Console.WriteLine("  {0} catalog entries, {1} product IDs", cat.Count, cat.Sum(m => m.Info.Pids.Length));
        Check(cat.Count >= 20, "at least 20 catalog entries");
        Check(cat.All(m => !m.Info.VerifiedOnHardware), "every entry VerifiedOnHardware = false");
        Check(cat.All(m => m.Info.Kind == DeviceKind.Headset && m.Info.Module == "headsetcontrol" && !string.IsNullOrEmpty(m.Info.Source)), "kind/module/source set");
        Check(cat.All(m => m.Info.Vendor != "Corsair" && m.Info.Vid != 0x1B1C), "no Corsair entries");
        Check(cat.All(m => m.Info.Pids.All(p => !OtherHeadsets.IsForbidden(m.Info.Vid, p))), "no entry hits a forbidden VID/PID");
        var pairs = cat.SelectMany(m => m.Info.Pids.Select(p => m.Info.Vid.ToString("X4") + ":" + p.ToString("X4"))).ToList();
        Check(pairs.Distinct().Count() == pairs.Count, "no VID:PID listed twice");
        Check(OtherHeadsets.IsForbidden(0x046D, 0xC53F) && OtherHeadsets.IsForbidden(0x1B1C, 0x2A08) && OtherHeadsets.IsForbidden(0x048D, 0xC988),
              "attached devices (046D:C53F, 1B1C:2A08, 048D:C988) are forbidden");
        Check(!pairs.Contains("046D:C53F") && cat.Where(m => m.Info.Vid == 0x046D).All(m => m.Info.Pids.All(p => p >= 0x0A00 && p < 0x0C00)),
              "Logitech entries are 0Axx/0Bxx headset PIDs only");
        Check(cat.All(m => !m.Caps.Sidetone || m.SidetoneSteps >= 2), "sidetone entries declare their step count");
        Check(cat.All(m => m.Caps.Lighting == (m.Caps.LightingZones != null && m.Caps.LightingZones.SequenceEqual(new[] { "Lights" }))), "lighting = single 'Lights' zone");
        Check(cat.All(m => m.Caps.AutoOff == (m.Caps.AutoOffChoices != null)), "auto-off entries list their choices");
        Check(cat.All(m => !m.Caps.Charging || m.Caps.Battery), "charging implies battery");
        Check(cat.Any(m => m.Info.Pids.Contains(0x227E) && m.SidetoneReadable) && cat.Where(m => m.Family == HcFamily.SsNova7 && !m.Info.Pids.Contains(0x227E)).All(m => !m.SidetoneReadable),
              "Nova 7: sidetone readable only on Gen 2 (0x227E)");
        Check(OtherHeadsets.Models.Count() == cat.Count, "Models mirrors the catalog");

        var io = new FakeIo();
        Check(Throws<NotSupportedException>(() => Dev("Logitech", "G431 / G432 / G433", 0x0A9C, io).SetAutoOff(10)), "G432 SetAutoOff -> NotSupportedException");
        Check(Throws<NotSupportedException>(() => Dev("SteelSeries", "Arctis Nova 7P", 0x220A, io).SetSidetone(50)), "Nova 7P SetSidetone -> NotSupportedException");
        Check(Throws<NotSupportedException>(() => Dev("ROCCAT", "Elo 7.1 USB", 0x3A34, io).SetSidetone(50)), "Elo USB SetSidetone -> NotSupportedException");
        Check(Throws<NotSupportedException>(() => Dev("HyperX", "Cloud Flight Wireless", 0x1723, io).SetLighting(new[] { Colors.Red }, 100)), "Cloud Flight SetLighting -> NotSupportedException");
        Check(io.Writes.Count == 0, "unsupported calls send nothing");
        var d = Dev("SteelSeries", "Arctis 7", 0x1260, io);
        d.Dispose();
        Check(Throws<DeviceException>(() => d.ReadStatus()), "calls after Dispose throw DeviceException");
    }

    // ------------------------------------------------------------------ SteelSeries legacy (31-byte)
    static void SteelSeriesLegacy()
    {
        Console.WriteLine("== SteelSeries legacy (steelseries_arctis_1/7/9/pro_wireless, nova_pro_wireless) ==");
        var f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsArctis1, 0x12B3, 128);
        Check(Frame(f[0], 31, "06 35 01 00 12") && Frame(f[1], 31, "06 09"), "Arctis 1 sidetone 128 = 06 35 01 00 12, save 06 09 (31 B)");
        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsArctis1, 0x12B3, 0);
        Check(Frame(f[0], 31, "06 35"), "Arctis 1 sidetone 0 = 06 35");

        var io = new FakeIo();
        var a1 = Dev("SteelSeries", "Arctis 1 Wireless", 0x12B3, io);
        a1.SetSidetone(50);
        Check(io.Writes.Count == 2 && Frame(io.Writes[0], 31, "06 35 01 00 09"), "Arctis 1 SetSidetone(50%) -> level 64 -> 0x09");
        io.Writes.Clear();
        a1.SetAutoOff(120);
        Check(io.Writes.Count == 2 && Frame(io.Writes[0], 31, "06 53 5A") && Frame(io.Writes[1], 31, "06 09"), "Arctis 1 auto-off clamps to 90 = 06 53 5A + save");
        io.Writes.Clear();
        io.Reads.Enqueue(B(0x06, 0x12, 0x03, 0x4B, 0, 0, 0, 0));
        var s = a1.ReadStatus();
        Check(Frame(io.Writes[0], 2, "06 12") && s.BatteryKnown && s.BatteryPercent == 75 && !s.ChargingKnown, "Arctis 1 battery: 06 12 -> reply[3] = 75 %");
        io.Reads.Enqueue(B(0x06, 0x12, 0x01, 0x00));
        Check(Throws<DeviceException>(() => a1.ReadStatus()), "Arctis 1 reply[2] == 01 -> offline");

        io = new FakeIo();
        var a7 = Dev("SteelSeries", "Arctis 7", 0x1260, io);
        a7.SetAutoOff(30);
        Check(Frame(io.Writes[0], 31, "06 51 1E") && Frame(io.Writes[1], 31, "06 09"), "Arctis 7 auto-off 30 = 06 51 1E + save");
        io.Writes.Clear();
        a7.SetLighting(new[] { Colors.White }, 100);
        Check(Frame(io.Writes[0], 31, "06 55 01 02") && Frame(io.Writes[1], 31, "06 09"), "Arctis 7 lights on = 06 55 01 02 + save");
        io.Writes.Clear();
        a7.SetLighting(new[] { Colors.Black }, 100);
        Check(Frame(io.Writes[0], 31, "06 55 01 00"), "Arctis 7 lights off (black) = 06 55 01 00");
        io.Writes.Clear();
        io.Reads.Enqueue(B(0x06, 0x18, 0x5A, 0, 0, 0, 0, 0));
        io.Reads.Enqueue(B(0x06, 0x24, 0x00, 0xF0, 0, 0, 0, 0));
        s = a7.ReadStatus();
        Check(Frame(io.Writes[0], 2, "06 18") && Frame(io.Writes[1], 2, "06 24"), "Arctis 7 battery 06 18, chat-mix 06 24");
        Check(s.BatteryPercent == 90 && s.ChatMixKnown && s.ChatMix == 49, "Arctis 7 decode: battery reply[2]=90, chat-mix game 0 chat F0 -> 64-(255-240) = 49");
        Check(SteelSeriesHeadset.Arctis7ChatMix(0, 0) == 64 && SteelSeriesHeadset.Arctis7ChatMix(0xF0, 0) == 79, "Arctis 7 chat-mix centre 64, game F0 -> 79");

        Check(Frame(SteelSeriesHeadset.Arctis9Sidetone(128), 31, "06 00 FD"), "Arctis 9 sidetone 128: log2 700 -> 128 -> 0xFD");
        Check(Frame(SteelSeriesHeadset.Arctis9Sidetone(64), 31, "06 00 F3"), "Arctis 9 sidetone 64: log2 600 -> 109 -> C0+51 = 0xF3");
        Check(Frame(SteelSeriesHeadset.Arctis9Sidetone(1), 31, "06 00 C0") && Frame(SteelSeriesHeadset.Arctis9Sidetone(0), 31, "06 00 C0"), "Arctis 9 sidetone 1 and 0 = 0xC0");
        f = SteelSeriesHeadset.AutoOffFrames(HcFamily.SsArctis9, 10);
        Check(Frame(f[0], 31, "04 00 02 58") && Frame(f[1], 31, "90 00"), "Arctis 9 auto-off 10 min = 600 s = 04 00 02 58, save 90 00");
        io = new FakeIo();
        var a9 = Dev("SteelSeries", "Arctis 9", 0x12C2, io);
        io.Reads.Enqueue(B(0x00, 0x20, 0x00, 0x7F, 0x01, 0, 0, 0, 0, 19, 0, 0));
        s = a9.ReadStatus();
        Check(Frame(io.Writes[0], 2, "00 20") && s.BatteryPercent == 50 && s.Charging && s.ChatMix == 0,
              "Arctis 9 00 20: battery map(0x7F, 0x64..0x9A) = 50 %, [4]=1 charging, chat-mix game 19 -> 0");

        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsArctisProWireless, 0x1290, 64);
        Check(Frame(f[0], 31, "39 AA 04") && Frame(f[1], 31, "90 AA"), "Arctis Pro Wireless sidetone 64 -> 4 = 39 AA 04, save 90 AA");
        f = SteelSeriesHeadset.AutoOffFrames(HcFamily.SsArctisProWireless, 30);
        Check(Frame(f[0], 31, "3C AA 03"), "Arctis Pro Wireless auto-off 30 = 3C AA 03 (10-minute units)");
        io = new FakeIo();
        var pw = Dev("SteelSeries", "Arctis Pro Wireless", 0x1290, io);
        io.Reads.Enqueue(B(0x04, 0x00));
        io.Reads.Enqueue(B(0x03));
        s = pw.ReadStatus();
        Check(Frame(io.Writes[0], 31, "41 AA") && Frame(io.Writes[1], 31, "40 AA") && s.BatteryPercent == 75, "Arctis Pro Wireless 41 AA status, 40 AA battery 3/4 = 75 %");

        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNovaProWireless, 0x12E0, 42);
        Check(Frame(f[0], 31, "06 39 01") && SteelSeriesHeadset.NovaProSidetoneLevel(43) == 2 && SteelSeriesHeadset.NovaProSidetoneLevel(86) == 3, "Nova Pro Wireless sidetone 42 -> 1, 43 -> 2, 86 -> 3");
        f = SteelSeriesHeadset.LightsFrames(HcFamily.SsNovaProWireless, true);
        var off = SteelSeriesHeadset.LightsFrames(HcFamily.SsNovaProWireless, false);
        Check(Frame(f[0], 31, "06 BF 0A") && Frame(off[0], 31, "06 BF 01") && Frame(f[1], 31, "06 09"), "Nova Pro Wireless lights on = 06 BF 0A, off = 06 BF 01 (map 0..1 -> 1..10)");
        f = SteelSeriesHeadset.AutoOffFrames(HcFamily.SsNovaProWireless, 30);
        Check(Frame(f[0], 31, "06 C1 05") && SteelSeriesHeadset.NovaProAutoOffLevel(20) == 4 && SteelSeriesHeadset.NovaProAutoOffLevel(0) == 0, "Nova Pro Wireless auto-off 30 -> level 5, 20 -> 4, 0 -> 0");
        io = new FakeIo();
        var np = Dev("SteelSeries", "Arctis Nova Pro Wireless", 0x12E0, io);
        var rep = new byte[32]; rep[6] = 4; rep[15] = 0x02;
        io.Reads.Enqueue(rep);
        s = np.ReadStatus();
        Check(Frame(io.Writes[0], 31, "06 B0") && s.BatteryPercent == 50 && s.Charging, "Nova Pro Wireless 06 B0: [6]=4/8 = 50 %, [15]=02 cable charging");
        rep = (byte[])rep.Clone(); rep[15] = 0x01; io.Reads.Enqueue(rep);
        Check(Throws<DeviceException>(() => np.ReadStatus()), "Nova Pro Wireless [15]=01 -> offline");
    }

    // ------------------------------------------------------------------ SteelSeries Nova (64-byte)
    static void SteelSeriesNova()
    {
        Console.WriteLine("== SteelSeries Nova (steelseries_arctis_nova_*.hpp, _7_plus.hpp) ==");
        var io = new FakeIo();
        var n3 = Dev("SteelSeries", "Arctis Nova 3", 0x12EC, io);
        n3.SetSidetone(50);
        Check(io.Log.Count == 2 && io.Log[0].StartsWith("F ") && Frame(io.Writes[0], 64, "06 39 02") && Frame(io.Writes[1], 64, "06 09"),
              "Nova 3 sidetone 64 -> 2 (<76) as FEATURE 06 39 02 + 06 09 (64 B)");

        // Nova 7 - expectations from tests/test_steelseries_sidetone.cpp
        io = new FakeIo();
        var n7 = Dev("SteelSeries", "Arctis Nova 7", 0x2202, io);
        n7.SetSidetone(34);   // -> level 44 -> discrete 1
        Check(io.Writes.Count == 1 && Frame(io.Writes[0], 64, "00 39 01"), "Nova 7 (2202) sidetone level 44 -> 00 39 01, no save (test_steelseries_sidetone.cpp)");
        io = new FakeIo();
        var g2 = Dev("SteelSeries", "Arctis Nova 7 Wireless Gen 2", 0x227E, io);
        g2.SetSidetone(34);
        Check(io.Writes.Count == 2 && Frame(io.Writes[0], 64, "00 39 01") && Frame(io.Writes[1], 64, "00 09"), "Nova 7 Gen 2 sidetone + save 00 09");
        io.Writes.Clear();
        g2.SetAutoOff(15);
        Check(io.Writes.Count == 1 && Frame(io.Writes[0], 64, "00 A3 0F"), "Nova 7 auto-off 15 = 00 A3 0F");
        io.Writes.Clear();
        var st = new byte[16]; st[0] = 0xB0; st[2] = 0x5D; st[3] = 0x01; st[4] = 0x32; st[5] = 0x50;
        io.Reads.Enqueue(st);
        io.Reads.Enqueue(B(0xB0, 0x00, 0x64, 0x01));             // async status report, must be skipped
        io.Reads.Enqueue(B(0x20, 0x07, 0x01, 0x01));             // audio settings, sidetone raw 1
        var s = g2.ReadStatus();
        Check(Frame(io.Writes[0], 2, "00 B0") && Frame(io.Writes[1], 64, "00 20"), "Nova 7 Gen 2 status 00 B0 then settings 00 20 (64 B)");
        Check(s.BatteryPercent == 93 && s.Charging && s.ChatMix == 83, "Nova 7 Gen 2 decode: percent battery 0x5D=93, [3]=1 charging, chat-mix game 50 chat 80 -> 83");
        Check(s.SidetoneKnown && s.SidetoneOn && s.SidetonePercent == 34, "Nova 7 Gen 2 sidetone raw 1 -> level 43 -> 34 % (skips async B0)");
        var t = new HeadsetStatus();
        Check(SteelSeriesHeadset.DecodeNova7Battery(B(0xB0, 0, 3, 2, 0, 0), 0x2202, t) && t.BatteryPercent == 75 && t.Charging, "Nova 7 (2202) discrete battery 3/4 = 75 %, status 2 = charging");
        Check(!SteelSeriesHeadset.DecodeNova7Battery(B(0xB0, 0, 3, 0, 0, 0), 0x2202, new HeadsetStatus()), "Nova 7 status 0 -> offline");
        io = new FakeIo();
        var n7old = Dev("SteelSeries", "Arctis Nova 7", 0x2202, io);
        st = new byte[16]; st[0] = 0xB0; st[2] = 4; st[3] = 0x03;
        io.Reads.Enqueue(st);
        s = n7old.ReadStatus();
        Check(io.Writes.Count == 1 && !s.SidetoneKnown && s.BatteryPercent == 100, "Nova 7 (2202): no settings read, sidetone unknown");

        var f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsArctis7Plus, 0x220E, 64);
        Check(Frame(f[0], 64, "00 39 02") && Frame(f[1], 64, "00 09"), "Arctis 7+ sidetone 64 -> 2, save 00 09");
        f = SteelSeriesHeadset.AutoOffFrames(HcFamily.SsArctis7Plus, 100);
        Check(Frame(f[0], 64, "00 A3 5A") && Frame(f[1], 64, "00 09"), "Arctis 7+ auto-off clamps 90 = 00 A3 5A + save");
        io = new FakeIo();
        var p7 = Dev("SteelSeries", "Arctis 7+", 0x220E, io);
        io.Reads.Enqueue(B(0xB0, 0x00, 0x02, 0x01, 0x64, 0x00));
        s = p7.ReadStatus();
        Check(s.BatteryPercent == 50 && s.Charging && s.ChatMix == 0, "Arctis 7+ decode: 2/4 = 50 %, [3]=1 charging, game 0x64 -> chat-mix 0");
        io.Reads.Enqueue(B(0xB0, 0x01, 0x02, 0x01, 0x64, 0x00));
        Check(Throws<DeviceException>(() => p7.ReadStatus()), "Arctis 7+ [1]=01 -> offline");

        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNova5, 0x2232, 64);
        Check(f.Length == 3 && Frame(f[0], 64, "00 39 05") && Frame(f[1], 64, "00 09") && Frame(f[2], 64, "00 35 01"), "Nova 5 sidetone 64 -> 5/10, save 00 09 + 00 35 01");
        io = new FakeIo();
        var n5 = Dev("SteelSeries", "Arctis Nova 5", 0x2232, io);
        st = new byte[16]; st[0] = 0xB0; st[3] = 0x55; st[4] = 0x01; st[5] = 0x64;
        io.Reads.Enqueue(st);
        var settings = new byte[64]; settings[0] = 0x20; settings[61] = 15; settings[62] = 5; settings[63] = 1;   // nova5AudioSettings(5) in the HC test
        io.Reads.Enqueue(settings);
        s = n5.ReadStatus();
        Check(s.BatteryPercent == 85 && s.Charging && s.ChatMix == 0, "Nova 5 decode: [3]=85 %, [4]=1 charging, game 100 -> chat-mix 0");
        Check(s.SidetoneKnown && s.SidetonePercent == Hc.LevelToPercent(60), "Nova 5 sidetone raw 5 -> level 60 (test_steelseries_sidetone.cpp checkNova5Level(5, 60))");

        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNova3P, 0x2269, 128);
        Check(Frame(f[0], 64, "00 39 0A") && Frame(f[1], 64, "00 09"), "Nova 3P sidetone 128 -> 0x0A + save");
        f = SteelSeriesHeadset.AutoOffFrames(HcFamily.SsNova3P, 50);
        Check(Frame(f[0], 64, "00 A3 2D") && SteelSeriesHeadset.Nova3PAutoOff(3) == 1 && SteelSeriesHeadset.Nova3PAutoOff(0) == 0, "Nova 3P auto-off 50 -> 45, 3 -> 1, 0 -> 0");

        // Omni - expectations from tests/test_protocols.cpp
        f = SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNovaProOmni, 0x2290, 128);
        Check(Frame(f[0], 64, "01 38 01 0A"), "Omni sidetone 128 = 01 38 01 0A");
        Check(Frame(SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNovaProOmni, 0x2290, 30)[0], 64, "01 38 01 02"), "Omni sidetone 30 -> level 2");
        Check(Frame(SteelSeriesHeadset.SidetoneFrames(HcFamily.SsNovaProOmni, 0x2290, 0)[0], 64, "01 38 00 00"), "Omni sidetone 0 = disabled, level 0");
        io = new FakeIo();
        var om = Dev("SteelSeries", "Arctis Nova Pro Omni", 0x2290, io);
        io.Reads.Enqueue(Pad(64, 0x07, 0x19));
        io.Reads.Enqueue(Pad(64, 0x07, 0x27));
        io.Reads.Enqueue(Pad(64, 0x01, 0xB0, 0x00, 0x00, 0x04, 0x01, 0x30, 0x3C, 0x08, 0x01, 0x00, 0x0A, 0x05, 0x00, 0x08, 0x08, 0x03));
        s = om.ReadStatus();
        Check(Frame(io.Writes[0], 64, "01 B0") && s.BatteryPercent == 0x30 && !s.Charging, "Omni 01 B0 skips 07 reports, battery reply[6]=0x30, status 08 not charging");
    }

    // ------------------------------------------------------------------ HyperX
    static void HyperX()
    {
        Console.WriteLine("== HyperX (hyperx_cloud_*.hpp) ==");
        var f = HyperXHeadset.AlphaSidetoneFrames(0);
        Check(f.Length == 1 && Frame(f[0], 31, "21 BB 10 00"), "Cloud Alpha Wireless sidetone off = 21 BB 10 00");
        f = HyperXHeadset.AlphaSidetoneFrames(64);
        Check(f.Length == 2 && Frame(f[0], 31, "21 BB 10 01") && Frame(f[1], 31, "21 BB 11 40"), "Cloud Alpha Wireless sidetone 64 = 21 BB 10 01, 21 BB 11 40");
        var io = new FakeIo();
        var aw = Dev("HyperX", "Cloud Alpha Wireless", 0x098D, io);
        aw.SetAutoOff(20);
        Check(Frame(io.Writes[0], 31, "21 BB 12 14"), "Cloud Alpha Wireless auto-off 20 = 21 BB 12 14");
        io.Writes.Clear();
        io.Reads.Enqueue(B(0x21, 0xBB, 0x03, 0x02));
        io.Reads.Enqueue(B(0x21, 0xBB, 0x0C, 0x00));
        io.Reads.Enqueue(B(0x21, 0xBB, 0x0B, 0x46));
        var s = aw.ReadStatus();
        Check(io.Writes.Count == 3 && Frame(io.Writes[0], 31, "21 BB 03") && Frame(io.Writes[1], 31, "21 BB 0C") && Frame(io.Writes[2], 31, "21 BB 0B"), "Cloud Alpha Wireless queries 03 (link), 0C (charging), 0B (battery)");
        Check(s.BatteryPercent == 70 && !s.Charging, "Cloud Alpha Wireless battery reply[3] = 70 %");
        io.Reads.Enqueue(B(0x21, 0xBB, 0x03, 0x02)); io.Reads.Enqueue(B(0x21, 0xBB, 0x0C, 0x01));
        s = aw.ReadStatus();
        Check(s.Charging && !s.BatteryKnown, "Cloud Alpha Wireless charging -> level unknown (source returns -1)");

        // Alpha 2 Wireless - replies from tests/test_hyperx_cloud_alpha_2_wireless.cpp
        Func<int, int, byte[]> ack = (cmd, sub) => { var r = new byte[64]; r[0] = 0xFF; r[1] = 0x01; r[14] = (byte)cmd; r[15] = (byte)sub; return r; };
        Func<int, int, byte[]> audio = (en, lvl) => B(0x61, 0x02, 0x5A, 0x00, 0x01, 0x14, 0x00, 0x00, en, lvl, 0x00, 0x00, 0x81, 0x01, 0x0D, 0x01,
                                                       0x00, 0x00, 0x00, 0x30, 0x00, 0xFF, 0xFF, 0x03, 0x00, 0x0A);
        io = new FakeIo();
        var a2 = Dev("HyperX", "Cloud Alpha 2 Wireless", 0x08BE, io);
        io.Reads.Enqueue(ack(0x52, 0x01)); io.Reads.Enqueue(B(0x45, 0x02, 0x01)); io.Reads.Enqueue(B(0x53, 0x01, 0x01));
        io.Reads.Enqueue(ack(0x50, 0x02)); io.Reads.Enqueue(B(0xFB, 0x13, 0x00, 0x5D));
        io.Reads.Enqueue(B(0x51, 0x02, 0x5D, 0x00, 0x19, 0x00, 0x61, 0x10, 0x01, 0x01, 0x0A));
        io.Reads.Enqueue(ack(0x60, 0x02)); io.Reads.Enqueue(audio(0x01, 0x0A));
        s = a2.ReadStatus();
        Check(Frame(io.Writes[0], 64, "52 01") && Frame(io.Writes[1], 64, "50 02") && Frame(io.Writes[2], 64, "60 02"), "Cloud Alpha 2: 52 01, 50 02, 60 02 (64 B)");
        Check(s.BatteryPercent == 93 && !s.Charging, "Cloud Alpha 2 battery 0x5D = 93 %, not charging (skips ack/notification/foreign replies)");
        Check(s.SidetoneKnown && s.SidetoneOn && s.SidetonePercent == 50 && s.ChatMix == 76, "Cloud Alpha 2 audio block: sidetone on, 10/20 = 50 %, chat-mix 0x81 -> 76");
        int[][] cases = { new[] { 128, 0x01, 0x14 }, new[] { 1, 0x01, 0x01 } };
        foreach (var c in cases)
        {
            io = new FakeIo();
            a2 = Dev("HyperX", "Cloud Alpha 2 Wireless", 0x08BE, io);
            io.Reads.Enqueue(audio(0x01, 0x0A)); io.Reads.Enqueue(B(0x45, 0x02, 0x01)); io.Reads.Enqueue(ack(0x60, 0x01));
            a2.SetSidetone(c[0] == 128 ? 100 : 1);   // 1 % -> level 1
            Check(io.Writes.Count == 2 && Frame(io.Writes[1], 64, string.Format("60 01 01 14 00 00 {0:X2} {1:X2} 00 00 81 01 0D 01", c[1], c[2])),
                  "Cloud Alpha 2 set sidetone level " + c[0] + " writes the whole block, only bytes 4/5 changed");
        }
        io = new FakeIo();
        a2 = Dev("HyperX", "Cloud Alpha 2 Wireless", 0x08BE, io);
        io.Reads.Enqueue(audio(0x01, 0x0A)); io.Reads.Enqueue(ack(0x60, 0x01));
        a2.SetSidetone(0);
        Check(Frame(io.Writes[1], 64, "60 01 01 14 00 00 00 0A 00 00 81 01 0D 01"), "Cloud Alpha 2 sidetone 0: disabled, stored level 0A kept");
        Check(HyperXHeadset.Alpha2ChatMix(0x7B) == 0 && HyperXHeadset.Alpha2ChatMix(0x80) == 64 && HyperXHeadset.Alpha2ChatMix(0x85) == 128 && HyperXHeadset.Alpha2ChatMix(0x90) == -1,
              "Cloud Alpha 2 chat-mix 7B/80/85 -> 0/64/128, 0x90 rejected");

        io = new FakeIo();
        var c2 = Dev("HyperX", "Cloud II Wireless", 0x0696, io);
        io.Reads.Enqueue(Pad(20, 0x06, 0xFF, 0xBB, 0x02, 0x00, 0x0F, 0xA0, 0x50));
        io.Reads.Enqueue(Pad(20, 0x06, 0xFF, 0xBB, 0x03, 0x01));
        s = c2.ReadStatus();
        Check(Frame(io.Writes[0], 52, "06 FF BB 02 00") && Frame(io.Writes[1], 52, "06 FF BB 03 00"), "Cloud II Wireless 06 FF BB 02 / 03 (52 B)");
        Check(s.BatteryPercent == 80 && s.Charging, "Cloud II Wireless battery [7]=80 %, charging [4]=1");
        io.Writes.Clear();
        io.Reads.Enqueue(Pad(20, 0x06, 0xFF, 0xBB, 0x22, 0x0F));
        c2.SetAutoOff(15);
        Check(Frame(io.Writes[0], 52, "06 FF BB 22 0F 00"), "Cloud II Wireless auto-off 15 = 06 FF BB 22 0F 00, echo checked");
        io.Reads.Enqueue(Pad(20, 0x06, 0xFF, 0xBB, 0x22, 0x0E));
        Check(Throws<DeviceException>(() => c2.SetAutoOff(15)), "Cloud II Wireless auto-off echo mismatch -> DeviceException");

        io = new FakeIo();
        var kg = Dev("HyperX", "Cloud II Wireless (Kingston)", 0x1718, io);
        kg.SetSidetone(70);
        Check(Frame(io.Writes[0], 62, "06 00 02 00 9A 00 00 68 4A 8E 0A 00 00 00 BB 19 01"), "Kingston sidetone on = header ... BB 19 01 (62 B)");
        io.Writes.Clear();
        io.Reads.Enqueue(Pad(64, 0x0B, 0x00, 0xBB, 0x02, 0, 0, 0, 0x3C));
        io.Reads.Enqueue(Pad(64, 0x0B, 0x00, 0xBB, 0x03, 0x00));
        s = kg.ReadStatus();
        Check(Frame(io.Writes[0], 62, "06 00 02 00 9A 00 00 68 4A 8E 0A 00 00 00 BB 02 00") && s.BatteryPercent == 60 && !s.Charging, "Kingston battery cmd 02, reply report 0B [7] = 60 %");
        io.Writes.Clear();
        io.Reads.Enqueue(Pad(64, 0x0B, 0x00, 0xBB, 0x18, 0x1E));
        kg.SetAutoOff(60);
        Check(Frame(io.Writes[0], 62, "06 00 02 00 9A 00 00 68 4A 8E 0A 00 00 00 BB 18 1E"), "Kingston auto-off clamps 30 = BB 18 1E");

        Check(Frame(HyperXHeadset.FlightBattery(), 20, "21 FF 05"), "Cloud Flight battery request 21 FF 05 (20 B)");
        Check(HyperXHeadset.FlightLevel(3200) == 4 && HyperXHeadset.FlightLevel(4000) == 100, "Cloud Flight curve: 3200 mV -> 4 %, 4000 mV -> 100 %");
        io = new FakeIo();
        var fl = Dev("HyperX", "Cloud Flight Wireless", 0x1723, io);
        io.Reads.Enqueue(Pad(20, 0x21, 0xFF, 0x05, 0x10, 0x68));     // 4200 mV > 0x100B -> charging
        s = fl.ReadStatus();
        Check(s.Charging && !s.BatteryKnown, "Cloud Flight voltage 4200 > 0x100B -> charging, level unknown");
        io.Reads.Enqueue(Pad(20, 0x21, 0xFF, 0x05, 0x0F, 0xA0));     // 4000 mV
        s = fl.ReadStatus();
        Check(s.BatteryPercent == 100 && !s.Charging, "Cloud Flight 4000 mV -> 100 %");

        io = new FakeIo();
        var c3 = Dev("HyperX", "Cloud III", 0x089D, io);
        c3.SetSidetone(10);
        Check(io.Log[0].StartsWith("F ") && Frame(io.Writes[0], 62, "20 86 01"), "Cloud III sidetone on = FEATURE 20 86 01 (62 B)");
    }

    // ------------------------------------------------------------------ Logitech
    static void Logitech()
    {
        Console.WriteLine("== Logitech (hidpp_protocol.hpp, logitech_*.hpp) ==");
        var io = new FakeIo(); var side = new FakeIo();
        var g533 = Dev("Logitech", "G533 Wireless", 0x0A66, io, side);
        io.Reads.Enqueue(B(0x11, 0xFF, 0x07, 0x01, 0x0F, 0x0A, 0x01));
        var s = g533.ReadStatus();
        Check(Frame(io.Writes[0], 20, "11 FF 07 01") && s.BatteryPercent == 50 && !s.Charging, "G533 battery 11 FF 07 01; 0x0F0A = 3850 mV -> 50 %");
        io.Reads.Enqueue(B(0x11, 0xFF, 0x07, 0x01, 0x10, 0x68, 0x03));
        s = g533.ReadStatus();
        Check(s.BatteryPercent == 100 && s.Charging, "G533 4200 mV, state 03 -> 100 %, charging");
        io.Reads.Enqueue(B(0x11, 0xFF, 0x07, 0x01, 0x0B, 0xB8, 0x01));
        s = g533.ReadStatus();
        Check(!s.BatteryKnown, "G533 3000 mV below table -> battery unavailable");
        io.Reads.Enqueue(B(0x11, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00));
        Check(Throws<DeviceException>(() => g533.ReadStatus()), "G533 reply[2] == FF -> offline");
        g533.SetSidetone(50);
        Check(side.Writes.Count == 1 && Frame(side.Writes[0], 20, "11 FF 04 0E FF 05 01 04 00 E3"), "G533 sidetone 64 -> 200+27 = E3, sent on the FF00:0001 collection");
        io.Writes.Clear();
        io.Reads.Enqueue(B(0x11, 0xFF, 0x07, 0x21, 0x0A, 0, 0));
        g533.SetAutoOff(10);
        Check(Frame(io.Writes[0], 20, "11 FF 07 21 0A"), "G533 auto-off 10 = 11 FF 07 21 0A");

        io = new FakeIo();
        var g535 = Dev("Logitech", "G535 Wireless", 0x0AC4, io);
        io.Reads.Enqueue(Pad(20, 0x11, 0xFF, 0x04, 0x1D, 0x64));
        g535.SetSidetone(100);
        Check(Frame(io.Writes[0], 20, "11 FF 04 1D 64"), "G535 sidetone 128 -> 100 = 11 FF 04 1D 64 (echo checked)");
        io.Reads.Enqueue(Pad(20, 0x11, 0xFF, 0x04, 0x1D, 0x00));
        Check(Throws<DeviceException>(() => g535.SetSidetone(100)), "G535 sidetone echo mismatch -> DeviceException");
        io.Writes.Clear();
        io.Reads.Enqueue(Pad(20, 0x11, 0xFF, 0x05, 0x2D, 0x0A));
        g535.SetAutoOff(7);
        Check(Frame(io.Writes[0], 20, "11 FF 05 2D 0A") && LogitechHeadset.G535AutoOff(16) == 30 && LogitechHeadset.G535AutoOff(2) == 2, "G535 auto-off 7 -> 10 (allowed 0,1,2,5,10,15,30)");
        Check(Frame(LogitechHeadset.BatteryRequest(HcFamily.LgG535), 20, "11 FF 05 0D"), "G535 battery 11 FF 05 0D");

        io = new FakeIo();
        var g933 = Dev("Logitech", "G933 Wireless", 0x0A5B, io);
        g933.SetSidetone(100);
        Check(Frame(io.Writes[0], 20, "11 FF 07 1A 64"), "G933 sidetone 100 (0-100 scale) = 11 FF 07 1A 64");
        io.Writes.Clear();
        g933.SetLighting(new[] { Colors.Blue }, 80);
        Check(io.Writes.Count == 2 && Frame(io.Writes[0], 20, "11 FF 04 3C 01 02 00 B6 FF 0F A0 00 64") && Frame(io.Writes[1], 20, "11 FF 04 3C 00 02 00 B6 FF 0F A0 00 64"),
              "G933 lights on: strips (zone 1) then logo (zone 0), breathing");
        io.Writes.Clear();
        g933.SetLighting(new[] { Colors.Blue }, 0);
        Check(Frame(io.Writes[0], 20, "11 FF 04 3C 01 00 00 B6 FF 0F A0 00 64"), "G933 brightness 0 -> lights off (mode 0)");
        Check(Frame(LogitechHeadset.BatteryRequest(HcFamily.LgG633), 20, "11 FF 08 0A"), "G633 family battery 11 FF 08 0A");

        io = new FakeIo();
        var gp = Dev("Logitech", "G PRO X", 0x0AAA, io);
        gp.SetSidetone(50);
        Check(Frame(io.Writes[0], 20, "11 FF 05 1A 32"), "G PRO sidetone 64 -> 50 = 11 FF 05 1A 32");
        Check(Frame(LogitechHeadset.BatteryRequest(HcFamily.LgGPro), 20, "11 FF 06 0D"), "G PRO battery 11 FF 06 0D");
        io.Writes.Clear();
        io.Reads.Enqueue(B(0x11, 0xFF, 0x07, 0x21, 0x1E, 0, 0));
        gp.SetAutoOff(30);
        Check(Frame(io.Writes[0], 20, "11 FF 07 21 1E"), "G PRO auto-off 30 = 11 FF 07 21 1E");

        Check(Frame(LogitechHeadset.SidetoneFrame(HcFamily.LgG432, 64), 20, "11 FF 05 1E 32"), "G432 sidetone 64 = 11 FF 05 1E 32");

        io = new FakeIo();
        var g930 = Dev("Logitech", "G930 Wireless", 0x0A1F, io);
        var fr = new byte[64]; fr[0] = 0xFF; fr[13] = 68;
        io.Features.Enqueue(fr); io.Features.Enqueue(fr); io.Features.Enqueue(fr);
        s = g930.ReadStatus();
        Check(io.Log.Count == 4 && io.Log[0].StartsWith("F ") && Frame(io.Writes[0], 64, "FF 09 00 FD F4 10 05 B1 BF A0 04") && io.Log.Skip(1).All(x => x == "G FF"),
              "G930 battery: FEATURE FF 09 00 FD F4 10 05 B1 BF A0 04, then 3x GET_FEATURE FF");
        Check(s.BatteryPercent == 51, "G930 battery [13]=68 -> map(44..91) = 51 %");
        io.Writes.Clear();
        g930.SetSidetone(50);
        Check(Frame(io.Writes[0], 64, "FF 0A 00 FF F4 10 05 DA 8F F2 01 40"), "G930 sidetone 64 = FEATURE FF 0A 00 FF F4 10 05 DA 8F F2 01 40");
    }

    // ------------------------------------------------------------------ ROCCAT
    static void Roccat()
    {
        Console.WriteLine("== ROCCAT (roccat_elo_7_1_air.hpp, _usb.hpp) ==");
        var f = RoccatHeadset.AirLights(true);
        Check(Frame(f[0], 64, "FF 02") && Frame(f[1], 64, "FF 03 00 01 00 01") && Frame(f[2], 64, "FF 04 00 00 FF FF FF") && Frame(f[3], 64, "FF 01"), "Elo Air lights on: FF 02, FF 03 00 01 00 01, FF 04 00 00 FF FF FF, FF 01");
        f = RoccatHeadset.AirLights(false);
        Check(Frame(f[2], 64, "FF 04 00 00 00 00 00"), "Elo Air lights off: colour 00 00 00");
        Check(Frame(RoccatHeadset.AirAutoOff(10), 64, "A1 04 06 54 02 58"), "Elo Air auto-off 10 min = 600 s = A1 04 06 54 02 58");
        f = RoccatHeadset.UsbLights(true);
        Check(Frame(f[0], 16, "FF 02") && Frame(f[1], 16, "FF 03 00 01") && Frame(f[2], 16, "FF 04 00 00 F4") && Frame(f[3], 16, "FF 01"), "Elo USB lights on (16 B)");
        Check(Frame(RoccatHeadset.UsbLights(false)[2], 16, "FF 04"), "Elo USB lights off = FF 04");
        var io = new FakeIo();
        var air = Dev("ROCCAT", "Elo 7.1 Air", 0x3A37, io);
        Check(Throws<ArgumentOutOfRangeException>(() => air.SetAutoOff(90)) && io.Writes.Count == 0, "Elo Air auto-off > 60 rejected before sending");
    }

    // ------------------------------------------------------------------ passive enumeration on this PC
    static void PassiveDetect()
    {
        Console.WriteLine("== Passive detection on this PC (HID enumeration only, nothing is opened for I/O) ==");
        var found = OtherHeadsets.Detect();
        foreach (var kv in found) Console.WriteLine("  found {0}: {1}", kv.Key, kv.Value);
        Check(found.All(kv => !kv.Value.Path.Contains("vid_1b1c") && !kv.Value.Path.Contains("vid_048d") && !kv.Value.Path.Contains("pid_c53f")),
              "detection never matches the attached Corsair / Lenovo / LIGHTSPEED devices");
        Console.WriteLine("  {0} supported headset(s) present", found.Count);
    }
}
