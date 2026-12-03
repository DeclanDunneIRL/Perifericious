// Console harness for Audio\Eq.cs + Audio\EqPresets.cs (Equalizer APO config writer, Boost/headroom math, presets).
//   build: build.ps1 -Test eq -Src Audio\Eq.cs,Audio\EqPresets.cs
//   test-eq.exe     all checks. Every write goes to fresh temp folders (deleted at the end). The real Equalizer APO config
//                   (if any), %APPDATA%\OpenPeriph\eq and iCUE's folder are only READ. The registry is only READ.
// Expected file text is assembled by hand from Equalizer APO's syntax (wiki "Configuration reference" + source, see Eq.cs).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using OpenPeriph;

static class EqTest
{
    static int fails;
    const string NL = "\r\n";
    const string Hdr = "# OpenPeriph EQ - generated file, changes here are overwritten\r\n";
    const string IdxHdr = "# OpenPeriph EQ index - generated file, changes here are overwritten\r\n# One Include per playback device; each file starts with its own Device: line.\r\n";

    static void Check(bool ok, string what)
    {
        Console.WriteLine("  [{0}] {1}", ok ? "PASS" : "FAIL", what);
        if (!ok) fails++;
    }

    static void Throws<T>(Action a, string what) where T : Exception
    {
        try { a(); Check(false, what + " (no exception)"); }
        catch (T e) { Check(true, what + ": " + e.Message); }
        catch (Exception e) { Check(false, what + " (wrong exception " + e.GetType().Name + ": " + e.Message + ")"); }
    }

    static string Show(string s) { return string.Join("\n", s.TrimEnd().Split('\n').Select(l => "    | " + l.TrimEnd('\r'))); }

