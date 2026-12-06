// tests\keyboard4zone.cs - DRY-RUN tests for LegionKeyboard4Zone (no 4-zone keyboard is attached; NOTHING is sent to any device).
// Build: build.ps1 -Test keyboard4zone -Src Devices.cs,DeviceException.cs,LegionKeyboard.cs,LegionKeyboard4Zone.cs
// 1. Encoded 33-byte frames vs (a) literal frames written out by hand from the sources and (b) independent ports of
//    LLT RGBKeyboardBacklightController.Convert()/CreateOffState() + Native.cs LENOVO_RGB_KEYBOARD_STATE layout and
//    L5P-Keyboard-RGB driver/src/lib.rs build_payload().
// 2. Argument validation, catalog sanity, detection rules (synthetic HidInfo), and PASSIVE enumeration of the real machine:
//    the attached Spectrum keyboard (048D:C988) must never be classified as 4-zone.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;
using Perifericious;

static class Keyboard4ZoneTest
{
    static int fails = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) fails++; }
    static string Hex(byte[] b) { return string.Join(" ", b.Select(x => x.ToString("X2")).ToArray()); }
    static byte[] H(string s) { return s.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => Convert.ToByte(x, 16)).ToArray(); }
    static byte[] Pad33(string s) { var b = new byte[33]; var h = H(s); Array.Copy(h, b, h.Length); return b; }
    static bool Same(byte[] a, byte[] b) { return a.Length == b.Length && a.SequenceEqual(b); }
    static List<int> Diff(byte[] a, byte[] b) { var d = new List<int>(); for (int i = 0; i < Math.Min(a.Length, b.Length); i++) if (a[i] != b[i]) d.Add(i); return d; }
    static void Frame(string name, byte[] got, byte[] want)
    {
        bool ok = Same(got, want);
        Check(ok, name + (ok ? "" : "\n     got  " + Hex(got) + "\n     want " + Hex(want)));
    }

    // ---- independent port of LLT (Native.cs struct order: Header[2] Effect Speed Brightness Zone1..4[3] Padding WaveLTR WaveRTL Unused[13]) ----
    // effect: "Static","Breath","WaveRTL","WaveLTR","Smooth"; speed: 1 Slowest..4 Fastest; brightness: 1 Low, 2 High
    static byte[] Llt(string effect, int speed, int brightness, byte[][] zones)
    {
        byte eff = (byte)(effect == "Static" ? 1 : effect == "Breath" ? 3 : (effect == "WaveRTL" || effect == "WaveLTR") ? 4 : effect == "Smooth" ? 6 : 0);
        byte spd = 0;
        if (effect != "Static") spd = (byte)speed;
        var z = new byte[4][];
        for (int i = 0; i < 4; i++) z[i] = new byte[] { 0xFF, 0xFF, 0xFF };
        if (effect == "Static" || effect == "Breath") for (int i = 0; i < 4; i++) z[i] = zones[i];
        var s = new List<byte> { 0xCC, 0x16, eff, spd, (byte)brightness };
        for (int i = 0; i < 4; i++) s.AddRange(z[i]);
        s.Add(0);                                             // Padding
        s.Add((byte)(effect == "WaveLTR" ? 1 : 0));           // WaveLTR
        s.Add((byte)(effect == "WaveRTL" ? 1 : 0));           // WaveRTL
        s.AddRange(new byte[13]);                             // Unused
        return s.ToArray();
    }
    static byte[] LltOff() { var s = new List<byte> { 0xCC, 0x16, 0, 0, 0 }; s.AddRange(new byte[12]); s.AddRange(new byte[] { 0, 0, 0 }); s.AddRange(new byte[13]); return s.ToArray(); }

    // ---- independent port of L5P build_payload(): effect "Static","Breath","Smooth","LeftWave","RightWave" ----
    static byte[] L5p(string effect, int speed, int brightness, byte[] rgb12)
    {
        var p = new byte[33];
        p[0] = 0xcc; p[1] = 0x16;
        switch (effect)
        {
            case "Static": p[2] = 0x01; break;
            case "Breath": p[2] = 0x03; break;
            case "Smooth": p[2] = 0x06; break;
            case "LeftWave": p[19] = 0x1; p[2] = 0x04; break;
            case "RightWave": p[18] = 0x1; p[2] = 0x04; break;
        }
        p[3] = (byte)speed; p[4] = (byte)brightness;
        if (effect == "Static" || effect == "Breath") Array.Copy(rgb12, 0, p, 5, 12);
        return p;
    }

    static Color C(byte r, byte g, byte b) { return Color.FromRgb(r, g, b); }
    static byte[][] Z(Color[] c) { return c.Select(x => new[] { x.R, x.G, x.B }).ToArray(); }
    static byte[] Flat(Color[] c) { return c.SelectMany(x => new[] { x.R, x.G, x.B }).ToArray(); }

    static int Main()
    {
        var rgbw = new[] { C(0xFF, 0, 0), C(0, 0xFF, 0), C(0, 0, 0xFF), C(0xFF, 0xFF, 0xFF) };
        var grad = new[] { C(0x0A, 0x14, 0x1E), C(0x28, 0x32, 0x3C), C(0x46, 0x50, 0x5A), C(0xA0, 0xB0, 0xC0) };

        Console.WriteLine("== Frames vs literal frames (hand-written from LLT Native.cs / Convert) ==");
        var st = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 3, 2, rgbw, FourZoneDirection.None);
        Frame("Static RGBW high", st, Pad33("CC 16 01 00 02 FF 00 00 00 FF 00 00 00 FF FF FF FF 00 00 00"));
        var br = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Breathing, 3, 1, grad, FourZoneDirection.None);
        Frame("Breathing speed 3 low", br, Pad33("CC 16 03 03 01 0A 14 1E 28 32 3C 46 50 5A A0 B0 C0 00 00 00"));
        var wl = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 4, 2, null, FourZoneDirection.LeftToRight);
        Frame("Wave LTR speed 4 high", wl, Pad33("CC 16 04 04 02 FF FF FF FF FF FF FF FF FF FF FF FF 00 01 00"));
        var wr = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 1, 1, rgbw, FourZoneDirection.RightToLeft);
        Frame("Wave RTL speed 1 low (zones ignored)", wr, Pad33("CC 16 04 01 01 FF FF FF FF FF FF FF FF FF FF FF FF 00 00 01"));
        var sm = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Smooth, 2, 2, null, FourZoneDirection.None);
        Frame("Smooth speed 2 high", sm, Pad33("CC 16 06 02 02 FF FF FF FF FF FF FF FF FF FF FF FF 00 00 00"));
        Frame("Off", LegionKeyboard4Zone.EncodeOff(), Pad33("CC 16"));
        var wd = LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 2, 2, null, FourZoneDirection.None);
        Check(wd[18] == 1 && wd[19] == 0, "Wave with direction None defaults to left-to-right");

        Console.WriteLine("\n== Frames vs LLT Convert() port (every effect x speed x brightness) ==");
        int n = 0, bad = 0;
        foreach (var e in new[] { "Static", "Breath", "WaveLTR", "WaveRTL", "Smooth" })
            for (int s = 1; s <= 4; s++)
                for (int b = 1; b <= 2; b++)
                {
                    FourZoneEffect fe = e == "Static" ? FourZoneEffect.Static : e == "Breath" ? FourZoneEffect.Breathing : e == "Smooth" ? FourZoneEffect.Smooth : FourZoneEffect.Wave;
                    FourZoneDirection d = e == "WaveLTR" ? FourZoneDirection.LeftToRight : e == "WaveRTL" ? FourZoneDirection.RightToLeft : FourZoneDirection.None;
                    var got = LegionKeyboard4Zone.EncodeState(fe, s, b, grad, d);
                    var want = Llt(e, s, b, Z(grad));
                    n++; if (!Same(got, want)) { bad++; Console.WriteLine("     mismatch " + e + " s" + s + " b" + b + ": " + Hex(got) + " vs " + Hex(want)); }
                }
        Check(bad == 0, n + " frames byte-identical to LLT Convert()");
        Frame("Off == LLT CreateOffState()", LegionKeyboard4Zone.EncodeOff(), LltOff());
        Check(Llt("Static", 1, 1, Z(rgbw)).Length == 33, "LLT struct is 33 bytes (= descriptorLength 0x21)");

        Console.WriteLine("\n== Frames vs L5P-Keyboard-RGB build_payload() port ==");
        for (int s = 1; s <= 4; s++)
            for (int b = 1; b <= 2; b++)
                Frame("Breathing s" + s + " b" + b + " identical to L5P Breath",
                      LegionKeyboard4Zone.EncodeState(FourZoneEffect.Breathing, s, b, grad, FourZoneDirection.None), L5p("Breath", s, b, Flat(grad)));
        // Documented differences between the two references (both accepted by the firmware per their users):
        //  Static: LLT sends speed 0, L5P sends its current speed (1..4)          -> only byte 3 differs
        //  Wave/Smooth: LLT fills zones with FF, L5P leaves them 00 (ignored)     -> only bytes 5..16 differ
        var d1 = Diff(LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 1, 2, rgbw, FourZoneDirection.None), L5p("Static", 1, 2, Flat(rgbw)));
        Check(d1.Count == 1 && d1[0] == 3, "Static vs L5P: only byte 3 (speed) differs [" + string.Join(",", d1) + "]");
        var d2 = Diff(LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 3, 2, null, FourZoneDirection.LeftToRight), L5p("RightWave", 3, 2, null));
        Check(d2.Count == 12 && d2.All(i => i >= 5 && i <= 16), "Wave LTR vs L5P RightWave: only zone bytes 5..16 differ (byte 18 set in both)");
        var d3 = Diff(LegionKeyboard4Zone.EncodeState(FourZoneEffect.Wave, 3, 2, null, FourZoneDirection.RightToLeft), L5p("LeftWave", 3, 2, null));
        Check(d3.Count == 12 && d3.All(i => i >= 5 && i <= 16), "Wave RTL vs L5P LeftWave: only zone bytes 5..16 differ (byte 19 set in both)");
        var d4 = Diff(LegionKeyboard4Zone.EncodeState(FourZoneEffect.Smooth, 4, 1, null, FourZoneDirection.None), L5p("Smooth", 4, 1, null));
        Check(d4.Count == 12 && d4.All(i => i >= 5 && i <= 16), "Smooth vs L5P: only zone bytes 5..16 differ");

        Console.WriteLine("\n== Validation ==");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 1, 0, rgbw, FourZoneDirection.None)), "brightness 0 rejected (use Off)");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 1, 3, rgbw, FourZoneDirection.None)), "brightness 3 rejected");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Breathing, 0, 1, rgbw, FourZoneDirection.None)), "speed 0 rejected");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Smooth, 5, 1, null, FourZoneDirection.None)), "speed 5 rejected");
        Check(!Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 0, 1, rgbw, FourZoneDirection.None)), "Static ignores speed");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Static, 1, 1, null, FourZoneDirection.None)), "Static without colours rejected");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState(FourZoneEffect.Breathing, 1, 1, new Color[3], FourZoneDirection.None)), "3 colours rejected");
        Check(Throws(() => LegionKeyboard4Zone.EncodeState((FourZoneEffect)2, 1, 1, rgbw, FourZoneDirection.None)), "unknown effect byte rejected");

        Console.WriteLine("\n== Catalog ==");
        var fz = LegionKeyboard4Zone.Models.ToList(); var sp = LegionKeyboard.Models.ToList(); var all = LegionKeyboards.Models.ToList();
        foreach (var m in all) Console.WriteLine("  {0,-16} {1,-62} {2} verified={3}", m.Module, m.Name, string.Join(",", m.Pids.Select(p => p.ToString("X4")).ToArray()), m.VerifiedOnHardware);
        Check(fz.Count == 11 && fz.All(m => !m.VerifiedOnHardware && m.Module == "legion-4zone" && m.Kind == DeviceKind.Keyboard && m.Vid == 0x048D), "11 4-zone entries (L5P list), all VerifiedOnHardware=false");
        Check(sp.Single(m => m.Pids.Contains(0xC988)).VerifiedOnHardware && sp.Where(m => !m.Pids.Contains(0xC988)).All(m => !m.VerifiedOnHardware), "Spectrum: only C988 verified");
        Check(all.All(m => m.Pids.All(p => (p & 0xFF00) == 0xC900)), "all PIDs match the LLT mask C9xx");
        Check(!fz.SelectMany(m => m.Pids).Intersect(sp.SelectMany(m => m.Pids)).Any(), "no PID in both families");
        Check(all.Count == fz.Count + sp.Count, "LegionKeyboards.Models = both lists");

        Console.WriteLine("\n== Detection rules (synthetic collections, nothing opened) ==");
        var none = new HashSet<int>();
        Check(LegionKeyboard4Zone.IsCandidate(Info("c985", 0xFF89, 0xCC, 33), none), "048D:C985 FF89/CC feat 33 -> 4-zone");
        Check(LegionKeyboard4Zone.IsCandidate(Info("c9aa", 0xFF89, 0xCC, 33), none), "unlisted 048D:C9AA feat 33 -> 4-zone (LLT mask rule)");
        Check(!LegionKeyboard4Zone.IsCandidate(Info("c988", 0xFF89, 0xCC, 33), none), "C988 (Spectrum PID) never 4-zone, even with a 33-byte collection");
        Check(!LegionKeyboard4Zone.IsCandidate(Info("c9aa", 0xFF89, 0xCC, 33), new HashSet<int> { 0xC9AA }), "PID with a 960-byte collection never 4-zone");
        Check(!LegionKeyboard4Zone.IsCandidate(Info("c988", 0xFF89, 0x07, 960), none), "960-byte collection is not 4-zone");
        Check(!LegionKeyboard4Zone.IsCandidate(Info("c185", 0xFF89, 0xCC, 33), none), "C1xx outside LLT mask");
        Check(!LegionKeyboard4Zone.IsCandidate(Info("c985", 0xFF00, 0x01, 33), none), "other vendor usage page rejected");
        Check(LegionKeyboard.PidFromPath(@"\\?\hid#vid_048d&pid_c988&col03#7&abc#{4d1e55b2}") == 0xC988 && LegionKeyboard.PidFromPath("x") == -1, "PidFromPath");

        Console.WriteLine("\n== Passive enumeration of this machine (HID caps only, nothing sent) ==");
        var col = Hid.Find("vid_048d");
        foreach (var i in col) Console.WriteLine("  pid={0:X4} {1}", LegionKeyboard.PidFromPath(i.Path), i);
        var fam = LegionKeyboards.DetectFamily();
        Console.WriteLine("  DetectFamily = " + fam + "   Spectrum.IsPresent=" + LegionKeyboard.IsPresent() + "   4Zone.IsPresent=" + LegionKeyboard4Zone.IsPresent());
        if (col.Any(i => LegionKeyboard.PidFromPath(i.Path) == 0xC988))
        {
            Check(fam == LegionKeyboardFamily.Spectrum, "attached C988 detected as Spectrum");
            Check(!LegionKeyboard4Zone.IsPresent(), "attached C988 NOT detected as 4-zone (4-zone code will never send to it)");
        }
        else Console.WriteLine("  (C988 not attached: skipping machine checks)");

        Console.WriteLine(fails == 0 ? "\nALL OK" : ("\n" + fails + " FAILURE(S)"));
        return fails == 0 ? 0 : 1;
    }

    static HidInfo Info(string pid, int page, int usage, int feat)
    {
        return new HidInfo { Path = @"\\?\hid#vid_048d&pid_" + pid + "&col01#x#{4d1e55b2-f16f-11cf-88cb-001111000030}", Product = "test", UsagePage = page, Usage = usage, FeatureLen = feat };
    }

    static bool Throws(Action a) { try { a(); return false; } catch (ArgumentException) { return true; } }
}
