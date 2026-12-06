// Eq.cs - host-side EQ + volume boost for ANY Windows playback device, through Equalizer APO (open-source system-wide APO,
// GPL-2.0+, https://sourceforge.net/projects/equalizerapo/). Perifericious never installs or runs it; it only writes text files
// into APO's config folder (writable by Users: Setup.nsi grants (S-1-5-32-545) FullAccess on $INSTDIR\config) and reads the
// registry read-only. Full notes and citations: docs\Eq.md.
//
// Files Perifericious owns (everything else in the config folder is the user's and is never changed):
//   config.txt               + ONE line "Include: perifericious.txt" (appended once; the only line we ever add to it)
//   perifericious.txt        index: one "Include: perifericious\<stem>.txt" per device (regenerated from the folder)
//   perifericious\<stem>.txt one file per device: comments, "Device: ...", "Preamp: ...", "GraphicEQ: ...", "Filter: ..." lines
//
// Older layouts (the app was called OpenPeriph before 0.3) are still read, and moved on the next write (MigrateOld):
//   0.2: "Include: openperiph.txt" + openperiph.txt (index, "# OpenPeriph EQ index" header) + openperiph\<stem>.txt.
//        The device files are copied to perifericious\, the index is rebuilt, the Include line is swapped IN PLACE (same
//        position, same line ending; one atomic replace of config.txt), then the old files are deleted.
//   0.1: openperiph.txt holding one EQ itself, plus openperiph-<slug>.txt files with their own Include lines.
// RemoveAll takes out every one of these too, so config.txt goes back to the user's bytes whichever version wrote it.
//
// APO facts this relies on (Equalizer APO source, mirror github.com/mirror/equalizerapo @ 53d885f7, = SourceForge trunk 1.4):
//   - FilterEngine.cpp: config.txt in HKLM\SOFTWARE\EqualizerAPO "ConfigPath"; lines are "Key: value" (key trimmed, case-
//     sensitive); UTF-8 (falls back to ANSI); the config folder is watched with its subtree, so edits apply instantly.
//   - IncludeFilterFactory.cpp: a relative Include path is resolved against the folder of the including file.
//   - DeviceFilterFactory.cpp: "Device: p1; p2" - each pattern is space-separated words; ALL words of one pattern must be
//     found (case-insensitive substring) in "<connection> <device> <guid>"; a word containing '{' is matched against the
//     string WITH the GUID, others against it without; "all" matches everything; after an included file ends the match
//     state resets to true, so our Device lines never leak into the user's config.
//   - DeviceAPOInfo.cpp: connection name = Properties {a45c254e-df1c-4efd-8020-67d146a850e0},2, device name =
//     {b3f8fa53-0004-438e-9003-51a46e139bfc},6 under HKLM\...\MMDevices\Audio\Render\{guid}; getDeviceString() =
//     connection + " " + device + " " + guid (what the Editor's Device dialog writes); APO is "installed" on an endpoint
//     when FxProperties {d04e05a6-594b-4fb6-a80d-01af5eed7d1d},1/2/5/6/7 (LFX/GFX/SFX/MFX/EFX) holds an APO CLSID
//     (helpers/RegistryHelper.h: pre-mix {EACD2258-FCAC-4FF4-B36D-419E924A6D79}, post-mix {EC1CC9CE-FAED-4822-828A-82A81A6F018F});
//     "Disable all enhancements" = FxProperties {1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5 != 0.
//   - BiQuadFilterFactory.cpp / BiQuad.cpp: "Filter: ON PK|LSC|HSC Fc <f> Hz Gain <g> dB Q <q>" (RBJ cookbook biquads);
//     a frequency with exactly 3 decimals (e.g. "12.345") is read as a thousands separator, so we write at most 2.
//   - PreampFilterFactory.cpp: "Preamp: <x> dB". GraphicEQFilterFactory.cpp: "GraphicEQ: f g; f g; ...".
// No limiter: APO has no limiter/compressor command and ships no plugins (Setup.nsi creates an empty VSTPlugins folder).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Perifericious
{
    /// <summary>Parametric band type, written as Equalizer APO's PK / LSC / HSC (center-frequency shelves with Q).</summary>
    public enum EqFilterType { Peak, LowShelf, HighShelf }

    /// <summary>One parametric band (power users). Limits: 20..20000 Hz, -12..+12 dB, Q 0.1..10.</summary>
    public sealed class EqBand
    {
        public EqFilterType Type;
        public double FreqHz, GainDb, Q;
        public EqBand(EqFilterType type, double freqHz, double gainDb, double q) { Type = type; FreqHz = freqHz; GainDb = gainDb; Q = q; }
        public EqBand Clone() { return new EqBand(Type, FreqHz, GainDb, Q); }
        public static string Code(EqFilterType t) { return t == EqFilterType.LowShelf ? "LSC" : t == EqFilterType.HighShelf ? "HSC" : "PK"; }
        public static bool TryParseCode(string s, out EqFilterType t)
        {
            t = EqFilterType.Peak;
            switch ((s ?? "").Trim().ToUpperInvariant())
            {
                case "PK": case "PEQ": t = EqFilterType.Peak; return true;
                case "LSC": case "LS": t = EqFilterType.LowShelf; return true;
                case "HSC": case "HS": t = EqFilterType.HighShelf; return true;
            }
            return false;
        }
        public override string ToString() { return Code(Type) + " " + FreqHz.ToString("0.##", CultureInfo.InvariantCulture) + " Hz " + GainDb.ToString("0.##", CultureInfo.InvariantCulture) + " dB Q " + Q.ToString("0.###", CultureInfo.InvariantCulture); }
    }

    /// <summary>What Perifericious applies to one output device: 10 graphic gains, optional parametric bands, Boost, preset label.</summary>
    public sealed class EqSettings
    {
        public double[] Gains = new double[10];          // dB at EqualizerApo.Bands
        public List<EqBand> Bands = new List<EqBand>();  // optional parametric bands (max EqualizerApo.MaxParametric)
        public double BoostDb;                            // 0..+12 dB, default 0 (see EqualizerApo.BoostWarning)
        public string Label;                              // preset name, or null = "Custom"

        public EqSettings Clone()
        {
            return new EqSettings { Gains = (double[])Gains.Clone(), Bands = Bands.Select(b => b.Clone()).ToList(), BoostDb = BoostDb, Label = Label };
        }
        public static EqSettings FromPreset(EqPreset p, double boostDb)
        {
            return new EqSettings { Gains = (double[])p.Gains.Clone(), Bands = p.Bands == null ? new List<EqBand>() : p.Bands.Select(b => b.Clone()).ToList(), BoostDb = boostDb, Label = p.Name };
        }
    }

    public enum EqClipRisk { None, Low, High }

    /// <summary>Result of the Boost / headroom math (EqMath.Analyze). All values in dB.</summary>
    public sealed class EqHeadroom
    {
        public double PeakDb;      // highest point of the EQ curve (graphic + parametric), 20 Hz..20 kHz, never below 0
        public double HeadroomDb;  // = PeakDb: how much the preamp pulls down so the EQ alone cannot clip
        public double BoostDb;     // the requested boost (clamped 0..12)
        public double PreampDb;    // written as "Preamp:" = BoostDb - HeadroomDb
        public double NetPeakDb;   // loudest frequency relative to the original = PreampDb + PeakDb = BoostDb
        public EqClipRisk Risk;
        public string Summary;     // one short user-facing sentence
    }

    public static class EqMath
    {
        const double Fs = 48000;   // evaluation sample rate (APO designs its biquads at the device rate; 48 kHz is typical)
        static readonly double[] Grid = BuildGrid();

        static double[] BuildGrid()
        {
            var l = new List<double>();
            for (int i = 0; i <= 240; i++) l.Add(20 * Math.Pow(1000, i / 240.0));   // 20 Hz .. 20 kHz, 1/24 octave-ish
            l.AddRange(EqualizerApo.Bands.Select(b => (double)b));
            l.Sort();
            return l.ToArray();
        }

        /// <summary>Clip risk of a boost: 0 dB none; up to 3 dB low (loud peaks may distort); above 3 dB high.</summary>
        public static EqClipRisk ClipRisk(double boostDb)
        {
            if (double.IsNaN(boostDb) || boostDb <= 0.004) return EqClipRisk.None;
            return boostDb <= 3 ? EqClipRisk.Low : EqClipRisk.High;
        }

        /// <summary>Combined response (dB) at one frequency: graphic EQ (linear in dB on a log-frequency axis between the
        /// 10 nodes, held at the edge values outside them) plus every parametric band (APO's RBJ biquads at 48 kHz).</summary>
        public static double ResponseDb(EqSettings s, double hz)
        {
            double g = GraphicDb(s.Gains, hz);
            if (s.Bands != null) foreach (var b in s.Bands) g += BandDb(b, hz);
            return g;
        }

        public static EqHeadroom Analyze(EqSettings s)
        {
            var c = EqualizerApo.Sanitize(s);
            var pts = new List<double>(Grid);
            foreach (var b in c.Bands) pts.Add(b.FreqHz);
            double peak = 0;
            foreach (var f in pts) { double r = ResponseDb(c, f); if (r > peak) peak = r; }
            peak = Math.Ceiling(peak * 100 - 1e-6) / 100;      // round up to 0.01 dB so the preamp is never short
            var h = new EqHeadroom { PeakDb = peak, HeadroomDb = peak, BoostDb = c.BoostDb };
            h.PreampDb = Math.Round(c.BoostDb - peak, 2);
            h.NetPeakDb = Math.Round(h.PreampDb + peak, 2);
            h.Risk = ClipRisk(c.BoostDb);
            h.Summary = h.Risk == EqClipRisk.None ? "No clipping: the EQ gets " + F(peak) + " dB of headroom."
                : h.Risk == EqClipRisk.Low ? "Boost +" + F(c.BoostDb) + " dB: loud peaks may distort."
                : "Boost +" + F(c.BoostDb) + " dB: loud audio will distort. High levels can damage your hearing.";
            return h;
        }

        static string F(double v) { return v.ToString("0.#", CultureInfo.InvariantCulture); }

        static double GraphicDb(double[] gains, double hz)
        {
            var bands = EqualizerApo.Bands;
            if (gains == null || gains.Length != bands.Length) return 0;
            if (hz <= bands[0]) return gains[0];
            if (hz >= bands[bands.Length - 1]) return gains[bands.Length - 1];
            for (int i = 0; i < bands.Length - 1; i++)
                if (hz <= bands[i + 1])
                {
                    double t = (Math.Log(hz) - Math.Log(bands[i])) / (Math.Log(bands[i + 1]) - Math.Log(bands[i]));
                    return gains[i] + (gains[i + 1] - gains[i]) * t;
                }
            return 0;
        }

        /// <summary>Magnitude (dB) of one band, coefficients exactly as Equalizer APO's BiQuad.cpp (Q variant).</summary>
        public static double BandDb(EqBand b, double hz)
        {
            if (b == null || b.Q <= 0 || b.FreqHz <= 0 || b.FreqHz >= Fs / 2) return 0;
            double A = Math.Pow(10, b.GainDb / 40), w0 = 2 * Math.PI * b.FreqHz / Fs, sn = Math.Sin(w0), cs = Math.Cos(w0);
            double alpha = sn / (2 * b.Q), beta = 2 * Math.Sqrt(A) * alpha;
            double b0, b1, b2, a0, a1, a2;
            if (b.Type == EqFilterType.LowShelf)
            {
                b0 = A * ((A + 1) - (A - 1) * cs + beta); b1 = 2 * A * ((A - 1) - (A + 1) * cs); b2 = A * ((A + 1) - (A - 1) * cs - beta);
                a0 = (A + 1) + (A - 1) * cs + beta; a1 = -2 * ((A - 1) + (A + 1) * cs); a2 = (A + 1) + (A - 1) * cs - beta;
            }
            else if (b.Type == EqFilterType.HighShelf)
            {
                b0 = A * ((A + 1) + (A - 1) * cs + beta); b1 = -2 * A * ((A - 1) + (A + 1) * cs); b2 = A * ((A + 1) + (A - 1) * cs - beta);
                a0 = (A + 1) - (A - 1) * cs + beta; a1 = 2 * ((A - 1) - (A + 1) * cs); a2 = (A + 1) - (A - 1) * cs - beta;
            }
            else
            {
                b0 = 1 + alpha * A; b1 = -2 * cs; b2 = 1 - alpha * A; a0 = 1 + alpha / A; a1 = -2 * cs; a2 = 1 - alpha / A;
            }
            double w = 2 * Math.PI * Math.Min(hz, Fs / 2 - 1) / Fs, c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
            double nr = b0 + b1 * c1 + b2 * c2, ni = -(b1 * s1 + b2 * s2);
            double dr = a0 + a1 * c1 + a2 * c2, di = -(a1 * s1 + a2 * s2);
            return 10 * Math.Log10((nr * nr + ni * ni) / (dr * dr + di * di));
        }
    }

    /// <summary>Whether Equalizer APO will process a given output device (read from the registry, never changed).</summary>
    public enum ApoStatus
    {
        NotInstalled,          // no HKLM\SOFTWARE\EqualizerAPO ConfigPath (or the folder is gone)
        DeviceNotFound,        // no Windows playback device matches
        NotEnabledOnDevice,    // installed, but the device is not ticked in APO's Configurator (Device Selector)
        EnhancementsDisabled,  // ticked, but Windows "Disable all enhancements" is on for it, so no APO runs
        Ready                  // ticked; takes effect after the reboot the Configurator asks for
    }

    /// <summary>A Windows playback endpoint as Equalizer APO sees it (HKLM\...\MMDevices\Audio\Render\{guid}).</summary>
    public sealed class ApoEndpoint
    {
        public string Guid;             // "{xxxxxxxx-...}" registry key name = PKEY_AudioEndpoint_GUID
        public string ConnectionName;   // e.g. "Headphones", "Speakers", "Headset Earphone"
        public string DeviceName;       // e.g. "Bose NC 700 HP", "CORSAIR VOID WIRELESS v2 Gaming Headset"
        public int State;               // DeviceState (1 active, 2 disabled, 4 not present, 8 unplugged; 0x10000000 = disabled)
        public bool IsDefault;          // Windows default playback device (console role)
        public bool ApoEnabled;         // Equalizer APO CLSID in its FxProperties (ticked in the Configurator)
        public bool EnhancementsDisabled;

        public bool IsPresent { get { return (State & 4) == 0; } }
        public bool IsActive { get { return (State & 1) != 0 && (State & 0x10000002) == 0; } }
        /// <summary>APO's device string: connection + " " + device + " " + guid (DeviceAPOInfo::getDeviceString).</summary>
        public string DeviceString { get { return (ConnectionName ?? "") + " " + (DeviceName ?? "") + " " + (Guid ?? ""); } }
        /// <summary>The name Windows shows: "Headphones (Bose NC 700 HP)".</summary>
        public string DisplayName { get { return string.IsNullOrEmpty(ConnectionName) ? DeviceName : ConnectionName + " (" + DeviceName + ")"; } }
        public override string ToString() { return DisplayName; }
    }

    public static class EqualizerApo
    {
        public static readonly int[] Bands = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
        public const double MinGainDb = -12, MaxGainDb = 12;
        public const double MinBoostDb = 0, MaxBoostDb = 12;
        public const int MaxParametric = 10;
        public const double MinFreqHz = 20, MaxFreqHz = 20000, MinQ = 0.1, MaxQ = 10;
        /// <summary>Legacy default device name (VOID WIRELESS v2 pack). Name targets are Device: patterns, see MatchDevice.</summary>
        public const string DeviceName = "CORSAIR VOID WIRELESS v2";
        /// <summary>Our single include file in APO's config folder (the index).</summary>
        public const string FileName = "perifericious.txt";
        public const string FolderName = "perifericious";
        public const string IncludeLine = "Include: perifericious.txt";
        public const string DownloadUrl = "https://sourceforge.net/projects/equalizerapo/";
        public const string BoostWarning = "Boost makes everything louder and can distort. High volume can damage your hearing: start at 0 dB and raise slowly.";
        public const string NoLimiterNote = "No limiter: Equalizer APO has no built-in limiter and ships no plugin for one, so Perifericious does not offer one.";
        // Equalizer APO CLSIDs (helpers/RegistryHelper.h)
        public const string PreMixClsid = "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";
        public const string PostMixClsid = "{EC1CC9CE-FAED-4822-828A-82A81A6F018F}";

        const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
        const string PropConnection = "{a45c254e-df1c-4efd-8020-67d146a850e0},2";
        const string PropDevice = "{b3f8fa53-0004-438e-9003-51a46e139bfc},6";
        const string PropDisableEnh = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
        static readonly string[] FxSlots = { ",1", ",2", ",5", ",6", ",7" };   // LFX GFX SFX MFX EFX
        const string FxPrefix = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}";
        const string Header = "# Perifericious EQ - generated file, changes here are overwritten";
        const string IndexHeader = "# Perifericious EQ index - generated file, changes here are overwritten";
        const string Marker = "Perifericious";   // in every file we write: a perifericious.txt without it is not ours
        // The 0.1/0.2 names (the app was called OpenPeriph). Only read, migrated on the next write, removed by RemoveAll.
        internal const string OldFileName = "openperiph.txt";
        internal const string OldFolderName = "openperiph";
        const string OldHeader = "# OpenPeriph EQ - generated file, changes here are overwritten";
        const string OldIndexHeader = "# OpenPeriph EQ index - generated file, changes here are overwritten";
        const string OldMarker = "OpenPeriph";   // matched ignoring case (0.1's voidctl.ps1 wrote "openperiph")
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);   // APO reads UTF-8; a BOM would break the first key

        // ================================================================= install / registry (read-only)

        /// <summary>Equalizer APO's config folder (HKLM\SOFTWARE\EqualizerAPO ConfigPath), or null if not installed.</summary>
        public static string ConfigDir
        {
            get
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        using (var k = hklm.OpenSubKey(@"SOFTWARE\EqualizerAPO"))
                        {
                            if (k == null) continue;
                            var p = k.GetValue("ConfigPath") as string;
                            if (!string.IsNullOrEmpty(p) && Directory.Exists(p)) return p;
                        }
                    }
                    catch { }
                }
                return null;
            }
        }

        public static bool IsInstalled { get { return ConfigDir != null; } }

        /// <summary>APO's Configurator ("Device Selector" since 1.3: DeviceSelector.exe; older: Configurator.exe), or null.
        /// For display only - Perifericious never starts it (it needs admin rights).</summary>
        public static string ConfiguratorPath
        {
            get
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    try
                    {
                        using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                        using (var k = hklm.OpenSubKey(@"SOFTWARE\EqualizerAPO"))
                        {
                            var p = k == null ? null : k.GetValue("InstallPath") as string;
                            if (string.IsNullOrEmpty(p)) continue;
                            foreach (var exe in new[] { "DeviceSelector.exe", "Configurator.exe" })
                                if (File.Exists(Path.Combine(p, exe))) return Path.Combine(p, exe);
                        }
                    }
                    catch { }
                }
                return null;
            }
        }

        /// <summary>Playback endpoints from the registry (read-only), default first, then active, then by name.
        /// includeAbsent: also endpoints Windows remembers but that are unplugged / not present / disabled.</summary>
        public static List<ApoEndpoint> ListOutputs(bool includeAbsent)
        {
            var list = new List<ApoEndpoint>();
            string def = DefaultOutputGuid();
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var root = hklm.OpenSubKey(RenderKey))
                    {
                        if (root == null) continue;
                        foreach (var name in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var k = root.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    var e = new ApoEndpoint { Guid = name };
                                    object st = k.GetValue("DeviceState");
                                    e.State = st is int ? (int)st : 0;
                                    using (var p = k.OpenSubKey("Properties"))
                                        if (p != null) { e.ConnectionName = p.GetValue(PropConnection) as string; e.DeviceName = p.GetValue(PropDevice) as string; }
                                    using (var fx = k.OpenSubKey("FxProperties"))
                                        if (fx != null) { e.ApoEnabled = HasApoClsid(fx); object d = fx.GetValue(PropDisableEnh); e.EnhancementsDisabled = d is int && (int)d != 0; }
                                    if (string.IsNullOrEmpty(e.DeviceName)) continue;
                                    e.IsDefault = def != null && string.Equals(def, name, StringComparison.OrdinalIgnoreCase);
                                    if (includeAbsent || e.IsActive) list.Add(e);
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
                if (list.Count > 0) break;   // the 64-bit view has them; the 32-bit view is the same data on WOW64
            }
            return list.OrderByDescending(e => e.IsDefault).ThenByDescending(e => e.IsActive).ThenBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>Endpoints whose APO device string matches a Device: pattern (e.g. a model pack's "eq_device").</summary>
        public static List<ApoEndpoint> FindOutputs(string pattern, bool includeAbsent)
        {
            return ListOutputs(includeAbsent).Where(e => MatchDevice(e.DeviceString, pattern)).ToList();
        }

        static bool HasApoClsid(RegistryKey fx)
        {
            foreach (var slot in FxSlots)
            {
                var v = fx.GetValue(FxPrefix + slot) as string;
                if (v != null && (v.Trim().Equals(PreMixClsid, StringComparison.OrdinalIgnoreCase) || v.Trim().Equals(PostMixClsid, StringComparison.OrdinalIgnoreCase))) return true;
            }
            return false;
        }

        /// <summary>Whether APO will process this endpoint (installed + ticked + enhancements not disabled).</summary>
        public static ApoStatus StatusFor(ApoEndpoint e)
        {
            if (!IsInstalled) return ApoStatus.NotInstalled;
            if (e == null) return ApoStatus.DeviceNotFound;
            if (!e.ApoEnabled) return ApoStatus.NotEnabledOnDevice;
            return e.EnhancementsDisabled ? ApoStatus.EnhancementsDisabled : ApoStatus.Ready;
        }

        /// <summary>Status for a Device: pattern (pack name): Ready if any present matching endpoint is ready.</summary>
        public static ApoStatus StatusFor(string pattern)
        {
            if (!IsInstalled) return ApoStatus.NotInstalled;
            var m = FindOutputs(pattern, true);
            if (m.Count == 0) return ApoStatus.DeviceNotFound;
            return m.Select(e => StatusFor(e)).Max();
        }

        /// <summary>One short user-facing sentence for a status.</summary>
        public static string Describe(ApoStatus s, string deviceLabel)
        {
            switch (s)
            {
                case ApoStatus.NotInstalled: return "Equalizer APO is not installed.";
                case ApoStatus.DeviceNotFound: return "Windows has no playback device called \"" + deviceLabel + "\" right now.";
                case ApoStatus.NotEnabledOnDevice: return "Equalizer APO is installed but not turned on for \"" + deviceLabel + "\". Tick it in Equalizer APO's Configurator (Device Selector), then restart Windows.";
                case ApoStatus.EnhancementsDisabled: return "Windows audio enhancements are turned off for \"" + deviceLabel + "\", so the EQ cannot run. Turn them on in Sound settings > device properties.";
                default: return "Ready. If you just ticked the device in the Configurator, restart Windows once.";
            }
        }

        // Default render endpoint via IMMDeviceEnumerator (COM, no extra reference). Id = "{0.0.0.00000000}.{guid}".
        static string DefaultOutputGuid()
        {
            object en = null; Mm.IMMDevice dev = null;
            try
            {
                en = Activator.CreateInstance(Type.GetTypeFromCLSID(new System.Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
                if (((Mm.IMMDeviceEnumerator)en).GetDefaultAudioEndpoint(0 /*eRender*/, 0 /*eConsole*/, out dev) != 0 || dev == null) return null;
                string id;
                if (dev.GetId(out id) != 0 || id == null) return null;
                int dot = id.LastIndexOf('.');
                return dot >= 0 ? id.Substring(dot + 1) : id;
            }
            catch { return null; }
            finally
            {
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (en != null && Marshal.IsComObject(en)) Marshal.ReleaseComObject(en);
            }
        }

        static class Mm
        {
            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            internal interface IMMDeviceEnumerator
            {
                [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            internal interface IMMDevice
            {
                [PreserveSig] int Activate(ref System.Guid iid, int clsCtx, IntPtr activationParams, out IntPtr iface);
                [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
                [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
                [PreserveSig] int GetState(out int state);
            }
        }

        // ================================================================= APO Device: matching (port of DeviceFilterFactory::matchDevice)

        static readonly Regex GuidRx = new Regex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}");

        /// <summary>True if Equalizer APO's "Device: pattern" would match a device string ("connection device {guid}").</summary>
        public static bool MatchDevice(string deviceString, string pattern)
        {
            if (deviceString == null || pattern == null) return false;
            var noGuid = GuidRx.Replace(deviceString, "").ToLowerInvariant();
            var full = deviceString.ToLowerInvariant();
            foreach (var alt in pattern.Trim().Split(';'))
            {
                var words = alt.Split(' ').Where(w => w.Length > 0).ToList();
                if (words.Count == 0) continue;
                if (words.Count == 1 && words[0].ToLowerInvariant() == "all") return true;
                bool ok = true;
                foreach (var w0 in words)
                {
                    var w = w0.ToLowerInvariant();
                    if ((w.IndexOf('{') < 0 ? noGuid : full).IndexOf(w, StringComparison.Ordinal) < 0) { ok = false; break; }
                }
                if (ok) return true;
            }
            return false;
        }

        /// <summary>The "Device:" value Perifericious writes for an endpoint: APO's own device string (connection, device, GUID),
        /// with ';' and control characters turned into spaces (still matches: every word is a substring of the original).</summary>
        public static string DevicePatternFor(ApoEndpoint e) { return CleanPattern(e.DeviceString); }

        static string CleanPattern(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s ?? "") sb.Append(ch < 0x20 || ch == ';' || ch == 0x7F ? ' ' : ch);
            return string.Join(" ", sb.ToString().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        // ================================================================= file names

        static string Slug(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (char ch in (s ?? "").ToLowerInvariant()) sb.Append((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9') ? ch : '-');
            var slug = string.Join("-", sb.ToString().Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries));
            if (slug.Length > max) slug = slug.Substring(0, max).TrimEnd('-');
            return slug.Length == 0 ? "device" : slug;
        }

        /// <summary>Per-device file stem for a name target (pack "eq_device"): e.g. "corsair-void-wireless-v2".</summary>
        internal static string StemFor(string pattern) { return Slug(pattern, 48); }

        /// <summary>Per-device file stem for an endpoint: "<device>-<connection>-<first 8 GUID digits>".</summary>
        internal static string StemFor(ApoEndpoint e)
        {
            var g = (e.Guid ?? "").Trim('{', '}').ToLowerInvariant();
            return Slug(e.DeviceName + " " + e.ConnectionName, 40) + "-" + Slug(g.Length >= 8 ? g.Substring(0, 8) : g, 8);
        }

        /// <summary>Relative path (from APO's config folder) of the per-device file for a name target.</summary>
        public static string FileFor(string device) { return FolderName + "\\" + StemFor(string.IsNullOrEmpty(device) ? DeviceName : device) + ".txt"; }
        public static string FileFor(ApoEndpoint e) { return FolderName + "\\" + StemFor(e) + ".txt"; }

        // ================================================================= file format

        /// <summary>Clamped copy: 10 gains in -12..+12 (NaN -> 0), Boost 0..12, at most 10 valid bands, label one line.</summary>
        public static EqSettings Sanitize(EqSettings s)
        {
            if (s == null || s.Gains == null || s.Gains.Length != Bands.Length) throw new ArgumentException("Need exactly 10 band gains");
            var c = new EqSettings();
            c.Gains = s.Gains.Select(x => Clamp(x, MinGainDb, MaxGainDb, 0)).ToArray();
            c.BoostDb = Clamp(s.BoostDb, MinBoostDb, MaxBoostDb, 0);
            c.Bands = (s.Bands ?? new List<EqBand>()).Where(b => b != null && !double.IsNaN(b.FreqHz) && !double.IsNaN(b.GainDb) && !double.IsNaN(b.Q))
                .Take(MaxParametric)
                .Select(b => new EqBand(b.Type, Math.Round(Clamp(b.FreqHz, MinFreqHz, MaxFreqHz, 1000), 2), Math.Round(Clamp(b.GainDb, MinGainDb, MaxGainDb, 0), 2), Math.Round(Clamp(b.Q, MinQ, MaxQ, 0.707), 3)))
                .ToList();
            c.Label = string.IsNullOrEmpty(s.Label) ? null : new string(s.Label.Select(ch => ch < 0x20 || ch == 0x7F ? ' ' : ch).ToArray()).Trim();
            if (c.Label != null && c.Label.Length == 0) c.Label = null;
            return c;
        }

        static double Clamp(double v, double lo, double hi, double nan) { return double.IsNaN(v) ? nan : Math.Max(lo, Math.Min(hi, v)); }

        /// <summary>Number as APO reads it: invariant culture, at most 2 decimals, never "-0".</summary>
        internal static string Fmt(double v)
        {
            v = Math.Round(v, 2);
            if (v == 0) v = 0;   // drops negative zero
            return v.ToString("0.##", Inv);
        }

        /// <summary>The exact text of a per-device file (CRLF line ends, ASCII apart from device/preset names).</summary>
        public static string BuildDeviceFile(string devicePattern, EqSettings settings)
        {
            var s = Sanitize(settings);
            var h = EqMath.Analyze(s);
            var t = new StringBuilder();
            t.Append(Header).Append("\r\n");
            t.Append("# preset: ").Append(s.Label ?? "custom").Append("\r\n");
            t.Append("# boost: ").Append(Fmt(s.BoostDb)).Append(" dB (headroom ").Append(Fmt(h.HeadroomDb)).Append(" dB)\r\n");
            t.Append("Device: ").Append(CleanPattern(devicePattern)).Append("\r\n");
            t.Append("Preamp: ").Append(Fmt(h.PreampDb)).Append(" dB\r\n");
            var pairs = new List<string>();
            for (int i = 0; i < Bands.Length; i++) pairs.Add(Bands[i].ToString(Inv) + " " + Fmt(s.Gains[i]));
            t.Append("GraphicEQ: ").Append(string.Join("; ", pairs)).Append("\r\n");
            foreach (var b in s.Bands)
                t.Append("Filter: ON ").Append(EqBand.Code(b.Type)).Append(" Fc ").Append(Fmt(b.FreqHz)).Append(" Hz Gain ").Append(Fmt(b.GainDb))
                 .Append(" dB Q ").Append(Math.Round(b.Q, 3).ToString("0.###", Inv)).Append("\r\n");
            return t.ToString();
        }

        static readonly Regex FilterRx = new Regex(@"^\s*ON\s+([A-Za-z]+)\s+Fc\s*([-+0-9.eE]+)\s*Hz\s+Gain\s*([-+0-9.eE]+)\s*dB\s+Q\s*([-+0-9.eE]+)", RegexOptions.CultureInvariant);

        /// <summary>Parses a per-device file (ours, or the pre-0.2 single-file format). Null if it has no GraphicEQ line.</summary>
        internal static EqSettings ParseDeviceFile(string text, out string devicePattern)
        {
            devicePattern = null;
            if (text == null) return null;
            var s = new EqSettings(); bool graphic = false;
            foreach (var raw in text.Split('\n'))
            {
                var l = raw.Trim();
                if (l.StartsWith("#"))
                {
                    int i = l.IndexOf("preset: ", StringComparison.Ordinal);
                    if (i >= 0 && s.Label == null) { s.Label = l.Substring(i + 8).Trim(); continue; }
                    if (l.StartsWith("# boost:", StringComparison.Ordinal))
                    {
                        var m = Regex.Match(l, @"^# boost:\s*([-+0-9.]+)");
                        double b;
                        if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out b)) s.BoostDb = b;
                    }
                    continue;
                }
                int c = l.IndexOf(':');
                if (c < 0) continue;
                string key = l.Substring(0, c).Trim(), val = l.Substring(c + 1).Trim();
                if (key == "Device" && devicePattern == null) devicePattern = val;
                else if (key == "GraphicEQ" && !graphic)
                {
                    var map = new Dictionary<int, double>();
                    foreach (var pair in val.Split(';'))
                    {
                        var parts = pair.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        double f, g;
                        if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, Inv, out f) && double.TryParse(parts[1], NumberStyles.Float, Inv, out g))
                            map[(int)Math.Round(f)] = g;
                    }
                    for (int i = 0; i < Bands.Length; i++) { double g; if (!map.TryGetValue(Bands[i], out g)) return null; s.Gains[i] = g; }
                    graphic = true;
                }
                else if (key.StartsWith("Filter", StringComparison.Ordinal))
                {
                    var m = FilterRx.Match(val);
                    EqFilterType t; double f, g, q;
                    if (m.Success && EqBand.TryParseCode(m.Groups[1].Value, out t) && double.TryParse(m.Groups[2].Value, NumberStyles.Float, Inv, out f)
                        && double.TryParse(m.Groups[3].Value, NumberStyles.Float, Inv, out g) && double.TryParse(m.Groups[4].Value, NumberStyles.Float, Inv, out q))
                        s.Bands.Add(new EqBand(t, f, g, q));
                }
            }
            return graphic ? s : null;
        }

        // ================================================================= public API: by endpoint (any output device)

        static string RequireDir(string deviceLabel)
        {
            var dir = ConfigDir;
            if (dir == null)
                throw new DeviceException("Equalizer APO is not installed. Install it (free, open source), tick \"" + deviceLabel + "\" in its Configurator, restart Windows, then try again.");
            return dir;
        }

        /// <summary>Writes the EQ + Boost for one playback endpoint. Replaces any other Perifericious file aimed at the same device.</summary>
        public static void Apply(EqSettings settings, ApoEndpoint endpoint)
        {
            if (endpoint == null) throw new ArgumentNullException("endpoint");
            var dir = RequireDir(endpoint.DisplayName);
            Write(dir, StemFor(endpoint), DevicePatternFor(endpoint), settings, ListOutputs(true));
        }

        /// <summary>What Perifericious applied to this endpoint (its own file, else a name-target file that matches it), or null.</summary>
        public static EqSettings Read(ApoEndpoint endpoint)
        {
            var dir = ConfigDir;
            return dir == null || endpoint == null ? null : Read(dir, endpoint);
        }

        internal static EqSettings Read(string configDir, ApoEndpoint endpoint)
        {
            string pat;
            var own = ReadFile(Path.Combine(configDir, FileFor(endpoint)), out pat)
                   ?? ReadFile(Path.Combine(configDir, OldFolderName, StemFor(endpoint) + ".txt"), out pat);   // 0.2, until the next write
            if (own != null) return own;
            foreach (var f in DeviceFiles(configDir).Concat(OldDeviceFiles(configDir)))
            {
                var s = ReadFile(f, out pat);
                if (s != null && pat != null && MatchDevice(endpoint.DeviceString, pat)) return s;
            }
            return null;
        }

        /// <summary>Stops Perifericious's EQ/Boost on this endpoint (deletes its file; the include stays and is harmless).</summary>
        public static void Remove(ApoEndpoint endpoint)
        {
            var dir = ConfigDir;
            if (dir == null || endpoint == null) return;
            RemoveMatching(dir, endpoint.DeviceString, ListOutputs(true));
        }

        // ================================================================= public API: by name pattern (model pack "eq_device"; legacy)

        /// <summary>Gains (10, dB) currently written for the VOID, or null.</summary>
        public static double[] ReadCurrent() { return ReadCurrentFor(DeviceName); }
        public static string ReadCurrentLabel() { return ReadCurrentLabelFor(DeviceName); }
        public static double[] ReadCurrentFor(string device) { var s = ReadFor(device); return s == null ? null : s.Gains; }
        public static string ReadCurrentLabelFor(string device) { var s = ReadFor(device); return s == null ? null : (s.Label ?? "custom"); }

        public static EqSettings ReadFor(string device)
        {
            var dir = ConfigDir;
            return dir == null ? null : ReadFor(dir, device);
        }

        internal static EqSettings ReadFor(string configDir, string device)
        {
            if (string.IsNullOrEmpty(device)) device = DeviceName;
            string pat;
            var s = ReadFile(Path.Combine(configDir, FileFor(device)), out pat)
                 ?? ReadFile(Path.Combine(configDir, OldFolderName, StemFor(device) + ".txt"), out pat);   // 0.2, until the next write
            if (s != null) return s;
            foreach (var legacy in LegacyFiles(configDir))      // 0.1 layout, until the next write migrates it
            {
                s = ReadFile(legacy, out pat);
                if (s != null && pat != null && pat.Equals(CleanPattern(device), StringComparison.OrdinalIgnoreCase)) return s;
            }
            return null;
        }

        /// <summary>Writes 10 graphic gains for the VOID headset (legacy).</summary>
        public static void Apply(double[] gainsDb, string label) { ApplyFor(gainsDb, label, DeviceName); }

        /// <summary>Writes 10 graphic gains for a name target (the model pack's "eq_device"); keeps that target's Boost and
        /// parametric bands. This is what the current EQ card calls.</summary>
        public static void ApplyFor(double[] gainsDb, string label, string device)
        {
            var dir = RequireDir(device);
            Apply(gainsDb, label, dir, device, ListOutputs(true));
        }

        /// <summary>Writes full settings for a name target.</summary>
        public static void ApplyFor(EqSettings settings, string device)
        {
            var dir = RequireDir(device);
            CheckName(device);
            Write(dir, StemFor(device), device, settings, ListOutputs(true));
        }

        public static void RemoveFor(string device)
        {
            var dir = ConfigDir;
            if (dir == null || string.IsNullOrEmpty(device)) return;
            RemoveFile(dir, Path.Combine(dir, FileFor(device)));
        }

        // test seams (temp config folders; no registry)
        internal static double[] ReadCurrent(string configDir) { return ReadCurrent(configDir, DeviceName); }
        internal static double[] ReadCurrent(string configDir, string device) { var s = ReadFor(configDir, device); return s == null ? null : s.Gains; }
        internal static string ReadCurrentLabel(string configDir) { return ReadCurrentLabel(configDir, DeviceName); }
        internal static string ReadCurrentLabel(string configDir, string device) { var s = ReadFor(configDir, device); return s == null ? null : (s.Label ?? "custom"); }
        internal static void Apply(double[] gainsDb, string label, string configDir) { Apply(gainsDb, label, configDir, DeviceName, null); }
        internal static void Apply(double[] gainsDb, string label, string configDir, string device) { Apply(gainsDb, label, configDir, device, null); }

        internal static void Apply(double[] gainsDb, string label, string configDir, string device, IList<ApoEndpoint> known)
        {
            CheckName(device);
            if (gainsDb == null || gainsDb.Length != Bands.Length) throw new ArgumentException("Need exactly 10 band gains");
            var cur = ReadFor(configDir, device);
            var s = new EqSettings { Gains = (double[])gainsDb.Clone(), Label = label };
            if (cur != null) { s.BoostDb = cur.BoostDb; s.Bands = cur.Bands; }
            Write(configDir, StemFor(device), device, s, known);
        }

        internal static void ApplyTo(string configDir, EqSettings s, ApoEndpoint e, IList<ApoEndpoint> known) { Write(configDir, StemFor(e), DevicePatternFor(e), s, known); }
        internal static void ApplyTo(string configDir, EqSettings s, string device, IList<ApoEndpoint> known) { CheckName(device); Write(configDir, StemFor(device), device, s, known); }

        static void CheckName(string device)
        {
            if (string.IsNullOrEmpty(device) || device.IndexOfAny(new[] { '\r', '\n' }) >= 0 || device.Trim().Length == 0) throw new ArgumentException("Bad playback device name");
        }

        // ================================================================= writing

        /// <summary>Every write/remove in APO's config folder runs under this lock (one at a time, in call order), so quick
        /// A/B flips or overlapping edits can never interleave the per-device files and the index.</summary>
        static readonly object WriteLock = new object();

        internal static void Write(string configDir, string stem, string devicePattern, EqSettings settings, IList<ApoEndpoint> known)
        {
            var text = BuildDeviceFile(devicePattern, settings);    // validates (ArgumentException) before touching anything
            lock (WriteLock)
            {
                CheckIndexIsOurs(configDir);
                try
                {
                    MigrateOld(configDir);
                    var folder = Path.Combine(configDir, FolderName);
                    Directory.CreateDirectory(folder);
                    var target = Path.Combine(folder, stem + ".txt");
                    // one Perifericious EQ per device: drop (or narrow) our other files that aim at the same device
                    foreach (var f in DeviceFiles(configDir))
                    {
                        if (string.Equals(f, target, StringComparison.OrdinalIgnoreCase)) continue;
                        string pat;
                        var old = ReadFile(f, out pat);
                        if (old == null && pat == null) continue;
                        if (SameTarget(pat, devicePattern, known))
                            Supersede(configDir, f, pat, old, known, e => MatchDevice(e.DeviceString, devicePattern));
                    }
                    WriteAtomic(target, text);
                    WriteIndex(configDir);
                    EnsureInclude(configDir);
                }
                catch (UnauthorizedAccessException) { throw new DeviceException("No permission to write Equalizer APO's config folder (" + configDir + ")."); }
                catch (IOException e) { throw new DeviceException("Could not write the EQ file: " + e.Message); }
            }
        }

        /// <summary>Takes file f (pattern pat, settings s) away from the endpoints in the target. If its name pattern also
        /// serves known endpoints outside the target, those keep their EQ: each first gets its own per-GUID file with the
        /// same settings, so changing or switching off one endpoint never silently changes another.</summary>
        static void Supersede(string configDir, string f, string pat, EqSettings s, IList<ApoEndpoint> known, Func<ApoEndpoint, bool> inTarget)
        {
            if (known != null && s != null && pat != null)
                foreach (var e in known.Where(x => MatchDevice(x.DeviceString, pat) && !inTarget(x)))
                {
                    var own = Path.Combine(configDir, FolderName, StemFor(e) + ".txt");
                    if (!string.Equals(own, f, StringComparison.OrdinalIgnoreCase) && !File.Exists(own))
                        WriteAtomic(own, BuildDeviceFile(DevicePatternFor(e), s));
                }
            DeleteRetry(f);
        }

        static bool SameTarget(string a, string b, IList<ApoEndpoint> known)
        {
            if (a == null || b == null) return false;
            if (CleanPattern(a).Equals(CleanPattern(b), StringComparison.OrdinalIgnoreCase)) return true;
            if (known == null) return false;
            return known.Any(e => MatchDevice(e.DeviceString, a) && MatchDevice(e.DeviceString, b));
        }

        internal static void RemoveMatching(string configDir, string deviceString) { RemoveMatching(configDir, deviceString, null); }

        /// <summary>Stops every Perifericious file that reaches this endpoint. A name-target file that also serves other known
        /// endpoints is narrowed (they get their own per-GUID copy) instead of being taken from them too.</summary>
        internal static void RemoveMatching(string configDir, string deviceString, IList<ApoEndpoint> known)
        {
            lock (WriteLock)
            {
                try
                {
                    MigrateOld(configDir);
                    bool changed = false;
                    foreach (var f in DeviceFiles(configDir))
                    {
                        string pat;
                        var s = ReadFile(f, out pat);
                        if (pat == null || !MatchDevice(deviceString, pat)) continue;
                        Supersede(configDir, f, pat, s, known, e => string.Equals(e.DeviceString, deviceString, StringComparison.OrdinalIgnoreCase));
                        changed = true;
                    }
                    if (changed && File.Exists(Path.Combine(configDir, FileName))) WriteIndex(configDir);
                }
                catch (UnauthorizedAccessException) { throw new DeviceException("No permission to change Equalizer APO's config folder (" + configDir + ")."); }
                catch (IOException e) { throw new DeviceException("Could not remove the EQ file: " + e.Message); }
            }
        }

        static void RemoveFile(string configDir, string path)
        {
            lock (WriteLock)
            {
                try
                {
                    MigrateOld(configDir);
                    DeleteRetry(path);
                    if (File.Exists(Path.Combine(configDir, FileName))) WriteIndex(configDir);
                }
                catch (UnauthorizedAccessException) { throw new DeviceException("No permission to change Equalizer APO's config folder (" + configDir + ")."); }
                catch (IOException e) { throw new DeviceException("Could not remove the EQ file: " + e.Message); }
            }
        }

        internal static List<string> DeviceFiles(string configDir)
        {
            var folder = Path.Combine(configDir, FolderName);
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "*.txt").Where(f => !f.EndsWith(".tmp.txt", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
        }

        static EqSettings ReadFile(string path, out string pattern)
        {
            pattern = null;
            try { return File.Exists(path) ? ParseDeviceFile(File.ReadAllText(path, Utf8), out pattern) : null; }
            catch { return null; }
        }

        /// <summary>The index text: header + one Include per device file, sorted (ordinal) by file name.</summary>
        internal static string BuildIndex(IEnumerable<string> stems)
        {
            var t = new StringBuilder();
            t.Append(IndexHeader).Append("\r\n");
            t.Append("# One Include per playback device; each file starts with its own Device: line.\r\n");
            foreach (var s in stems) t.Append("Include: ").Append(FolderName).Append('\\').Append(s).Append(".txt\r\n");
            return t.ToString();
        }

        static void CheckIndexIsOurs(string configDir)
        {
            var path = Path.Combine(configDir, FileName);
            string old = null;
            try { if (File.Exists(path)) old = File.ReadAllText(path, Utf8); } catch { }
            if (old != null && !old.Contains(Marker)) throw ForeignIndex();
        }

        static void WriteIndex(string configDir)
        {
            var text = BuildIndex(DeviceFiles(configDir).Select(f => Path.GetFileNameWithoutExtension(f)));
            var path = Path.Combine(configDir, FileName);
            if (File.Exists(path))
            {
                var old = File.ReadAllText(path, Utf8);
                if (old == text) return;
                if (!old.Contains(Marker)) throw ForeignIndex();
            }
            WriteAtomic(path, text);
        }

        static void WriteAtomic(string dst, string text)
        {
            var tmp = dst + ".tmp";
            try
            {
                Retry(() => File.WriteAllText(tmp, text, Utf8));
                Retry(() => { if (File.Exists(dst)) File.Replace(tmp, dst, null); else File.Move(tmp, dst); });
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        static void DeleteRetry(string path) { Retry(() => { if (File.Exists(path)) File.Delete(path); }); }

        /// <summary>Equalizer APO re-reads its config files on every change, in each audio engine, opening them without
        /// FILE_SHARE_DELETE, so a replace/delete that lands during such a read fails with a sharing violation. APO's own
        /// reader retries on that; so do we: up to 10 tries, 30 ms apart.</summary>
        internal static void Retry(Action a)
        {
            for (int i = 0; ; i++)
            {
                try { a(); return; }
                catch (IOException e) { if (i >= 9 || !IsTransient(e)) throw; }
                catch (UnauthorizedAccessException) { if (i >= 9) throw; }   // a file pending delete reads as access denied briefly
                System.Threading.Thread.Sleep(30);
            }
        }

        static bool IsTransient(IOException e)
        {
            int code = Marshal.GetHRForException(e) & 0xFFFF;
            // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION, ERROR_UNABLE_TO_REMOVE_REPLACED, ERROR_UNABLE_TO_MOVE_REPLACEMENT(_2)
            return code == 32 || code == 33 || code == 1175 || code == 1176 || code == 1177;
        }

        // ---- config.txt: our one line

        static bool IsIncludeOf(string line, string file)
        {
            var l = line.Trim();
            if (!l.StartsWith("Include:", StringComparison.Ordinal)) return false;
            return l.Substring(8).Trim().Equals(file, StringComparison.OrdinalIgnoreCase);
        }

        static bool IsOurInclude(string line) { return IsIncludeOf(line, FileName); }

        /// <summary>The 0.2 line "Include: openperiph.txt" (also how 0.1 included its single file).</summary>
        static bool IsOldInclude(string line) { return IsIncludeOf(line, OldFileName); }

        static readonly Regex LegacyIncludeRx = new Regex(@"^\s*Include:\s*(openperiph-[a-z0-9-]+\.txt)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        static DeviceException ForeignIndex()
        {
            return new DeviceException("Equalizer APO's config folder already has a " + FileName + " that Perifericious did not write. Rename it, then try again.");
        }

        /// <summary>Appends "Include: perifericious.txt" to config.txt once (byte-exact otherwise; creates config.txt if missing).</summary>
        internal static void EnsureInclude(string configDir)
        {
            lock (WriteLock)
            {
                var main = Path.Combine(configDir, "config.txt");
                if (!File.Exists(main))
                {
                    SaveState(configDir, StateCreated);
                    Retry(() => File.WriteAllText(main, IncludeLine + "\r\n", Utf8));
                    return;
                }
                var bytes = File.ReadAllBytes(main);
                if (SplitLines(bytes).Any(seg => IsOurInclude(Ascii(seg)))) return;
                bool needNl = bytes.Length > 0 && bytes[bytes.Length - 1] != (byte)'\n';
                if (needNl) SaveState(configDir, StateAddedNewline);     // so RemoveAll can take that separator back out
                Retry(() =>
                {
                    using (var fs = new FileStream(main, FileMode.Append, FileAccess.Write, FileShare.Read))
                    {
                        var add = Encoding.ASCII.GetBytes((needNl ? "\r\n" : "") + IncludeLine + "\r\n");
                        fs.Write(add, 0, add.Length);
                    }
                });
            }
        }

        // What EnsureInclude did to config.txt besides adding our line, so RemoveAll can undo it byte-for-byte.
        // Kept in our folder without a .txt extension: never included by APO, never listed as a device file.
        const string StateFile = "config-state";
        const string StateCreated = "created", StateAddedNewline = "added-newline";

        static void SaveState(string configDir, string state)
        {
            var folder = Path.Combine(configDir, FolderName);
            Directory.CreateDirectory(folder);
            WriteAtomic(Path.Combine(folder, StateFile), state + "\r\n");
        }

        static string LoadState(string configDir) { return LoadState(configDir, FolderName); }

        static string LoadState(string configDir, string folderName)
        {
            try { var p = Path.Combine(configDir, folderName, StateFile); return File.Exists(p) ? File.ReadAllText(p, Utf8).Trim() : null; }
            catch { return null; }
        }

        /// <summary>Removes our Include line(s) and undoes what EnsureInclude added with them: the newline it put after the
        /// user's last line, or config.txt itself if Perifericious (or OpenPeriph) created it and nothing else is in it now.
        /// oldOurs: the 0.2 "Include: openperiph.txt" line is ours too (no foreign openperiph.txt next to it).</summary>
        static void RemoveOurInclude(string main, string state, bool oldOurs)
        {
            if (!File.Exists(main)) return;
            Func<string, bool> ours = l => IsOurInclude(l) || (oldOurs && IsOldInclude(l));
            var segs = SplitLines(File.ReadAllBytes(main));
            bool ourLast = segs.Count > 0 && ours(Ascii(segs[segs.Count - 1]));
            if (!RemoveLines(main, l => ours(l) || LegacyIncludeRx.IsMatch(l.TrimEnd('\r', '\n')))) return;
            if (state == StateCreated)
            {
                if (new FileInfo(main).Length == 0) DeleteRetry(main);
            }
            else if (state == StateAddedNewline && ourLast)
            {
                var b = File.ReadAllBytes(main);
                if (b.Length >= 2 && b[b.Length - 2] == (byte)'\r' && b[b.Length - 1] == (byte)'\n')
                    ReplaceBytes(main, Sub(b, 0, b.Length - 2));
            }
        }

        static string Ascii(byte[] seg) { return Encoding.UTF8.GetString(seg); }

        static List<byte[]> SplitLines(byte[] b)
        {
            var r = new List<byte[]>(); int st = 0;
            for (int i = 0; i < b.Length; i++)
                if (b[i] == (byte)'\n') { r.Add(Sub(b, st, i + 1 - st)); st = i + 1; }
            if (st < b.Length) r.Add(Sub(b, st, b.Length - st));
            return r;
        }

        static byte[] Sub(byte[] b, int st, int n) { var r = new byte[n]; Buffer.BlockCopy(b, st, r, 0, n); return r; }

        /// <summary>The line ending of one SplitLines segment ("\r\n", "\n" or "" for a last line without one).</summary>
        static string LineEnd(byte[] seg)
        {
            int n = seg.Length;
            if (n >= 2 && seg[n - 2] == (byte)'\r' && seg[n - 1] == (byte)'\n') return "\r\n";
            return n >= 1 && seg[n - 1] == (byte)'\n' ? "\n" : "";
        }

        /// <summary>Replaces config.txt with these bytes in one step (temp file + File.Replace, retried).</summary>
        static void ReplaceBytes(string main, byte[] bytes)
        {
            var tmp = main + ".perifericious.tmp";
            try
            {
                Retry(() => File.WriteAllBytes(tmp, bytes));
                Retry(() => File.Replace(tmp, main, null));
            }
            catch { try { File.Delete(tmp); } catch { } throw; }
        }

        /// <summary>Rewrites config.txt line by line (map returns the new bytes for a line, or null to drop it), leaving
        /// every other byte as it was. True if something changed.</summary>
        static bool RewriteLines(string main, Func<byte[], byte[]> map)
        {
            if (!File.Exists(main)) return false;
            var segs = SplitLines(File.ReadAllBytes(main));
            var outp = new MemoryStream();
            bool changed = false;
            foreach (var s in segs)
            {
                var n = map(s);
                if (n != s) changed = true;
                if (n != null) outp.Write(n, 0, n.Length);
            }
            if (!changed) return false;
            ReplaceBytes(main, outp.ToArray());
            return true;
        }

        /// <summary>Removes config.txt lines matching pred, leaving every other byte as it was. True if something changed.</summary>
        static bool RemoveLines(string main, Func<string, bool> pred)
        {
            return RewriteLines(main, s => pred(Ascii(s)) ? null : s);
        }

        // ---- the 0.1 / 0.2 (OpenPeriph) layouts

        static bool HasOldMarker(string text) { return text != null && text.IndexOf(OldMarker, StringComparison.OrdinalIgnoreCase) >= 0; }

        static string ReadText(string path)
        {
            try { return File.Exists(path) ? File.ReadAllText(path, Utf8) : null; }
            catch { return null; }
        }

        /// <summary>openperiph.txt is ours (or absent): written by OpenPeriph 0.1/0.2. A foreign one, and its Include line, are
        /// never touched.</summary>
        static bool OldIndexIsOurs(string configDir)
        {
            var p = Path.Combine(configDir, OldFileName);
            return !File.Exists(p) || HasOldMarker(ReadText(p));
        }

        /// <summary>0.2 device files: openperiph\*.txt that start with the 0.2 header.</summary>
        internal static List<string> OldDeviceFiles(string configDir)
        {
            var folder = Path.Combine(configDir, OldFolderName);
            try
            {
                if (!Directory.Exists(folder)) return new List<string>();
                return Directory.GetFiles(folder, "*.txt").Where(f => !f.EndsWith(".tmp.txt", StringComparison.OrdinalIgnoreCase))
                    .Where(f => { var t = ReadText(f); return t != null && t.StartsWith(OldHeader, StringComparison.Ordinal); })
                    .OrderBy(f => Path.GetFileName(f), StringComparer.Ordinal).ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>0.1 files: openperiph.txt holding one EQ itself (not the 0.2 index), and openperiph-slug.txt.</summary>
        static IEnumerable<string> LegacyFiles(string configDir)
        {
            var l = new List<string>();
            try
            {
                var idx = Path.Combine(configDir, OldFileName);
                var x = ReadText(idx);
                if (x != null && !x.StartsWith(OldIndexHeader, StringComparison.Ordinal) && HasOldMarker(x)) l.Add(idx);
                l.AddRange(Directory.GetFiles(configDir, "openperiph-*.txt").OrderBy(f => f, StringComparer.Ordinal));
            }
            catch { }
            return l;
        }

        /// <summary>Moves the 0.1 and 0.2 (OpenPeriph) layouts to the current one, so APO goes straight from the old files to
        /// the new ones: 1. every old EQ is copied into perifericious\ (a file already there wins) and the 0.2 config-state
        /// with it; 2. the index is rebuilt; 3. "Include: openperiph.txt" in config.txt becomes "Include: perifericious.txt"
        /// in the same place with the same line ending (one atomic replace; dropped if ours is already there) and 0.1's
        /// "Include: openperiph-slug.txt" lines go; 4. the old files are deleted. A foreign openperiph.txt is left alone.
        /// Runs under WriteLock before every write or remove; a no-op once nothing old is left.</summary>
        internal static void MigrateOld(string configDir)
        {
            lock (WriteLock) MigrateOldLocked(configDir);
        }

        static void MigrateOldLocked(string configDir)
        {
            var main = Path.Combine(configDir, "config.txt");
            var oldIdx = Path.Combine(configDir, OldFileName);
            var oldFolder = Path.Combine(configDir, OldFolderName);
            var oldState = Path.Combine(oldFolder, StateFile);
            bool oldOurs = OldIndexIsOurs(configDir);
            var old02 = OldDeviceFiles(configDir);
            var old01 = LegacyFiles(configDir).ToList();
            bool oldIncluded = oldOurs && File.Exists(main) && SplitLines(File.ReadAllBytes(main)).Any(seg => IsOldInclude(Ascii(seg)));
            bool legacyIncluded = File.Exists(main) && SplitLines(File.ReadAllBytes(main)).Any(seg => LegacyIncludeRx.IsMatch(Ascii(seg).TrimEnd('\r', '\n')));
            if (old02.Count == 0 && old01.Count == 0 && !File.Exists(oldState) && !oldIncluded && !legacyIncluded && !(oldOurs && File.Exists(oldIdx)))
                return;

            // 1. copy. When the new layout already has a file for the device, the newer of the two wins (an old tool such as
            // voidctl may have rewritten the old file after the app's last change). Only files that were moved (or are older
            // than the new copy) are deleted in step 4: a file that cannot be read stays where it is.
            var folder = Path.Combine(configDir, FolderName);
            var moved = new List<string>();
            foreach (var f in old02.Concat(old01))
            {
                string pat;
                var s = ReadFile(f, out pat);
                if (s == null || pat == null) continue;
                Directory.CreateDirectory(folder);
                var stem = old02.Contains(f) ? Path.GetFileNameWithoutExtension(f) : StemFor(pat);
                var dst = Path.Combine(folder, stem + ".txt");
                if (!File.Exists(dst) || File.GetLastWriteTimeUtc(f) > File.GetLastWriteTimeUtc(dst)) WriteAtomic(dst, BuildDeviceFile(pat, s));
                moved.Add(f);
            }
            var st = LoadState(configDir, OldFolderName);
            if (st != null && LoadState(configDir) == null) SaveState(configDir, st);
            // 2. index (also when the folder is still empty: the Include below must find it)
            if (oldIncluded || Directory.Exists(folder)) WriteIndex(configDir);
            // 3. config.txt
            if (oldIncluded || legacyIncluded)
            {
                bool haveOurs = SplitLines(File.ReadAllBytes(main)).Any(seg => IsOurInclude(Ascii(seg)));
                RewriteLines(main, seg =>
                {
                    var l = Ascii(seg);
                    if (LegacyIncludeRx.IsMatch(l.TrimEnd('\r', '\n'))) return null;
                    if (!oldIncluded || !IsOldInclude(l)) return seg;
                    if (haveOurs) return null;
                    haveOurs = true;
                    return Encoding.ASCII.GetBytes(IncludeLine + LineEnd(seg));
                });
            }
            // 4. delete (only what OpenPeriph wrote, and only what was moved above)
            foreach (var f in old02) if (moved.Contains(f)) DeleteRetry(f);
            DeleteRetry(oldState);
            if (Directory.Exists(oldFolder))
            {
                foreach (var f in Directory.GetFiles(oldFolder, "*.tmp")) DeleteRetry(f);   // its own half-written temp files
                if (!Directory.EnumerateFileSystemEntries(oldFolder).Any()) Directory.Delete(oldFolder);
            }
            foreach (var f in old01) if (moved.Contains(f)) DeleteRetry(f);
            if (oldOurs) DeleteRetry(oldIdx);
        }

        /// <summary>Takes Perifericious out of Equalizer APO completely: deletes our files and our Include line, and those of
        /// the 0.1/0.2 (OpenPeriph) layouts.</summary>
        public static void RemoveAll()
        {
            var dir = ConfigDir;
            if (dir != null) RemoveAll(dir);
        }

        internal static void RemoveAll(string configDir)
        {
            lock (WriteLock)
            {
                try
                {
                    var state = LoadState(configDir) ?? LoadState(configDir, OldFolderName);
                    bool oldOurs = OldIndexIsOurs(configDir);
                    foreach (var f in DeviceFiles(configDir)) DeleteRetry(f);
                    var folder = Path.Combine(configDir, FolderName);
                    DeleteRetry(Path.Combine(folder, StateFile));
                    if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
                    foreach (var f in OldDeviceFiles(configDir)) DeleteRetry(f);
                    var oldFolder = Path.Combine(configDir, OldFolderName);
                    DeleteRetry(Path.Combine(oldFolder, StateFile));
                    if (Directory.Exists(oldFolder) && !Directory.EnumerateFileSystemEntries(oldFolder).Any()) Directory.Delete(oldFolder);
                    foreach (var f in LegacyFiles(configDir)) DeleteRetry(f);
                    var idx = Path.Combine(configDir, FileName);
                    if (File.Exists(idx) && (ReadText(idx) ?? "").Contains(Marker)) DeleteRetry(idx);
                    if (oldOurs) DeleteRetry(Path.Combine(configDir, OldFileName));
                    RemoveOurInclude(Path.Combine(configDir, "config.txt"), state, oldOurs);
                }
                catch (UnauthorizedAccessException) { throw new DeviceException("No permission to change Equalizer APO's config folder (" + configDir + ")."); }
                catch (IOException e) { throw new DeviceException("Could not remove the EQ files: " + e.Message); }
            }
        }

        // ================================================================= config.txt check (read-only)

        /// <summary>Read-only look at the user's config.txt: is our Include there, is it behind someone's Device: line, and
        /// do the user's own lines change the level for every device (e.g. APO's default "Preamp: -6 dB").</summary>
        public sealed class ConfigReport
        {
            public bool Included;
            public string GatedByDevice;          // the user's "Device:" pattern our Include sits under, or null
            public double OtherPreampDb;          // sum of the user's Preamp lines that apply to all devices
            public List<string> Notes = new List<string>();
        }

        public static ConfigReport CheckConfig() { var d = ConfigDir; return d == null ? new ConfigReport() : CheckConfig(d); }

        internal static ConfigReport CheckConfig(string configDir)
        {
            var r = new ConfigReport();
            var main = Path.Combine(configDir, "config.txt");
            if (!File.Exists(main)) return r;
            string gate = null;
            foreach (var raw in File.ReadAllLines(main, Utf8))
            {
                var l = raw.Trim();
                int c = l.IndexOf(':');
                if (c < 0 || l.StartsWith("#")) continue;
                string key = l.Substring(0, c).Trim(), val = l.Substring(c + 1).Trim();
                if (key == "Device") gate = val.Equals("all", StringComparison.OrdinalIgnoreCase) ? null : val;
                else if (IsOurInclude(l) || IsOldInclude(l)) { r.Included = true; r.GatedByDevice = gate; break; }
                else if (key == "Preamp" && gate == null)
                {
                    var m = Regex.Match(val.Replace(',', '.'), @"^([-+0-9.eE]+)\s*dB");
                    double v;
                    if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out v)) r.OtherPreampDb += v;
                }
            }
            if (r.GatedByDevice != null)
                r.Notes.Add("Equalizer APO's config.txt has \"Device: " + r.GatedByDevice + "\" above Perifericious's Include line, so Perifericious's EQ only reaches that device. Add \"Device: all\" above the Include line in config.txt to fix it.");
            if (r.OtherPreampDb < 0)
                r.Notes.Add("Your own Equalizer APO settings lower every device by " + Fmt(-r.OtherPreampDb) + " dB (\"Preamp:\" in config.txt), which cancels part of Boost.");
            return r;
        }
    }

    /// <summary>The "Install Equalizer APO" guided flow. Perifericious never downloads or runs anything itself.</summary>
    public static class ApoSetupGuide
    {
        public const string DownloadUrl = EqualizerApo.DownloadUrl;

        /// <summary>The 4 steps, with the device named as Equalizer APO's Configurator lists it (Connector + Device columns).</summary>
        public static string[] Steps(string deviceLabel)
        {
            var d = string.IsNullOrEmpty(deviceLabel) ? "your headset" : "\"" + deviceLabel + "\"";
            return new[]
            {
                "Download Equalizer APO with the button below and install it.",
                "In the window that opens at the end, tick " + d + " and press OK.",
                "Restart Windows when the Configurator asks. Windows only loads the EQ at start-up.",
                "Come back to Perifericious and press \"Check again\"."
            };
        }

        public static string[] Steps(ApoEndpoint e) { return Steps(e == null ? null : e.DisplayName); }

        /// <summary>Re-check after the user followed the steps (registry, read-only; cheap enough for a button).</summary>
        public static ApoStatus Recheck(ApoEndpoint e)
        {
            if (e == null) return EqualizerApo.IsInstalled ? ApoStatus.DeviceNotFound : ApoStatus.NotInstalled;
            var fresh = EqualizerApo.ListOutputs(true).FirstOrDefault(x => string.Equals(x.Guid, e.Guid, StringComparison.OrdinalIgnoreCase));
            return EqualizerApo.StatusFor(fresh);
        }

        public static ApoStatus Recheck(string devicePattern) { return EqualizerApo.StatusFor(devicePattern); }
    }
}
