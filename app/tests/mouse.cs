// tests\mouse.cs - harness for LogitechMouse / LogitechReceivers.
//  1. Dry-run frame tests (no hardware): a scripted fake IHidppLink records every frame the module sends; frames are compared
//     byte-for-byte (the swId nibble is checked to be 0xA..0xF) with frames derived from the reference sources:
//       0x2201  Solaar settings_templates.py AdjustableDpi / produce_dpi_list
//       0x2202  Solaar settings_templates.py ExtendedAdjustableDpi (caps 0x10, list 0x20 skip 3, read 0x50, write 0x60 [00][X][Y][LOD])
//       0x8061  Solaar settings_templates.py ExtendedReportRate (list 0x10, read 0x20, write 0x30 [index]) + onboard-mode fallback
//       0x8070  Solaar LEDControl (0x70 / 0x80) + LEDZoneSetting (0x30 [zone][effectIdx][RGB][0..]) + hidpp20.LEDEffectsInfo
//       0x8071  Solaar RGBControl (0x50 [01 03 04] / [01 00 00], onboard mode 2/1) + RGBEffectSetting (0x10 ... suffix 01) + RGBEffectsInfo
//       0x2B5   Solaar receiver.py pairing-information register read (0x83B5) and parsing
//  2. Live G305 regression (LIGHTSPEED 046D:C53F): reads everything; writes DPI and report rate only after recording originals,
//     and restores them (DPI 1600->800->1600, report-rate host-mode path, onboard mode restored).
// Usage: test-mouse.exe [--dry] [--readonly] [--modeprobe]
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Perifericious
{
    /// <summary>Scripted fake link: answers IRoot.getFeature from a table, everything else from a responder; records frames.</summary>
    sealed class FakeLink : IHidppLink
    {
        public readonly Dictionary<int, int> Features = new Dictionary<int, int>();   // feature id -> index
        public Func<int, int, byte[], byte[]> Responder;                              // (featIdx, function nibble<<4, params) -> reply
        public readonly List<byte[]> Frames = new List<byte[]>();
        public bool Short = true;
        public bool HasShort { get { return Short; } }
        public void AddRef() { }
        public void Release() { }
        public byte[] Request(int devIdx, int b2, int b3, byte[] prms, int timeoutMs, bool matchFirstParam, out int hidpp10Error)
        {
            hidpp10Error = 0;
            prms = prms ?? new byte[0];
            var pkt = LogitechReceivers.BuildPacket(LogitechReceivers.NeedsLong(prms) || !Short, devIdx, b2, b3, prms);
            Frames.Add(pkt);
            byte[] r;
            if (b2 == 0 && (b3 & 0xF0) == 0x00)
            {
                int id = (pkt[4] << 8) | pkt[5]; int idx;
                r = new byte[] { (byte)(Features.TryGetValue(id, out idx) ? idx : 0) };
            }
            else r = Responder(b2, b3 & 0xF0, pkt.Skip(4).ToArray());
            var full = new byte[16];
            if (r != null) Array.Copy(r, full, Math.Min(16, r.Length));
            return full;
        }
        public void Clear() { Frames.Clear(); }
    }

    static class MouseTest
    {
        static int failures, dryPass;
        static void Fail(string m) { failures++; Console.WriteLine("FAIL: " + m); }

        static string Hex(byte[] b) { return string.Join(" ", b.Select(x => x.ToString("X2"))); }

        /// <summary>expected: hex bytes separated by spaces; "1x" = function 1, any valid swId (0xA..0xF) in the low nibble.
        /// Missing trailing bytes must be zero.</summary>
        static void Expect(string label, byte[] actual, string expected)
        {
            var tok = expected.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            bool ok = actual != null && (actual.Length == 7 || actual.Length == 20) && tok.Length <= actual.Length;
            if (ok && actual.Length != (tok[0] == "11" ? 20 : 7)) ok = false;
            for (int i = 0; ok && i < actual.Length; i++)
            {
                if (i >= tok.Length) { if (actual[i] != 0) ok = false; continue; }
                string t = tok[i];
                if (t.EndsWith("x")) { int hi = Convert.ToInt32(t.Substring(0, 1), 16); if ((actual[i] >> 4) != hi || (actual[i] & 0x0F) < 0x0A) ok = false; }
                else if (actual[i] != Convert.ToByte(t, 16)) ok = false;
            }
            if (ok) { dryPass++; Console.WriteLine("  ok   {0,-34} {1}", label, Hex(actual)); }
            else Fail(string.Format("{0}\n       got      {1}\n       expected {2}", label, actual == null ? "(none)" : Hex(actual), expected));
        }

        static void Check(string label, bool cond, string detail)
        {
            if (cond) { dryPass++; Console.WriteLine("  ok   {0,-34} {1}", label, detail); } else Fail(label + ": " + detail);
        }

        /// <summary>Frames sent to a feature index (root getFeature frames dropped).</summary>
        static List<byte[]> To(FakeLink l, int featIdx) { return l.Frames.Where(f => f[2] == featIdx).ToList(); }

        static byte[] B(params int[] v) { return v.Select(x => (byte)x).ToArray(); }

        // ------------------------------------------------------------------ dry-run tests

        static void DryRun()
        {
            Console.WriteLine("== Dry-run frame tests ==");

            // ---- receiver pairing register (Solaar receiver.py / hidpp10.read_register)
            int b2, b3;
            LogitechReceivers.RegisterReadId(LogitechReceivers.RegReceiverInfo, out b2, out b3);
            Expect("0x2B5 pairing read, LS slot 1", LogitechReceivers.BuildPacket(false, 0xFF, b2, b3, B(LogitechReceivers.PairingSubRegister(LogitechLinkKind.Lightspeed, 1))), "10 FF 83 B5 20");
            Expect("0x2B5 pairing read, Bolt slot 2", LogitechReceivers.BuildPacket(false, 0xFF, b2, b3, B(LogitechReceivers.PairingSubRegister(LogitechLinkKind.Bolt, 2))), "10 FF 83 B5 52");
            int wpid, kind;
            LogitechReceivers.ParsePairing(LogitechLinkKind.Lightspeed, B(0x20, 0x00, 0x08, 0x40, 0x74, 0, 0, 0x02), out wpid, out kind);
            Check("unifying-style pairing parse", wpid == 0x4074 && kind == 2, string.Format("wpid={0:X4} kind={1}", wpid, kind));
            LogitechReceivers.ParsePairing(LogitechLinkKind.Bolt, B(0x52, 0x02, 0x34, 0xB0), out wpid, out kind);
            Check("bolt pairing parse", wpid == 0xB034 && kind == 2, string.Format("wpid={0:X4} kind={1}", wpid, kind));
            string key = LogitechReceivers.InterfaceKey(@"\\?\hid#vid_046d&pid_c53f&mi_02&col01#7&35ed03b9&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}");
            string key2 = LogitechReceivers.InterfaceKey(@"\\?\hid#vid_046d&pid_c53f&mi_02&col02#7&35ed03b9&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}");
            Check("interface key groups collections", key == key2 && key == "vid_046d&pid_c53f&mi_02#7&35ed03b9&0", key);
            Check("wired candidate filter", LogitechReceivers.IsWiredMouseCandidate(0xC08B) && LogitechReceivers.IsWiredMouseCandidate(0xC332)
                && !LogitechReceivers.IsWiredMouseCandidate(0xC33F) && !LogitechReceivers.IsWiredMouseCandidate(0x0AB5) && !LogitechReceivers.IsWiredMouseCandidate(0xC53F), "G502 Hero/Proteus yes; G815, G733, receiver no");
            Expect("long-only wired getFeature frame", LogitechReceivers.BuildPacket(true, 0xFF, 0x00, 0x0A, B(0x22, 0x01)), "11 FF 00 0A 22 01");

            // ---- 0x2201 (G305-like: list 200..12000 step 50, current 1600, default 800)
            {
                var l = new FakeLink();
                l.Features[0x2201] = 0x1A; l.Features[0x8060] = 0x09; l.Features[0x8100] = 0x07; l.Features[0x1000] = 0x05;
                l.Responder = (fi, fn, p) =>
                {
                    if (fi == 0x1A && fn == 0x10) return B(0x00, 0x00, 0xC8, 0xE0, 0x32, 0x2E, 0xE0, 0x00, 0x00);
                    if (fi == 0x1A && fn == 0x20) return B(0x00, 0x06, 0x40, 0x03, 0x20);
                    return new byte[0];
                };
                var m = LogitechMouse.ForLink(l, 1, 4.2, LogitechLinkKind.Lightspeed, 0x4074);
                Check("0x2201 caps", m.HasDpi && !m.HasExtendedDpi && m.HasReportRate && !m.HasExtendedReportRate && m.HasOnboardProfiles && m.BatteryKind == MouseBatteryKind.Status && !m.HasLighting, m.CapabilitySummary);
                l.Clear();
                var o = m.GetDpiOptions();
                Check("0x2201 list", o.Min == 200 && o.Max == 12000 && o.Step == 50 && o.Values.Count == 237 && o.Default == 800, o + " n=" + o.Values.Count + " def=" + o.Default);
                Expect("0x2201 getSensorDpiList p0", To(l, 0x1A)[0], "10 01 1A 1x 00 00 00");
                l.Clear(); m.SetDpi(1600);
                Expect("0x2201 setSensorDpi 1600", To(l, 0x1A)[0], "10 01 1A 3x 00 06 40");
                Check("model from catalog", m.CatalogEntry != null && m.CatalogEntry.VerifiedOnHardware, m.CatalogEntry == null ? "null" : m.CatalogEntry.Name);
            }

            // ---- 0x2202 + 0x8061 (PRO X Superlight 2-like)
            {
                var l = new FakeLink();
                l.Features[0x2202] = 0x09; l.Features[0x8061] = 0x0B; l.Features[0x8100] = 0x0C; l.Features[0x1004] = 0x06;
                int mode = 1, rateIdx = 3, capFlags = 0x00, lod = 1;
                l.Responder = (fi, fn, p) =>
                {
                    if (fi == 0x09 && fn == 0x10) return B(0x00, 0x00, capFlags);
                    if (fi == 0x09 && fn == 0x20) return B(0x00, p[1], 0x00, 0x00, 0x64, 0xE0, 0x32, 0x7D, 0x00, 0x00, 0x00);   // 100..32000 step 50
                    if (fi == 0x09 && fn == 0x50) return B(0x00, 0x06, 0x40, 0x03, 0x20, 0x06, 0x40, 0x03, 0x20, lod);
                    if (fi == 0x0B && fn == 0x10) return B(0x00, 0x7F);
                    if (fi == 0x0B && fn == 0x20) return B(rateIdx);
                    if (fi == 0x0B && fn == 0x30) { if (mode == 1) throw new HidppException("Mouse rejected the value (invalid argument)", 0x02, false); rateIdx = p[0]; return new byte[0]; }
                    if (fi == 0x0C && fn == 0x20) return B(mode);
                    if (fi == 0x0C && fn == 0x10) { mode = p[0]; return new byte[0]; }
                    return new byte[0];
                };
                var m = LogitechMouse.ForLink(l, 1, 4.2, LogitechLinkKind.Lightspeed, 0x40A9);
                Check("0x2202/0x8061 caps", m.HasDpi && m.HasExtendedDpi && m.HasReportRate && m.HasExtendedReportRate && m.BatteryKind == MouseBatteryKind.Unified, m.CapabilitySummary);
                l.Clear();
                var o = m.GetDpiOptions();
                var f = To(l, 0x09);
                Expect("0x2202 getSensorCapabilities", f[0], "10 01 09 1x 00 00 00");
                Expect("0x2202 getSensorDpiRanges X p0", f[1], "10 01 09 2x 00 00 00");
                Expect("0x2202 getSensorDpi", f[f.Count - 1], "10 01 09 5x 00 00 00");
                Check("0x2202 list", o.Extended && o.Min == 100 && o.Max == 32000 && o.Step == 50 && o.Values.Count == 639 && o.Default == 800 && !o.SeparateY && !o.HasLod, o + " n=" + o.Values.Count);
                Check("0x2202 current", m.GetDpi() == 1600, m.GetDpi().ToString());
                l.Clear(); m.SetDpi(800);
                Expect("0x2202 setSensorDpi 800 (no Y/LOD)", To(l, 0x09)[0], "11 01 09 6x 00 03 20 00 00 00");
                // same sensor with separate Y and LOD
                capFlags = 0x03;
                var m2 = LogitechMouse.ForLink(l, 1, 4.2, LogitechLinkKind.Lightspeed, 0x40A9);
                l.Clear(); var o2 = m2.GetDpiOptions(); f = To(l, 0x09);
                Expect("0x2202 getSensorDpiRanges Y p0", f[2], "10 01 09 2x 00 01 00");
                Check("0x2202 Y/LOD flags", o2.SeparateY && o2.HasLod && o2.ValuesY != null && o2.ValuesY.Count == 639, "Y+LOD");
                l.Clear(); m2.SetDpi(3200);
                f = To(l, 0x09);
                Expect("0x2202 setSensorDpi 3200 Y+LOD", f[1], "11 01 09 6x 00 0C 80 0C 80 01");

                // 0x8061
                l.Clear();
                var us = m.GetReportRateOptionsUs();
                Expect("0x8061 getReportRateList", To(l, 0x0B)[0], "10 01 0B 1x 00 00 00");
                Check("0x8061 rates", string.Join(",", us) == "125,250,500,1000,2000,4000,8000", string.Join(",", us) + " us");
                Check("0x8061 ms view", string.Join(",", m.GetReportRateOptionsMs()) == "1,2,4,8" && m.GetReportRateMs() == 1, "ms 1,2,4,8 / current 1");
                l.Clear();
                try { m.SetReportRateUs(125); Fail("0x8061 set in onboard mode should throw"); }
                catch (DeviceException ex) { Check("0x8061 onboard-mode rule", ex.Message.Contains("host mode") && mode == 1, ex.Message); }
                Expect("0x8061 setReportRate 125us", To(l, 0x0B).First(x => (x[3] >> 4) == 3), "10 01 0B 3x 06 00 00");
                l.Clear();
                int got = m.SetReportRateUs(125, true);
                var onb = To(l, 0x0C);
                Expect("0x8100 setMode host", onb.First(x => (x[3] >> 4) == 1), "10 01 0C 1x 02 00 00");
                Check("0x8061 via host mode", got == 125 && mode == 2 && m.OriginalOnboardMode == 1 && m.GetReportRateMs() == 0 && LogitechMouse.UsToHz(got) == 8000, got + " us, mode " + mode);
                l.Clear(); m.SetReportRateMs(1);
                Expect("0x8061 setReportRate 1ms", To(l, 0x0B).First(x => (x[3] >> 4) == 3), "10 01 0B 3x 03 00 00");
            }

            // ---- 0x8070 (COLOR_LED_EFFECTS, G305/G703-like: 1 zone, effects Disabled + Static)
            {
                var l = new FakeLink();
                l.Features[0x2201] = 0x1A; l.Features[0x8070] = 0x06;
                int ledCtl = 0;
                l.Responder = (fi, fn, p) =>
                {
                    if (fi != 0x06) return new byte[0];
                    if (fn == 0x00) return B(0x01, 0x00, 0x00, 0x00, 0x01);
                    if (fn == 0x10) return B(p[0], 0x00, 0x01, 0x02, 0x00);
                    if (fn == 0x20) return p[1] == 0 ? B(p[0], 0x00, 0x00, 0x00) : B(p[0], 0x01, 0x00, 0x01);
                    if (fn == 0x70) return B(ledCtl);
                    if (fn == 0x80) { ledCtl = p[0]; return B(p[0]); }
                    return new byte[0];
                };
                l.Clear();
                var m = LogitechMouse.ForLink(l, 1, 4.2, LogitechLinkKind.Lightspeed, 0x4074);
                var f = To(l, 0x06);
                Expect("0x8070 getInfo", f[0], "10 01 06 0x 00 00 00");
                Expect("0x8070 getZoneInfo z0", f[1], "10 01 06 1x 00 FF 00");
                Expect("0x8070 getZoneEffectInfo z0 e1", f[3], "10 01 06 2x 00 01 00");
                Check("0x8070 zones", m.HasLighting && m.LightingFeature == 0x8070 && m.LightingZones.Count == 1 && m.LightingZones[0].StaticEffectIndex == 1 && m.LightingZones[0].Location == 1, m.LightingZones[0].ToString());
                l.Clear(); m.SetStaticColor(-1, 0x12, 0x34, 0x56); f = To(l, 0x06);
                Expect("0x8070 LEDControl read", f[0], "10 01 06 7x");
                Expect("0x8070 LEDControl = sw", f[1], "10 01 06 8x 01");
                Expect("0x8070 setZoneEffect static", f[2], "11 01 06 3x 00 01 12 34 56 00 00 00 00 00 00 00");
                l.Clear(); m.ReleaseLighting(); f = To(l, 0x06);
                Expect("0x8070 LEDControl restored", f[0], "10 01 06 8x 00");
                Check("0x8070 restore state", ledCtl == 0 && f.Count == 1, "ledCtl=" + ledCtl);
            }

            // ---- 0x8071 (RGB_EFFECTS, G502 X PLUS-like: 2 zones, Static at effect index 0)
            {
                var l = new FakeLink();
                l.Features[0x2201] = 0x08; l.Features[0x8071] = 0x09; l.Features[0x8100] = 0x0C;
                int mode = 1;
                byte[] sw = null;
                l.Responder = (fi, fn, p) =>
                {
                    if (fi == 0x0C && fn == 0x20) return B(mode);
                    if (fi == 0x0C && fn == 0x10) { mode = p[0]; return new byte[0]; }
                    if (fi != 0x09) return new byte[0];
                    if (fn == 0x00 && p[0] == 0xFF) return B(0xFF, 0xFF, 0x02, 0x00, 0x00, 0x00, 0x01);
                    if (fn == 0x00 && p[1] == 0xFF) return B(p[0], 0xFF, 0x00, (byte)(p[0] == 0 ? 1 : 2), 0x02);
                    if (fn == 0x00) return p[1] == 0 ? B(p[0], 0x00, 0x00, 0x01) : B(p[0], 0x01, 0x00, 0x0A);
                    if (fn == 0x50) { sw = p.Take(3).ToArray(); return B(p[0], p[1], p[2]); }
                    return new byte[0];
                };
                l.Clear();
                var m = LogitechMouse.ForLink(l, 1, 4.2, LogitechLinkKind.Lightspeed, 0x4099);
                var f = To(l, 0x09);
                Expect("0x8071 getInfo", f[0], "10 01 09 0x FF FF 00");
                Expect("0x8071 zone info z0", f[1], "10 01 09 0x 00 FF 00");
                Expect("0x8071 effect info z0 e0", f[2], "10 01 09 0x 00 00 00");
                Check("0x8071 zones", m.HasLighting && m.LightingFeature == 0x8071 && m.LightingZones.Count == 2 && m.LightingZones[1].Location == 2 && m.LightingZones.All(z => z.StaticEffectIndex == 0), string.Join("; ", m.LightingZones));
                l.Clear(); m.SetStaticColor(1, 0xAA, 0xBB, 0xCC);
                Expect("0x8071 claim: onboard -> host", To(l, 0x0C).First(x => (x[3] >> 4) == 1), "10 01 0C 1x 02 00 00");
                f = To(l, 0x09);
                Expect("0x8071 SetSWControl claim", f[0], "10 01 09 5x 01 03 04");
                Expect("0x8071 setRgbClusterEffect static", f[1], "11 01 09 1x 01 00 AA BB CC 00 00 00 00 00 00 00 01");
                Check("0x8071 one zone only", f.Count == 2, f.Count + " frames");
                l.Clear(); m.ReleaseLighting();
                Expect("0x8071 SetSWControl release", To(l, 0x09)[0], "10 01 09 5x 01 00 00");
                Expect("0x8071 onboard mode restored", To(l, 0x0C).First(x => (x[3] >> 4) == 1), "10 01 0C 1x 01 00 00");
                Check("0x8071 restore state", mode == 1 && sw != null && sw[1] == 0, "mode=" + mode);
            }

            // ---- catalog sanity
            var models = LogitechMouse.Models.ToList();
            Check("catalog", models.Count > 50 && models.Count(x => x.VerifiedOnHardware) == 1 && models.First(x => x.VerifiedOnHardware).Name.Contains("G305"),
                models.Count + " entries, verified: " + string.Join(",", models.Where(x => x.VerifiedOnHardware).Select(x => x.Name)));
            Console.WriteLine("Dry-run: {0} checks passed, {1} failed", dryPass, failures);
        }

        // ------------------------------------------------------------------ live

        static int Main(string[] args)
        {
            bool readOnly = args.Contains("--readonly");
            DryRun();
            if (args.Contains("--dry")) { Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILURE(S)"); return failures == 0 ? 0 : 1; }

            Console.WriteLine("\n== Live ==");
            foreach (var i in LogitechReceivers.EnumerateInterfaces()) Console.WriteLine("Interface: " + i);
            Console.WriteLine("Receiver present: " + LogitechMouse.IsReceiverPresent);
            if (!LogitechMouse.IsReceiverPresent) return 2;

            LogitechMouse m = null;
            var sw = Stopwatch.StartNew();
            for (int attempt = 1; attempt <= 8 && m == null; attempt++)
            {
                var t = Stopwatch.StartNew();
                var all = LogitechMouse.OpenAll();
                Console.WriteLine("OpenAll attempt {0}: {1} mouse/mice ({2} ms) {3}", attempt, all.Count, t.ElapsedMilliseconds, LogitechMouse.LastProbeStatus ?? "");
                foreach (var s in LogitechMouse.LastProbeSlots) Console.WriteLine("   slot " + s);
                foreach (var a in LogitechMouse.AsleepMice) Console.WriteLine("   asleep: " + a);
                // the live write test only ever targets the G305 (wpid 0x4074) on the C53F receiver
                m = all.FirstOrDefault(x => x.Wpid == 0x4074 && x.ConnectionPid == 0xC53F);
                foreach (var x in all) if (x != m) { Console.WriteLine("   other mouse (not touched): " + x.Name); x.Dispose(); }
                if (m == null) Thread.Sleep(2500);
            }
            if (m == null) { Console.WriteLine("G305 did not answer within ~{0} s: {1}", sw.Elapsed.TotalSeconds.ToString("0"), LogitechMouse.LastProbeStatus); return 3; }

            var tt = Stopwatch.StartNew();
            var single = LogitechMouse.TryOpen();
            Console.WriteLine("TryOpen (compat): {0} ({1} ms)", single != null ? single.Name : LogitechMouse.LastProbeStatus, tt.ElapsedMilliseconds);
            if (single != null) single.Dispose();

            using (m)
            {
                Console.WriteLine("Device index: {0}  HID++ {1}  wpid {2:X4}  via {3} {4:X4}  kind {5}", m.DeviceIndex, m.ProtocolVersion, m.Wpid, m.ConnectionName, m.ConnectionPid, m.KindName);
                Console.WriteLine("Name: " + m.Name);
                Console.WriteLine("Firmware: " + m.Firmware);
                Console.WriteLine("Catalog: {0} (verified={1})", m.CatalogEntry != null ? m.CatalogEntry.Name : "-", m.Model.VerifiedOnHardware);
                Console.WriteLine("Capabilities: {0}  [HasDpi={1} Ext={2} HasRate={3} Ext={4} Onboard={5} Battery={6} Lighting={7} 0x{8:X4}]",
                    m.CapabilitySummary, m.HasDpi, m.HasExtendedDpi, m.HasReportRate, m.HasExtendedReportRate, m.HasOnboardProfiles, m.BatteryKind, m.HasLighting, m.LightingFeature);
                if (m.LightingZones != null) foreach (var z in m.LightingZones) Console.WriteLine("  LED " + z);
                Console.WriteLine("Features:");
                foreach (var f in m.ListFeatures()) Console.WriteLine("  " + f);
                Try("Battery", () => m.ReadBattery().ToString());
                DpiOptions opts = null;
                Try("DPI options", () => { opts = m.GetDpiOptions(); return opts + " (" + opts.Values.Count + " values, default " + opts.Default + ")"; });
                Try("DPI current", () => m.GetDpi().ToString());
                Try("Report rates (ms)", () => string.Join(",", m.GetReportRateOptionsMs()));
                Try("Report rates (us)", () => string.Join(",", m.GetReportRateOptionsUs()));
                Try("Report rate", () => { int ms = m.GetReportRateMs(); return ms + " ms (" + LogitechMouse.MsToHz(ms) + " Hz)"; });
                Try("Onboard mode", () => { int x = m.GetOnboardMode(); return x + (x == 1 ? " (onboard)" : x == 2 ? " (host)" : ""); });
                Try("Active profile", () => m.GetActiveProfile().ToString());
                Try("Ping", () => m.Ping().ToString());

                if (args.Contains("--modeprobe"))
                {
                    int om = m.GetOnboardMode();
                    Console.WriteLine("\n== Mode probe: mode={0} dpi={1} rate={2}", om, m.GetDpi(), m.GetReportRateMs());
                    int other = om == LogitechMouse.ModeOnboard ? LogitechMouse.ModeHost : LogitechMouse.ModeOnboard;
                    m.SetOnboardMode(other);
                    Console.WriteLine("   switched: mode={0} dpi={1} rate={2}", m.GetOnboardMode(), m.GetDpi(), m.GetReportRateMs());
                    m.SetOnboardMode(om);
                    Console.WriteLine("   restored: mode={0} dpi={1} rate={2}", m.GetOnboardMode(), m.GetDpi(), m.GetReportRateMs());
                    return 0;
                }
                if (readOnly || opts == null) { Console.WriteLine("Read-only run, no writes."); Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILURE(S)"); return failures == 0 ? 0 : 1; }

                int origMode = m.GetOnboardMode();
                Console.WriteLine("\n== Write tests (original onboard mode = {0}) ==", origMode);
                bool needHost = false;

                // ---- DPI
                int origDpi = m.GetDpi();
                int target = opts.Snap(origDpi == 800 ? 1600 : 800);
                Console.WriteLine("DPI before={0}, setting {1}", origDpi, target);
                int after = -1;
                try { after = m.SetDpi(target); Console.WriteLine("DPI after={0}", after); }
                catch (DeviceException ex) { Console.WriteLine("DPI set in onboard mode failed: " + ex.Message); needHost = true; }
                if (after != target && !needHost) { Console.WriteLine("DPI did not apply in mode {0}; trying host mode", origMode); needHost = true; }
                if (needHost && origMode == LogitechMouse.ModeOnboard)
                {
                    m.SetOnboardMode(LogitechMouse.ModeHost);
                    Console.WriteLine("Onboard mode now {0}", m.GetOnboardMode());
                    after = m.SetDpi(target); Console.WriteLine("DPI after (host)={0}", after);
                }
                if (after != target) Fail("DPI read-back " + after + " != " + target);
                int restored = m.SetDpi(origDpi);
                Console.WriteLine("DPI restored={0} ({1})", restored, restored == origDpi ? "OK" : "MISMATCH");
                if (restored != origDpi) Fail("DPI restore");

                // ---- report rate
                int origRate = m.GetReportRateMs();
                var rates = m.GetReportRateOptionsMs();
                int rt = rates.FirstOrDefault(x => x != origRate);
                if (rt == 0) Console.WriteLine("Only one report rate supported; skipping");
                else
                {
                    Console.WriteLine("Rate before={0} ms, setting {1} ms", origRate, rt);
                    int ra = -1;
                    try { ra = m.SetReportRateMs(rt); Console.WriteLine("Rate after={0} ms", ra); }
                    catch (DeviceException ex)
                    {
                        Console.WriteLine("Rate set failed in mode {0}: {1}", m.GetOnboardMode(), ex.Message);
                        if (m.GetOnboardMode() == LogitechMouse.ModeOnboard)
                        {
                            needHost = true; m.SetOnboardMode(LogitechMouse.ModeHost);
                            Console.WriteLine("Onboard mode now {0}", m.GetOnboardMode());
                            ra = m.SetReportRateMs(rt); Console.WriteLine("Rate after (host)={0} ms", ra);
                        }
                    }
                    if (ra != rt) Fail("rate read-back " + ra + " != " + rt);
                    // also exercise the allowHostMode path from onboard mode
                    if (origMode == LogitechMouse.ModeOnboard)
                    {
                        m.SetReportRateMs(origRate); m.SetOnboardMode(LogitechMouse.ModeOnboard);
                        int ra2 = m.SetReportRateMs(rt, true);
                        Console.WriteLine("Rate via allowHostMode={0} ms, mode now {1}", ra2, m.GetOnboardMode());
                        if (ra2 != rt) Fail("allowHostMode rate");
                    }
                    int rr = m.SetReportRateMs(origRate);
                    Console.WriteLine("Rate restored={0} ms ({1})", rr, rr == origRate ? "OK" : "MISMATCH");
                    if (rr != origRate) Fail("rate restore");
                }

                // ---- restore mode
                int nowMode = m.GetOnboardMode();
                if (nowMode != origMode)
                {
                    m.SetOnboardMode(origMode);
                    nowMode = m.GetOnboardMode();
                }
                Console.WriteLine("Onboard mode before={0} after-test={1} ({2})", origMode, nowMode, nowMode == origMode ? "restored OK" : "MISMATCH");
                if (nowMode != origMode) Fail("mode restore");
                Console.WriteLine("Final: DPI={0} rate={1} ms mode={2}  host-mode-needed={3}", m.GetDpi(), m.GetReportRateMs(), m.GetOnboardMode(), needHost);
            }
            Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILURE(S)");
            return failures == 0 ? 0 : 1;
        }

        static void Try(string label, Func<string> f)
        {
            var t = Stopwatch.StartNew();
            try { Console.WriteLine("{0}: {1}  [{2} ms]", label, f(), t.ElapsedMilliseconds); }
            catch (DeviceException ex) { Console.WriteLine("{0}: ERROR {1}", label, ex.Message); failures++; }
        }
    }
}