    static string NewTemp()
    {
        var d = Path.Combine(Path.GetTempPath(), "openperiph-eqtest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(d);
        temps.Add(d);
        return d;
    }
    static readonly List<string> temps = new List<string>();

    static string Rd(string dir, string rel) { return File.ReadAllText(Path.Combine(dir, rel), new UTF8Encoding(false)); }
    static bool NoBom(string path) { var b = File.ReadAllBytes(path); return !(b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF); }

    static ApoEndpoint Ep(string conn, string dev, string guid) { return new ApoEndpoint { ConnectionName = conn, DeviceName = dev, Guid = guid, State = 1 }; }

    static int Main()
    {
        try
        {
            LiveReadOnly();
            Matching();
            FileFormat();
            HeadroomMath();
            ConfigFolder();
            PerDevice();
            Legacy();
            Hardening();
            Presets();
        }
        finally { foreach (var d in temps) try { Directory.Delete(d, true); } catch { } }
        Console.WriteLine();
        Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : fails + " CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ registry (read-only) + not-installed path
    static void LiveReadOnly()
    {
        Console.WriteLine("== Live, read-only: Equalizer APO + playback endpoints ==");
        Console.WriteLine("  IsInstalled = {0}, ConfigDir = {1}, Configurator = {2}", EqualizerApo.IsInstalled, EqualizerApo.ConfigDir ?? "(null)", EqualizerApo.ConfiguratorPath ?? "(null)");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var all = EqualizerApo.ListOutputs(true);
        var active = EqualizerApo.ListOutputs(false);
        Console.WriteLine("  ListOutputs: {0} known, {1} active ({2} ms)", all.Count, active.Count, sw.ElapsedMilliseconds);
        foreach (var e in all)
            Console.WriteLine("    {0}{1,-58} state=0x{2:X8} apo={3} enhOff={4}  {5}", e.IsDefault ? "*" : " ", e.DisplayName, e.State, e.ApoEnabled, e.EnhancementsDisabled, e.Guid);
        Check(all.Count >= active.Count && active.All(e => e.IsActive), "active list is a subset of the known list");
        Check(all.All(e => e.Guid != null && e.Guid.StartsWith("{") && !string.IsNullOrEmpty(e.DeviceName)), "every endpoint has a {GUID} and a device name");
        Check(active.Count(e => e.IsDefault) <= 1, "at most one default playback device");
        var voids = EqualizerApo.FindOutputs(EqualizerApo.DeviceName, true);
        Console.WriteLine("  pack name \"{0}\" matches: {1}", EqualizerApo.DeviceName, string.Join(" | ", voids.Select(v => v.DisplayName)));
        Check(voids.Count >= 1, "the VOID pack name matches the VOID endpoint (APO word matching)");
        if (!EqualizerApo.IsInstalled)
        {
            Check(all.All(e => !e.ApoEnabled), "no endpoint carries an Equalizer APO CLSID (not installed)");
            Check(EqualizerApo.ReadCurrent() == null && EqualizerApo.ReadFor("Bose") == null, "ReadCurrent()/ReadFor() are null when not installed");
            Check(EqualizerApo.StatusFor(EqualizerApo.DeviceName) == ApoStatus.NotInstalled, "StatusFor(name) = NotInstalled");
            Check(active.Count == 0 || EqualizerApo.StatusFor(active[0]) == ApoStatus.NotInstalled, "StatusFor(endpoint) = NotInstalled");
            Check(ApoSetupGuide.Recheck(active.FirstOrDefault()) == ApoStatus.NotInstalled, "ApoSetupGuide.Recheck = NotInstalled");
            Throws<DeviceException>(() => EqualizerApo.Apply(new double[10], "x"), "Apply throws DeviceException when not installed");
            Throws<DeviceException>(() => EqualizerApo.ApplyFor(new EqSettings(), "Bose"), "ApplyFor(settings) throws DeviceException when not installed");
            if (active.Count > 0) Throws<DeviceException>(() => EqualizerApo.Apply(new EqSettings(), active[0]), "Apply(endpoint) throws DeviceException when not installed");
            EqualizerApo.RemoveAll(); EqualizerApo.Remove(active.FirstOrDefault());
            Check(true, "RemoveAll()/Remove() are no-ops when not installed");
        }
        else Console.WriteLine("  (Equalizer APO is installed - NOT writing to the real config; temp folders only)");
        var steps = ApoSetupGuide.Steps("Headphones (Bose NC 700 HP)");
        foreach (var s in steps) Console.WriteLine("    - " + s);
        Check(steps.Length == 4 && steps[1].Contains("\"Headphones (Bose NC 700 HP)\"") && ApoSetupGuide.DownloadUrl == "https://sourceforge.net/projects/equalizerapo/", "install guide: 4 steps, device named, official URL");
        Check(EqualizerApo.Describe(ApoStatus.NotEnabledOnDevice, "X").Contains("Configurator"), "status text for 'not ticked' mentions the Configurator");
    }

    // ------------------------------------------------------------------ Device: matching (port of DeviceFilterFactory::matchDevice)
    static void Matching()
    {
        Console.WriteLine("== APO Device: pattern matching ==");
        var dev = "Headset Earphone CORSAIR VOID WIRELESS v2 Gaming Headset {d5a9d866-feea-4f5b-b2a0-590e44399141}";
        Check(EqualizerApo.MatchDevice(dev, "CORSAIR VOID WIRELESS v2"), "all words found (pack name)");
        Check(EqualizerApo.MatchDevice(dev, "corsair void"), "case-insensitive");
        Check(EqualizerApo.MatchDevice(dev, "all"), "'all' matches");
        Check(!EqualizerApo.MatchDevice(dev, "CORSAIR VIRTUOSO"), "a missing word fails");
        Check(EqualizerApo.MatchDevice(dev, "Bose; VOID"), "';' separates alternatives");
        Check(EqualizerApo.MatchDevice(dev, "{d5a9d866-feea-4f5b-b2a0-590e44399141}"), "GUID word matches the GUID");
        Check(!EqualizerApo.MatchDevice(dev, "d5a9d866"), "a word without '{' is matched against the string WITHOUT the GUID");
        Check(EqualizerApo.MatchDevice(dev, "Wireless v2 {d5a9d866"), "partial GUID word with '{' matches");
        Check(!EqualizerApo.MatchDevice(dev, ""), "empty pattern matches nothing");
        var e = Ep("Headphones", "Bose NC 700 HP", "{cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}");
        Check(EqualizerApo.DevicePatternFor(e) == "Headphones Bose NC 700 HP {cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}", "Device: value = connection + device + GUID (as APO's Editor writes it)");
        var odd = Ep("Speakers", "Odd;Name\tX", "{00000000-0000-0000-0000-000000000001}");
        Check(EqualizerApo.DevicePatternFor(odd) == "Speakers Odd Name X {00000000-0000-0000-0000-000000000001}" && EqualizerApo.MatchDevice(odd.DeviceString, EqualizerApo.DevicePatternFor(odd)),
              "';' and control characters become spaces and the pattern still matches its endpoint");
        Check(EqualizerApo.FileFor(e) == "openperiph\\bose-nc-700-hp-headphones-cb8d6a53.txt", "endpoint file = openperiph\\<device>-<connection>-<guid8>.txt");
        Check(EqualizerApo.FileFor(EqualizerApo.DeviceName) == "openperiph\\corsair-void-wireless-v2.txt", "name file = openperiph\\<slug>.txt");
    }

    // ------------------------------------------------------------------ exact file text
    static void FileFormat()
    {
        Console.WriteLine("== Per-device file format (byte-exact) ==");
        var g = new double[] { 5.4962406015037573, 3.7, 2, 0, -1.25, 0, 0, 0, -20, 15 };
        var text = EqualizerApo.BuildDeviceFile(EqualizerApo.DeviceName, new EqSettings { Gains = g, Label = "Movie Theater" });
        Console.WriteLine(Show(text));
        Check(text == Hdr + "# preset: Movie Theater" + NL + "# boost: 0 dB (headroom 12 dB)" + NL + "Device: CORSAIR VOID WIRELESS v2" + NL + "Preamp: -12 dB" + NL
              + "GraphicEQ: 32 5.5; 64 3.7; 125 2; 250 0; 500 -1.25; 1000 0; 2000 0; 4000 0; 8000 -12; 16000 12" + NL,
              "graphic only: Device, Preamp = -max(positive gain) after clamping (15 -> 12), GraphicEQ 'f g; ...', invariant culture");

        var s = new EqSettings { Gains = new double[10], Label = "PEQ test", BoostDb = 3 };
        s.Bands.Add(new EqBand(EqFilterType.Peak, 1000, 3, 1.41));
        s.Bands.Add(new EqBand(EqFilterType.LowShelf, 105, -4.5, 0.71));
        s.Bands.Add(new EqBand(EqFilterType.HighShelf, 12.345 * 1000, 2.25, 0.7071));
        s.Bands.Add(new EqBand(EqFilterType.Peak, 12.345, -2, 30));   // freq with 3 decimals + Q out of range
        var e = Ep("Headphones", "Bose NC 700 HP", "{cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}");
        text = EqualizerApo.BuildDeviceFile(EqualizerApo.DevicePatternFor(e), s);
        Console.WriteLine(Show(text));
        var lines = text.Split(new[] { NL }, StringSplitOptions.None);
        Check(lines[3] == "Device: Headphones Bose NC 700 HP {cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}", "Device line with GUID");
        Check(lines[6] == "Filter: ON PK Fc 1000 Hz Gain 3 dB Q 1.41", "PK line = wiki 'ON PK Fc <f> Hz Gain <g> dB Q <q>'");
        Check(lines[7] == "Filter: ON LSC Fc 105 Hz Gain -4.5 dB Q 0.71", "LSC line with Q (APO 1.2.1+)");
        Check(lines[8] == "Filter: ON HSC Fc 12345 Hz Gain 2.25 dB Q 0.707", "HSC line, Q rounded to 3 decimals");
        Check(lines[9] == "Filter: ON PK Fc 20 Hz Gain -2 dB Q 10", "freq clamped to 20 Hz, Q clamped to 10");
        Check(!lines.Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"Fc \d+\.\d{3} Hz")), "no frequency with exactly 3 decimals (APO reads 'x.yyy' as thousands)");
        var fc = EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = new double[10], Bands = new List<EqBand> { new EqBand(EqFilterType.Peak, 12.345, 1, 1) } });
        Check(fc.Contains("Fc 20 Hz"), "12.345 Hz -> clamped, never written as '12.345'");
        var fc2 = EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = new double[10], Bands = new List<EqBand> { new EqBand(EqFilterType.Peak, 1234.567, 1, 1) } });
        Check(fc2.Contains("Fc 1234.57 Hz"), "1234.567 Hz -> '1234.57' (2 decimals)");
        Check(lines[4].StartsWith("Preamp: ") && lines[2].StartsWith("# boost: 3 dB"), "boost recorded in a comment, applied via Preamp");

        string pat;
        var back = EqualizerApo.ParseDeviceFile(text, out pat);
        Check(pat == EqualizerApo.DevicePatternFor(e) && back.Label == "PEQ test" && back.BoostDb == 3 && back.Bands.Count == 4
              && back.Bands[0].Type == EqFilterType.Peak && back.Bands[1].Type == EqFilterType.LowShelf && back.Bands[2].Type == EqFilterType.HighShelf
              && back.Bands[2].FreqHz == 12345 && back.Bands[2].Q == 0.707 && back.Bands[1].GainDb == -4.5, "parse round-trips Device, label, boost and every band");
        Check(EqualizerApo.BuildDeviceFile(pat, back) == text, "write(parse(file)) is byte-identical");
        Throws<ArgumentException>(() => EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = new double[9] }), "9 gains rejected");
        var neg = EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = Enumerable.Repeat(-3.0, 10).ToArray() });
        Check(neg.Contains("Preamp: 0 dB" + NL) && neg.Contains("# preset: custom"), "all-cut EQ -> 'Preamp: 0 dB' (never '-0'); null label -> 'custom'");
        var nan = EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = new double[] { double.NaN, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, BoostDb = double.NaN });
        Check(nan.Contains("GraphicEQ: 32 0;") && nan.Contains("# boost: 0 dB"), "NaN gain / boost -> 0");
        Check(!EqualizerApo.BuildDeviceFile("X", new EqSettings { Gains = new double[10], Label = "a\r\nDevice: all" }).Contains(NL + "Device: all"), "a label cannot inject a config line");
        Check(Encoding.UTF8.GetByteCount(text) == text.Length, "file text is pure ASCII for ASCII names");
    }

    // ------------------------------------------------------------------ boost / headroom
    static void HeadroomMath()
    {
        Console.WriteLine("== Boost / headroom ==");
        Func<double[], double, EqHeadroom> A = (g, b) => EqMath.Analyze(new EqSettings { Gains = g, BoostDb = b });
        var six = new double[] { 6, 5, 4, 2, 0, 0, 0, 0, 0, 0 };
        var h = A(six, 0);
        Console.WriteLine("  bass +6, boost 0 : peak {0} headroom {1} preamp {2} net {3} risk {4} - {5}", h.PeakDb, h.HeadroomDb, h.PreampDb, h.NetPeakDb, h.Risk, h.Summary);
        Check(h.PeakDb == 6 && h.HeadroomDb == 6 && h.PreampDb == -6 && h.NetPeakDb == 0 && h.Risk == EqClipRisk.None, "boost 0: preamp = -max(positive gain) = -6, no clip risk");
        h = A(six, 4);
        Check(h.PreampDb == -2 && h.NetPeakDb == 4 && h.Risk == EqClipRisk.High, "boost 4: preamp = 4 - 6 = -2 dB, net peak +4, risk High");
        h = A(six, 2.5);
        Check(h.PreampDb == -3.5 && h.Risk == EqClipRisk.Low, "boost 2.5: preamp -3.5, risk Low");
        h = A(new double[10], 12);
        Check(h.PreampDb == 12 && h.HeadroomDb == 0, "flat + boost 12: preamp +12 (headroom 0)");
        h = A(Enumerable.Repeat(-3.0, 10).ToArray(), 3);
        Check(h.PreampDb == 3 && h.HeadroomDb == 0, "all-cut EQ adds no headroom: preamp = boost");
        h = A(new double[10], 20);
        Check(h.BoostDb == 12 && h.PreampDb == 12, "boost clamped to +12");
        h = A(new double[10], -5);
        Check(h.BoostDb == 0 && h.PreampDb == 0 && h.Risk == EqClipRisk.None, "negative boost clamped to 0");
        Check(EqMath.ClipRisk(0) == EqClipRisk.None && EqMath.ClipRisk(3) == EqClipRisk.Low && EqMath.ClipRisk(3.5) == EqClipRisk.High, "risk thresholds: 0 none, <=3 low, >3 high");
        // parametric: the curve peak, not just the biggest single gain
        var pk = new EqSettings { Gains = new double[10] }; pk.Bands.Add(new EqBand(EqFilterType.Peak, 1000, 6, 1.41));
        h = EqMath.Analyze(pk);
        Check(Math.Abs(h.PeakDb - 6) <= 0.02, "PK +6 dB @1 kHz: headroom 6 dB (" + h.PeakDb + ")");
        Check(Math.Abs(EqMath.BandDb(pk.Bands[0], 1000) - 6) < 1e-6, "biquad magnitude at Fc = gain (APO BiQuad.cpp coefficients)");
        var stack = new EqSettings { Gains = new double[] { 0, 0, 0, 0, 0, 4, 0, 0, 0, 0 } }; stack.Bands.Add(new EqBand(EqFilterType.Peak, 1000, 4, 1));
        h = EqMath.Analyze(stack);
        Check(Math.Abs(h.PeakDb - 8) <= 0.02 && h.PreampDb == -h.PeakDb, "graphic +4 and PK +4 at 1 kHz stack: headroom 8 dB, not 4 (" + h.PeakDb + ")");
        var ls = new EqSettings { Gains = new double[10] }; ls.Bands.Add(new EqBand(EqFilterType.LowShelf, 100, 6, 0.71));
        h = EqMath.Analyze(ls);
        Check(h.PeakDb > 5.7 && h.PeakDb <= 6.01, "LSC +6 @100 Hz: headroom ~6 dB (" + h.PeakDb + ")");
        var hs = new EqSettings { Gains = new double[10] }; hs.Bands.Add(new EqBand(EqFilterType.HighShelf, 8000, -6, 0.71));
        h = EqMath.Analyze(hs);
        Check(h.PeakDb <= 0.05 && h.PreampDb == -h.PeakDb, "a cut-only shelf (Q 0.71) needs only its tiny RBJ overshoot as headroom (" + h.PeakDb + " dB)");
        var hs2 = new EqSettings { Gains = new double[10] }; hs2.Bands.Add(new EqBand(EqFilterType.HighShelf, 8000, -6, 0.5));
        h = EqMath.Analyze(hs2);
        Check(h.PeakDb == 0 && h.PreampDb == 0, "a cut-only shelf with Q 0.5 (no overshoot) needs no headroom");
        Check(EqualizerApo.BoostWarning.Contains("damage your hearing") && EqualizerApo.NoLimiterNote.Contains("No limiter"), "boost warning and no-limiter note present");
    }

    // ------------------------------------------------------------------ config.txt + index (temp folder)
    static void ConfigFolder()
    {
        Console.WriteLine("== config.txt Include + index (temp folder) ==");
        var tmp = NewTemp();
        var cfg = Path.Combine(tmp, "config.txt");
        const string user = "Device: all\r\nPreamp: -6 dB\r\nInclude: example.txt\r\n";
        File.WriteAllText(cfg, user);
        Check(EqualizerApo.ReadCurrent(tmp) == null, "ReadCurrent(empty dir) = null");
        var g = new double[] { 5.4962406015037573, 3.7, 2, 0, -1.25, 0, 0, 0, -20, 15 };
        EqualizerApo.Apply(g, "Movie Theater", tmp);
        EqualizerApo.Apply(g, "Movie Theater", tmp);   // second apply must not duplicate the Include line
        Check(File.ReadAllText(cfg) == user + "Include: openperiph.txt\r\n", "config.txt = user's bytes + exactly one 'Include: openperiph.txt' (idempotent)");
        Check(Rd(tmp, "openperiph.txt") == IdxHdr + "Include: openperiph\\corsair-void-wireless-v2.txt\r\n", "index = header + one Include per device");
        var dev = Rd(tmp, "openperiph\\corsair-void-wireless-v2.txt");
        Check(dev == EqualizerApo.BuildDeviceFile(EqualizerApo.DeviceName, new EqSettings { Gains = g, Label = "Movie Theater" }), "device file = BuildDeviceFile text");
        Check(NoBom(cfg) && NoBom(Path.Combine(tmp, "openperiph.txt")) && NoBom(Path.Combine(tmp, "openperiph\\corsair-void-wireless-v2.txt")), "no UTF-8 BOM anywhere (APO would read it as part of the first key)");
        var back = EqualizerApo.ReadCurrent(tmp);
        Check(back != null && back.Length == 10 && Math.Abs(back[0] - 5.5) < 1e-9 && back[8] == -12 && back[9] == 12, "ReadCurrent round-trips (clamped)");
        Check(EqualizerApo.ReadCurrentLabel(tmp) == "Movie Theater", "ReadCurrentLabel round-trips");
        // the legacy gains-only overload keeps the device's Boost and parametric bands
        var full = new EqSettings { Gains = new double[10], BoostDb = 5, Label = "X" }; full.Bands.Add(new EqBand(EqFilterType.Peak, 3000, 2, 1));
        EqualizerApo.ApplyTo(tmp, full, EqualizerApo.DeviceName, null);
        EqualizerApo.Apply(new double[] { 1, 1, 1, 1, 1, 1, 1, 1, 1, 1 }, "Ones", tmp);
        var s = EqualizerApo.ReadFor(tmp, EqualizerApo.DeviceName);
        Check(s.BoostDb == 5 && s.Bands.Count == 1 && s.Gains[0] == 1 && s.Label == "Ones", "Apply(gains) keeps Boost + parametric bands");
        Throws<ArgumentException>(() => EqualizerApo.Apply(new double[9], "bad", tmp), "9 gains rejected");
        Throws<ArgumentException>(() => EqualizerApo.Apply(new double[10], "bad", tmp, "a\nb"), "device name with a newline rejected");

        // config.txt without a final newline / missing config.txt
        var t2 = NewTemp();
        File.WriteAllText(Path.Combine(t2, "config.txt"), "Preamp: -3 dB");
        EqualizerApo.Apply(new double[10], "flat", t2);
        Check(File.ReadAllText(Path.Combine(t2, "config.txt")) == "Preamp: -3 dB\r\nInclude: openperiph.txt\r\n", "no final newline: one CRLF added before our line");
        var t3 = NewTemp();
        EqualizerApo.Apply(new double[10], "flat", t3);
        Check(File.ReadAllText(Path.Combine(t3, "config.txt")) == "Include: openperiph.txt\r\n", "missing config.txt is created with just our Include");
        // an existing Include line written differently is recognised
        var t4 = NewTemp();
        File.WriteAllText(Path.Combine(t4, "config.txt"), "  Include:OPENPERIPH.TXT  \n");
        EqualizerApo.Apply(new double[10], "flat", t4);
        Check(File.ReadAllText(Path.Combine(t4, "config.txt")) == "  Include:OPENPERIPH.TXT  \n", "existing (differently spaced/cased) Include line is left alone");
        // BOM + ANSI bytes in the user's config survive untouched
        var t5 = NewTemp();
        var userBytes = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'#', (byte)' ', 0xE9, (byte)'\r', (byte)'\n', (byte)'P', (byte)'r', (byte)'e', (byte)'a', (byte)'m', (byte)'p', (byte)':', (byte)' ', (byte)'0', (byte)' ', (byte)'d', (byte)'B', (byte)'\n' };
        File.WriteAllBytes(Path.Combine(t5, "config.txt"), userBytes);
        EqualizerApo.Apply(new double[10], "flat", t5);
        var after = File.ReadAllBytes(Path.Combine(t5, "config.txt"));
        Check(after.Take(userBytes.Length).SequenceEqual(userBytes) && Encoding.ASCII.GetString(after, userBytes.Length, after.Length - userBytes.Length) == "Include: openperiph.txt\r\n", "user bytes (BOM, ANSI, LF) kept exactly; our line appended");

        // config check: Device gating + the user's own Preamp
        var t6 = NewTemp();
        File.WriteAllText(Path.Combine(t6, "config.txt"), "Preamp: -6 dB\r\nDevice: Speakers Realtek\r\nPreamp: -2 dB\r\nInclude: openperiph.txt\r\n");
        var r = EqualizerApo.CheckConfig(t6);
        foreach (var n in r.Notes) Console.WriteLine("    note: " + n);
        Check(r.Included && r.GatedByDevice == "Speakers Realtek" && r.OtherPreampDb == -6 && r.Notes.Count == 2, "CheckConfig: Include behind 'Device: Speakers Realtek' flagged; -6 dB user preamp reported (gated -2 ignored)");
        r = EqualizerApo.CheckConfig(tmp);
        Check(r.Included && r.GatedByDevice == null && r.OtherPreampDb == -6, "CheckConfig: 'Device: all' does not gate");

        // RemoveAll: only our line and our files go
        EqualizerApo.RemoveAll(tmp);
        Check(File.ReadAllText(cfg) == user && !File.Exists(Path.Combine(tmp, "openperiph.txt")) && !Directory.Exists(Path.Combine(tmp, "openperiph")), "RemoveAll restores config.txt byte-exact and deletes our files");
        EqualizerApo.RemoveAll(t5);
        Check(File.ReadAllBytes(Path.Combine(t5, "config.txt")).SequenceEqual(userBytes), "RemoveAll keeps BOM/ANSI user bytes exact");

        // a foreign openperiph.txt is never overwritten
        var t7 = NewTemp();
        File.WriteAllText(Path.Combine(t7, "openperiph.txt"), "Preamp: -1 dB\r\n");
        Throws<DeviceException>(() => EqualizerApo.Apply(new double[10], "flat", t7), "foreign openperiph.txt -> DeviceException");
        Check(File.ReadAllText(Path.Combine(t7, "openperiph.txt")) == "Preamp: -1 dB\r\n", "foreign openperiph.txt unchanged");
    }

    // ------------------------------------------------------------------ several devices
    static void PerDevice()
    {
        Console.WriteLine("== Per-device EQ (temp folder, fake endpoints) ==");
        var tmp = NewTemp();
        File.WriteAllText(Path.Combine(tmp, "config.txt"), "Preamp: -6 dB\r\n");
        var bose = Ep("Headphones", "Bose NC 700 HP", "{cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}");
        var vd = Ep("Headset Earphone", "CORSAIR VOID WIRELESS v2 Gaming Headset", "{d5a9d866-feea-4f5b-b2a0-590e44399141}");
        var razer = Ep("Speakers", "Razer BlackShark V2 HS USB", "{83330d04-cccb-4166-b321-25a18e05ebcb}");
        var known = new List<ApoEndpoint> { bose, vd, razer };

        EqualizerApo.ApplyTo(tmp, new EqSettings { Gains = new double[] { 6, 5, 4, 2, 0, 0, 0, 0, 0, 0 }, Label = "Bass Boost", BoostDb = 2 }, bose, known);
        EqualizerApo.ApplyTo(tmp, new EqSettings { Gains = new double[] { -4, -3, -2, -1, 0, 2, 3.5, 4, 2, 0 }, Label = "Vocal / Clear Chat" }, razer, known);
        Check(Rd(tmp, "openperiph.txt") == IdxHdr + "Include: openperiph\\bose-nc-700-hp-headphones-cb8d6a53.txt\r\nInclude: openperiph\\razer-blackshark-v2-hs-usb-speakers-83330d04.txt\r\n",
              "two devices -> two files, index sorted by file name");
        Check(Rd(tmp, "openperiph\\bose-nc-700-hp-headphones-cb8d6a53.txt").Contains("Device: Headphones Bose NC 700 HP {cb8d6a53-4b0e-4caa-beb4-3cd25b63c01d}\r\nPreamp: -4 dB\r\n"), "Bose: own Device line, preamp = 2 - 6 = -4");
        Check(EqualizerApo.Read(tmp, bose).Label == "Bass Boost" && EqualizerApo.Read(tmp, razer).Label == "Vocal / Clear Chat", "each device reads back its own EQ");
        Check(File.ReadAllText(Path.Combine(tmp, "config.txt")) == "Preamp: -6 dB\r\nInclude: openperiph.txt\r\n", "still one Include line for any number of devices");

        // name target (pack) then the same headset as an endpoint: one file per device
        EqualizerApo.ApplyTo(tmp, new EqSettings { Gains = new double[10], Label = "Flat" }, EqualizerApo.DeviceName, known);
        Check(EqualizerApo.Read(tmp, vd) != null && EqualizerApo.Read(tmp, vd).Label == "Flat", "endpoint read falls back to the pack-name file that matches it");
        EqualizerApo.ApplyTo(tmp, new EqSettings { Gains = new double[10], Label = "FPS Footsteps" }, vd, known);
        var files = EqualizerApo.DeviceFiles(tmp).Select(Path.GetFileName).ToList();
        Console.WriteLine("    files: " + string.Join(", ", files));
        Check(!files.Contains("corsair-void-wireless-v2.txt") && files.Contains("corsair-void-wireless-v2-gaming-headset-d5a9d866.txt") && files.Count == 3,
              "endpoint write replaced the pack-name file for the same headset (never two EQs on one device)");
        Check(EqualizerApo.ReadFor(tmp, EqualizerApo.DeviceName) == null && EqualizerApo.Read(tmp, vd).Label == "FPS Footsteps", "VOID now read from its endpoint file");
        EqualizerApo.ApplyTo(tmp, new EqSettings { Gains = new double[10], Label = "Flat" }, EqualizerApo.DeviceName, known);
        Check(EqualizerApo.DeviceFiles(tmp).Count == 3 && EqualizerApo.Read(tmp, vd).Label == "Flat", "and the other way round");

        // Remove one device
        EqualizerApo.RemoveMatching(tmp, bose.DeviceString);
        Check(Rd(tmp, "openperiph.txt") == IdxHdr + "Include: openperiph\\corsair-void-wireless-v2.txt\r\nInclude: openperiph\\razer-blackshark-v2-hs-usb-speakers-83330d04.txt\r\n"
              && EqualizerApo.Read(tmp, bose) == null, "removing one device deletes only its file and rewrites the index");
    }

    // ------------------------------------------------------------------ restore details, narrowing, concurrency
    static void Hardening()
    {
        Console.WriteLine("== Restore details / shared-file narrowing / concurrent writes (temp folders) ==");
        // config.txt without a trailing newline: we add CRLF before our line and RemoveAll takes it away again
        var a = NewTemp();
        var noNl = Encoding.ASCII.GetBytes("Preamp: -3 dB");
        File.WriteAllBytes(Path.Combine(a, "config.txt"), noNl);
        EqualizerApo.Apply(new double[10], "flat", a);
        Check(File.ReadAllText(Path.Combine(a, "config.txt")) == "Preamp: -3 dB" + NL + "Include: openperiph.txt" + NL, "no trailing newline: CRLF added before our Include");
        EqualizerApo.RemoveAll(a);
        Check(File.ReadAllBytes(Path.Combine(a, "config.txt")).SequenceEqual(noNl), "RemoveAll also removes the CRLF we added (byte-exact)");

        // no config.txt at all: we create it, RemoveAll deletes it again
        var b = NewTemp();
        EqualizerApo.Apply(new double[10], "flat", b);
        Check(File.Exists(Path.Combine(b, "config.txt")), "missing config.txt is created");
        EqualizerApo.RemoveAll(b);
        Check(!File.Exists(Path.Combine(b, "config.txt")) && !Directory.EnumerateFileSystemEntries(b).Any(), "RemoveAll deletes the config.txt we created (folder empty again)");

        // the user added a line to the config.txt we created: it is kept
        var b2 = NewTemp();
        EqualizerApo.Apply(new double[10], "flat", b2);
        File.AppendAllText(Path.Combine(b2, "config.txt"), "Preamp: -1 dB" + NL);
        EqualizerApo.RemoveAll(b2);
        Check(File.Exists(Path.Combine(b2, "config.txt")) && File.ReadAllText(Path.Combine(b2, "config.txt")) == "Preamp: -1 dB" + NL, "a created config.txt the user added to is kept (only our line goes)");

        // a pack-name file shared by two endpoints: removing / rewriting one keeps the other's EQ
        var c = NewTemp();
        File.WriteAllText(Path.Combine(c, "config.txt"), "");
        var v1 = Ep("Headset Earphone", "CORSAIR VOID WIRELESS v2 Gaming Headset", "{d5a9d866-feea-4f5b-b2a0-590e44399141}");
        var v2 = Ep("Headphones", "CORSAIR VOID WIRELESS v2 Gaming Headset", "{11111111-2222-3333-4444-555555555555}");
        var known = new List<ApoEndpoint> { v1, v2 };
        EqualizerApo.ApplyTo(c, new EqSettings { Gains = new double[] { 3, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, Label = "Shared" }, EqualizerApo.DeviceName, known);
        Check(EqualizerApo.Read(c, v1).Label == "Shared" && EqualizerApo.Read(c, v2).Label == "Shared", "pack-name file serves both endpoints");
        EqualizerApo.RemoveMatching(c, v1.DeviceString, known);
        Check(EqualizerApo.Read(c, v1) == null && EqualizerApo.Read(c, v2) != null && EqualizerApo.Read(c, v2).Label == "Shared",
              "removing one endpoint narrows the shared file: the other keeps its EQ (own per-GUID copy)");
        EqualizerApo.ApplyTo(c, new EqSettings { Gains = new double[10], Label = "Shared2" }, EqualizerApo.DeviceName, known);
        EqualizerApo.ApplyTo(c, new EqSettings { Gains = new double[10], Label = "Own" }, v1, known);
        Check(EqualizerApo.Read(c, v1).Label == "Own" && EqualizerApo.Read(c, v2) != null && EqualizerApo.Read(c, v2).Label == "Shared2",
              "an endpoint write replacing the shared file keeps the other endpoint's EQ");

        // concurrent writers (UI clicks on worker threads): no exception, index and files consistent
        var d = NewTemp();
        File.WriteAllText(Path.Combine(d, "config.txt"), "Preamp: -6 dB" + NL);
        var eps = new List<ApoEndpoint>();
        for (int i = 0; i < 4; i++) eps.Add(Ep("Speakers", "Test Device " + i, "{0000000" + i + "-0000-0000-0000-000000000000}"));
        Exception err = null;
        var gate = new object();
        var tasks = new List<Task>();
        for (int i = 0; i < 40; i++)
        {
            int n = i;
            tasks.Add(Task.Run(() =>
            {
                try
                {
                    var e = eps[n % eps.Count];
                    if (n % 7 == 6) EqualizerApo.RemoveMatching(d, e.DeviceString, eps);
                    else EqualizerApo.ApplyTo(d, new EqSettings { Gains = new double[10], Label = "T" + n }, e, eps);
                }
                catch (Exception ex) { lock (gate) { if (err == null) err = ex; } }
            }));
        }
        Task.WaitAll(tasks.ToArray());
        Check(err == null, "40 concurrent writes/removes: no exception" + (err == null ? "" : " (" + err.GetType().Name + ": " + err.Message + ")"));
        var bs = new string((char)92, 1);
        var files = EqualizerApo.DeviceFiles(d).Select(f => "Include: " + EqualizerApo.FolderName + bs + Path.GetFileName(f)).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        var idx = File.ReadAllText(Path.Combine(d, "openperiph.txt")).Split(new[] { NL }, StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("Include:")).ToList();
        Check(files.SequenceEqual(idx, StringComparer.OrdinalIgnoreCase), "index lists exactly the device files that exist (" + files.Count + ")");
        Check(!Directory.EnumerateFiles(d, "*.tmp", SearchOption.AllDirectories).Any(), "no temp files left behind");
        Check(File.ReadAllText(Path.Combine(d, "config.txt")) == "Preamp: -6 dB" + NL + "Include: openperiph.txt" + NL, "still exactly one Include line");
        EqualizerApo.RemoveAll(d);
        Check(File.ReadAllText(Path.Combine(d, "config.txt")) == "Preamp: -6 dB" + NL, "RemoveAll after the concurrent run restores config.txt");
    }

    // ------------------------------------------------------------------ pre-0.2 layout migration
    static void Legacy()
    {
        Console.WriteLine("== Legacy layout migration (temp folder) ==");
        var tmp = NewTemp();
        const string user = "Preamp: -6 dB\r\nInclude: example.txt\r\n";
        File.WriteAllText(Path.Combine(tmp, "config.txt"), user + "\r\nInclude: openperiph.txt\r\n\r\nInclude: openperiph-razer-blackshark-v2-hs-usb.txt\r\n");
        File.WriteAllText(Path.Combine(tmp, "openperiph.txt"), "# Written by OpenPeriph - preset: Pure Direct\r\nDevice: CORSAIR VOID WIRELESS v2\r\nPreamp: -2 dB\r\nGraphicEQ: 32 2; 64 0; 125 0; 250 0; 500 0; 1000 0; 2000 0; 4000 0; 8000 0; 16000 0\r\n");
        File.WriteAllText(Path.Combine(tmp, "openperiph-razer-blackshark-v2-hs-usb.txt"), "# Written by OpenPeriph - preset: FPS\r\nDevice: Razer BlackShark V2 HS USB\r\nPreamp: 0 dB\r\nGraphicEQ: 32 -3; 64 0; 125 0; 250 0; 500 0; 1000 0; 2000 0; 4000 0; 8000 0; 16000 0\r\n");
        Check(EqualizerApo.ReadCurrentLabel(tmp) == "Pure Direct" && EqualizerApo.ReadCurrent(tmp)[0] == 2, "old single-file VOID EQ still reads before migration");
        Check(EqualizerApo.ReadCurrentLabel(tmp, "Razer BlackShark V2 HS USB") == "FPS", "old per-device file still reads before migration");
        EqualizerApo.Apply(new double[10], "Flat", tmp, "Bose NC 700 HP");
        Check(File.ReadAllText(Path.Combine(tmp, "config.txt")) == user + "\r\nInclude: openperiph.txt\r\n\r\n", "config.txt: old per-device Include removed, ours kept, user's lines untouched");
        Check(!File.Exists(Path.Combine(tmp, "openperiph-razer-blackshark-v2-hs-usb.txt")), "old per-device file moved");
        Check(Rd(tmp, "openperiph.txt") == IdxHdr + "Include: openperiph\\bose-nc-700-hp.txt\r\nInclude: openperiph\\corsair-void-wireless-v2.txt\r\nInclude: openperiph\\razer-blackshark-v2-hs-usb.txt\r\n", "index lists migrated + new devices");
        Check(EqualizerApo.ReadCurrentLabel(tmp) == "Pure Direct" && EqualizerApo.ReadCurrent(tmp)[0] == 2 && EqualizerApo.ReadCurrentLabel(tmp, "Razer BlackShark V2 HS USB") == "FPS", "migrated EQs read back unchanged");
    }

    // ------------------------------------------------------------------ presets
    static void Presets()
    {
        Console.WriteLine("== Presets ==");
        var bi = EqPresets.BuiltIn;
        Check(string.Join(",", bi.Select(p => p.Name)) == "Flat,Bass Boost,Bass Reduce,Vocal / Clear Chat,FPS Footsteps,Treble Boost,Loudness,Podcast", "built-in set");
        Check(bi.All(p => p.Gains.Length == 10 && p.Gains.All(g => g >= -12 && g <= 12) && p.Source == "Built-in"), "built-ins: 10 gains within +-12 dB");
        Check(bi.All(p => EqMath.Analyze(EqSettings.FromPreset(p, 0)).Risk == EqClipRisk.None), "built-ins never clip at Boost 0");
        bi[0].Gains[0] = 9;
        Check(EqPresets.BuiltIn[0].Gains[0] == 0, "BuiltIn returns copies");

        // JSON round trip
        var p1 = new EqPreset("My \"Bass\" \u00e9", new double[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, -12 }, "User");
        p1.Bands.Add(new EqBand(EqFilterType.HighShelf, 9000, -3.5, 0.707));
        var json = EqPresets.ToJson(p1);
        Console.WriteLine(Show(json));
        Check(json == "{\r\n  \"openperiph_eq_preset\": 1,\r\n  \"name\": \"My \\\"Bass\\\" \\u00e9\",\r\n  \"bands_hz\": [32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000],\r\n"
              + "  \"gains_db\": [1, 2, 3, 4, 5, 6, 7, 8, 9, -12],\r\n  \"parametric\": [\r\n    { \"type\": \"HSC\", \"freq_hz\": 9000, \"gain_db\": -3.5, \"q\": 0.707 }\r\n  ]\r\n}\r\n", "preset JSON byte-exact (ASCII, escaped)");
        var r1 = EqPresets.FromJson(json);
        Check(r1.Name == p1.Name && r1.Gains.SequenceEqual(p1.Gains) && r1.Bands.Count == 1 && r1.Bands[0].Type == EqFilterType.HighShelf && r1.Bands[0].Q == 0.707, "JSON round trip");

        // user folder: create / duplicate / built-in name / rename / delete / export / import
        var dir = Path.Combine(NewTemp(), "eq");
        var saved = EqPresets.SaveUser(dir, p1, false);
        Check(saved.Source == "User" && File.Exists(Path.Combine(dir, "my-bass.json")), "SaveUser writes <slug>.json");
        Throws<DeviceException>(() => EqPresets.SaveUser(dir, p1, false), "same name without overwrite");
        p1.Gains[0] = -1; EqPresets.SaveUser(dir, p1, true);
        Check(EqPresets.LoadUser(dir, null).Single().Gains[0] == -1, "overwrite updates in place");
        Throws<DeviceException>(() => EqPresets.SaveUser(dir, new EqPreset("bass boost", new double[10], "User"), false), "built-in name rejected");
        Throws<DeviceException>(() => EqPresets.SaveUser(dir, new EqPreset(" ", new double[10], "User"), false), "empty name rejected");
        Throws<DeviceException>(() => EqPresets.SaveUser(dir, new EqPreset("Loud", new double[] { 13, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, "User"), false), "gain +13 rejected");
        EqPresets.SaveUser(dir, new EqPreset("Bass!", new double[10], "User"), false);
        Check(File.Exists(Path.Combine(dir, "bass.json")), "slug 'bass.json'");
        EqPresets.SaveUser(dir, new EqPreset("Bass?", new double[10], "User"), false);
        Check(File.Exists(Path.Combine(dir, "bass-2.json")), "slug collision -> 'bass-2.json'");
        var rn = EqPresets.RenameUser(dir, "Bass?", "Night");
        Check(rn.Name == "Night" && File.Exists(Path.Combine(dir, "night.json")) && !File.Exists(Path.Combine(dir, "bass-2.json")), "rename moves the file");
        Throws<DeviceException>(() => EqPresets.RenameUser(dir, "Night", "bass!"), "rename onto another preset's name");
        Throws<DeviceException>(() => EqPresets.RenameUser(dir, "Nope", "X"), "rename of a missing preset");
        Check(EqPresets.RenameUser(dir, "Night", "NIGHT").Name == "NIGHT", "rename case-only change allowed");
        Check(EqPresets.DeleteUser(dir, "night") && !EqPresets.DeleteUser(dir, "night"), "delete (then not found)");
        var exp = Path.Combine(temps.Last(), "export.json");
        EqPresets.Export(EqPresets.BuiltIn[4], exp);
        var imp = EqPresets.Import(dir, exp);
        Check(imp.Name == "FPS Footsteps (2)" && imp.Source == "User", "export a built-in, import it -> renamed ' (2)' (built-in name taken)");
        var imp2 = EqPresets.Import(dir, exp);
        Check(imp2.Name == "FPS Footsteps (3)", "second import -> ' (3)'");
        var bad = Path.Combine(temps.Last(), "bad.json");
        File.WriteAllText(bad, "{ \"name\": \"x\" }");
        Throws<DeviceException>(() => EqPresets.Import(dir, bad), "importing a non-preset file");

        // malformed files are skipped with a reason
        var junk = new Dictionary<string, string>
        {
            { "a-notjson.json", "{ nope" },
            { "b-array.json", "[1,2]" },
            { "c-nover.json", "{\"name\":\"C\",\"gains_db\":[0,0,0,0,0,0,0,0,0,0]}" },
            { "d-ver2.json", "{\"openperiph_eq_preset\":2,\"name\":\"D\",\"gains_db\":[0,0,0,0,0,0,0,0,0,0]}" },
            { "e-9gains.json", "{\"openperiph_eq_preset\":1,\"name\":\"E\",\"gains_db\":[0,0,0,0,0,0,0,0,0]}" },
            { "f-loud.json", "{\"openperiph_eq_preset\":1,\"name\":\"F\",\"gains_db\":[30,0,0,0,0,0,0,0,0,0]}" },
            { "g-type.json", "{\"openperiph_eq_preset\":1,\"name\":\"G\",\"gains_db\":[0,0,0,0,0,0,0,0,0,0],\"parametric\":[{\"type\":\"LP\",\"freq_hz\":100,\"gain_db\":0,\"q\":1}]}" },
            { "h-q.json", "{\"openperiph_eq_preset\":1,\"name\":\"H\",\"gains_db\":[0,0,0,0,0,0,0,0,0,0],\"parametric\":[{\"type\":\"PK\",\"freq_hz\":100,\"gain_db\":0,\"q\":0}]}" },
            { "i-hz.json", "{\"openperiph_eq_preset\":1,\"name\":\"I\",\"bands_hz\":[31,62,125,250,500,1000,2000,4000,8000,16000],\"gains_db\":[0,0,0,0,0,0,0,0,0,0]}" },
            { "z-dupe.json", "{\"openperiph_eq_preset\":1,\"name\":\"my \\\"bass\\\" \u00e9\",\"gains_db\":[0,0,0,0,0,0,0,0,0,0]}" },
            { "k-noname.json", "{\"openperiph_eq_preset\":1,\"gains_db\":[0,0,0,0,0,0,0,0,0,0]}" },
            { "l-empty.json", "" },
        };
        foreach (var kv in junk) File.WriteAllText(Path.Combine(dir, kv.Key), kv.Value, new UTF8Encoding(true));
        var problems = new List<EqPresetProblem>();
        var users = EqPresets.LoadUser(dir, problems);
        foreach (var pr in problems) Console.WriteLine("    skipped " + pr);
        Check(problems.Count == junk.Count && junk.Keys.All(k => problems.Any(x => Path.GetFileName(x.File) == k && !string.IsNullOrEmpty(x.Reason))), "every malformed file skipped with a reason (" + problems.Count + "/" + junk.Count + ")");
        Check(string.Join(",", users.Select(u => u.Name)) == "Bass!,FPS Footsteps (2),FPS Footsteps (3),My \"Bass\" \u00e9", "good user presets still load (sorted): " + string.Join(",", users.Select(u => u.Name)));
        var all = EqPresets.LoadAll(dir, Path.Combine(Path.GetTempPath(), "openperiph-no-such-dir"), null);
        Check(all.Count == 8 + 4 && all.Take(8).All(x => x.Source == "Built-in") && all.Skip(8).All(x => x.Source == "User"), "LoadAll = built-ins then user presets");

        // iCUE (read-only)
        var icue = IcuePresets.Load();
        Console.WriteLine("  iCUE dir: {0}  -> {1} presets", IcuePresets.Dir, icue.Count);
        foreach (var p in icue)
            Console.WriteLine("    {0,-20} {1,-8} {2}", p.Name, p.Source, string.Join(" ", p.Gains.Select(x => x.ToString("+0.0;-0.0;0", CultureInfo.InvariantCulture))));
        Check(icue.Count > 0 && icue.All(p => p.Gains.Length == 10 && p.Gains.All(g => g >= -12 && g <= 12)), "iCUE presets (or fallback) loaded, 10 gains within range");
        Check(icue.Select(p => p.Name.ToLowerInvariant()).Distinct().Count() == icue.Count, "no duplicate names");
        var fallback = IcuePresets.Load(Path.Combine(Path.GetTempPath(), "openperiph-no-such-dir"));
        Check(string.Join(",", fallback.Select(p => p.Name)) == string.Join(",", EqPresets.BuiltIn.Select(p => p.Name)), "built-in fallback when iCUE files are absent");
        var mixed = EqPresets.LoadAll(Path.Combine(Path.GetTempPath(), "openperiph-no-such-dir2"), IcuePresets.Dir, null);
        Check(mixed.Count >= 8 && mixed.Select(p => p.Name.ToLowerInvariant()).Distinct().Count() == mixed.Count, "LoadAll with real iCUE folder: no duplicate names (" + mixed.Count + ")");
    }
}
