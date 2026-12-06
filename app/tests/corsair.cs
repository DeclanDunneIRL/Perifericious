// Console harness for CorsairBragi.cs + CorsairVoid.cs (shim). EQ tests moved to tests\eq.cs.
//   build: build.ps1 -Test corsair -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs
//   test-corsair.exe          dry-run frame checks (all models) + live test on the attached VOID WIRELESS v2
//                             (reads; sidetone/auto-off write + read-back + restore; NO lighting writes)
//   test-corsair.exe dry      dry-run frame checks only (no device I/O)
// Expected bytes for the other models are hand-assembled from the reference sources (hidapi's leading 0x00 report byte
// removed): HeadsetControl lib/devices/corsair_void_v2w.hpp + corsair_virtuoso_xt.hpp, OpenLinkHub src/devices/<model>/*.go.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using Perifericious;

static class CorsairTest
{
    static int fails;

    static void Check(bool ok, string what)
    {
        Console.WriteLine("  [{0}] {1}", ok ? "PASS" : "FAIL", what);
        if (!ok) fails++;
    }

    static string Hex(byte[] b, int n)
    {
        return string.Join(" ", b.Take(n).Select(x => x.ToString("X2")));
    }

    static int Main(string[] args)
    {
        bool dry = args.Length > 0 && args[0].Equals("dry", StringComparison.OrdinalIgnoreCase);
        DryRun();
        DryRunFamily();
        if (!dry) Live();
        Console.WriteLine();
        Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : fails + " CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ frames (no I/O)
    static void DryRun()
    {
        Console.WriteLine("== Dry-run: frame bytes ==");
        // Expected bytes computed by hand from voidctl.ps1 Set-Rgb: rgb #FF0000 #00FF80 30
        //   top = FF*30/100 = 76.5 -> 76 (0x4C, PowerShell [byte] rounds half-to-even); bottom G = 0x4C, B = 0x80*0.3 = 38.4 -> 0x26
        var f = CorsairVoidHeadset.BuildLightingFrames(0x09, Color.FromRgb(0xFF, 0, 0), Color.FromRgb(0, 0xFF, 0x80), 30);
        Console.WriteLine("  open : " + Hex(f[0], 8));
        Console.WriteLine("  write: " + Hex(f[1], 32));
        Check(f[0].Length == 64 && f[1].Length == 64, "frames are 64 bytes");
        Check(Hex(f[0], 8) == "02 09 0D 00 22 00 00 00", "open-endpoint frame = 02 09 0D 00 22");
        Check(Hex(f[1], 30) == "02 09 06 00 14 00 00 00 12 00 4C 00 00 00 4C 26 00 00 00 00 00 00 00 00 00 00 00 00 00 00",
              "colour write frame = 02 09 06 00 [14 00 00 00] 12 00 [4C 00 00 | 00 4C 26] + 14 zero bytes");
        Check(f[1].Skip(30).All(x => x == 0), "rest of write frame is zero");

        var full = CorsairVoidHeadset.BuildLightingFrames(0x08, Colors.White, Colors.Black, 100);
        Console.WriteLine("  cable white/black 100%: " + Hex(full[1], 18));
        Check(Hex(full[1], 18) == "02 08 06 00 14 00 00 00 12 00 FF FF FF 00 00 00 00 00", "cable route uses addr 08, full brightness");

        // GET / SET framing vs HeadsetControl (minus hidapi's leading 0x00 report byte)
        var get = CorsairVoidHeadset.BuildRequest(0x09, CorsairVoidHeadset.GetBody(0x0F));
        Check(Hex(get, 5) == "02 09 02 0F 00", "GET battery = 02 09 02 0F 00");
        var st = CorsairVoidHeadset.BuildRequest(0x09, CorsairVoidHeadset.SetBody(0x47, CorsairVoidHeadset.U16(200)));
        Check(Hex(st, 8) == "02 09 01 47 00 C8 00 00", "SET sidetone 20% = 02 09 01 47 00 C8 00");
        var sl = CorsairVoidHeadset.BuildRequest(0x09, CorsairVoidHeadset.SetBody(0x0E, CorsairVoidHeadset.U32(30L * 60000)));
        Check(Hex(sl, 9) == "02 09 01 0E 00 40 77 1B 00", "SET auto-off 30 min = 02 09 01 0E 00 [1800000 LE]");
    }

    // ------------------------------------------------------------------ Bragi family: table + frames (no I/O)
    static BragiModel M(string name) { return CorsairBragiHeadset.ModelByName(name); }

    static string Frames(BragiModel m, byte target, IEnumerable<byte[]> bodies, int n)
    {
        return string.Join(" | ", bodies.Select(b => Hex(CorsairBragiHeadset.BuildRequest(target, b), n)));
    }

    static void DryRunFamily()
    {
        Console.WriteLine("== Dry-run: Bragi model table ==");
        var table = CorsairBragiHeadset.Table.ToList();
        foreach (var t in table)
            Console.WriteLine("  {0,-26} verified={1,-5} pids={2,-28} ids={3,-20} zones={4}", t.Info.Name, t.Info.VerifiedOnHardware,
                string.Join(",", t.Info.Pids.Select(p => p.ToString("X4"))), string.Join(",", t.HeadsetIds.Select(p => p.ToString("X4"))),
                string.Join("/", t.Zones));
        Check(table.Count(t => t.Info.VerifiedOnHardware) == 1 && M("VOID WIRELESS v2").Info.VerifiedOnHardware, "only VOID WIRELESS v2 is VerifiedOnHardware");
        Check(CorsairBragiHeadset.Models.All(m => m.Vid == 0x1B1C && m.Kind == DeviceKind.Headset && m.Module == "corsair-bragi" && !string.IsNullOrEmpty(m.Source)), "catalog entries: vid 1B1C, headset, module, source");
        var usb = table.SelectMany(t => t.ReceiverPids.Concat(t.CablePids)).ToList();
        Check(usb.Distinct().Count() == usb.Count, "no USB PID belongs to two models");
        var ids = table.SelectMany(t => t.HeadsetIds).ToList();
        Check(ids.Distinct().Count() == ids.Count, "no headset product ID belongs to two models");
        Check(table.All(t => t.Zones.Length == t.ZoneOffsets.Length), "one offset per lighting zone");
        Check(table.All(t => t.Lighting != BragiLighting.AltInterleaved || t.ZoneOffsets.All(o => o + 2 < t.PacketLength)), "alt-lighting zones fit the packet");
        Check(table.All(t => t.Lighting != BragiLighting.Planar || (t.PacketLength == 9 && t.ZoneOffsets.All(o => o >= 0 && o <= 2))), "planar zones fit 9 bytes");
        Check(CorsairBragiHeadset.PidFromPath(@"\\?\hid#vid_1b1c&pid_2a08&mi_04&col01#8&1&0&0000#{4d1e55b2}") == 0x2A08, "PID parsed from a HID path");
        var vc = M("VOID WIRELESS v2").BuildCaps();
        Check(vc.Sidetone && vc.AutoOff && vc.MicState && vc.Lighting && string.Join(",", vc.LightingZones) == "Top,Bottom" && !vc.ChatMix, "VOID v2 caps");
        var sc = M("VIRTUOSO RGB WIRELESS SE").BuildCaps();
        Check(!sc.Sidetone && !sc.MicState && sc.LightingZones.Length == 3, "Virtuoso SE caps: no sidetone, no mic state, 3 zones");

        Console.WriteLine("== Dry-run: sidetone / auto-off / probe frames per model ==");
        // VOID v2 (HeadsetControl corsair_void_v2w.hpp setSidetone: ANC_toggle, sidetone_toggle, sidetone_data; level 0-1000)
        var f = Frames(M("VOID WIRELESS v2"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("VOID WIRELESS v2"), 20), 8);
        Console.WriteLine("  VOID v2 sidetone 20%   : " + f);
        Check(f == "02 09 01 D1 00 00 00 00 | 02 09 01 46 00 00 00 00 | 02 09 01 47 00 C8 00 00", "VOID v2 sidetone 20%: ANC 0, 0x46 = 0 (on), 0x47 = 200");
        f = Frames(M("VOID WIRELESS v2"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("VOID WIRELESS v2"), 0), 6);
        Check(f == "02 09 01 D1 00 01 | 02 09 01 46 00 01", "VOID v2 sidetone off: ANC 1, 0x46 = 1 (off), level untouched");
        // HS80 MAX (OpenLinkHub hs80maxW configureHeadset: no 0xD1)
        f = Frames(M("HS80 MAX WIRELESS"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("HS80 MAX WIRELESS"), 50), 7);
        Console.WriteLine("  HS80 MAX sidetone 50%  : " + f);
        Check(f == "02 09 01 46 00 00 00 | 02 09 01 47 00 F4 01", "HS80 MAX sidetone 50%: no ANC, 0x46 = 0, 0x47 = 500 (F4 01)");
        // Virtuoso MAX (OpenLinkHub virtuosomaxW configureHeadset: ANC 0 then 0x46 0 then 0x47; off: only 0x46 = 1)
        f = Frames(M("VIRTUOSO MAX WIRELESS"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("VIRTUOSO MAX WIRELESS"), 100), 7);
        Console.WriteLine("  Virtuoso MAX 100%      : " + f);
        Check(f == "02 09 01 D1 00 00 00 | 02 09 01 46 00 00 00 | 02 09 01 47 00 E8 03", "Virtuoso MAX sidetone 100%: ANC 0, 0x46 = 0, 0x47 = 1000");
        f = Frames(M("VIRTUOSO MAX WIRELESS"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("VIRTUOSO MAX WIRELESS"), 0), 6);
        Check(f == "02 09 01 46 00 01", "Virtuoso MAX sidetone off: only 0x46 = 1 (ANC mode left alone)");
        // Virtuoso XT (HeadsetControl corsair_virtuoso_xt.hpp: PROP_SIDETONE_ENABLED 0x46 = level == 0 ? 0 : 1, inverted)
        f = Frames(M("VIRTUOSO RGB WIRELESS XT"), 0x09, CorsairBragiHeadset.SidetoneBodies(M("VIRTUOSO RGB WIRELESS XT"), 50), 9);
        Console.WriteLine("  Virtuoso XT 50%        : " + f);
        Check(f == "02 09 01 46 00 01 00 00 00 | 02 09 01 47 00 F4 01 00 00", "Virtuoso XT sidetone 50%: 0x46 = 1 (inverted: on), 0x47 = 500");
        f = Frames(M("VIRTUOSO RGB WIRELESS XT"), 0x08, CorsairBragiHeadset.SidetoneBodies(M("VIRTUOSO RGB WIRELESS XT"), 0), 6);
        Check(f == "02 08 01 46 00 00", "Virtuoso XT (cable 0x08) sidetone off: 0x46 = 0");
        // Auto-off. Receiver: HeadsetControl setInactiveTime (0x0D enable, 0x0E ms). Cable XT: OpenLinkHub virtuosorgbXTWU
        // setSleepTimer also writes cmdSleep[0] = 01 37 00.
        f = Frames(M("VIRTUOSO RGB WIRELESS XT"), 0x08, CorsairBragiHeadset.AutoOffBodies(M("VIRTUOSO RGB WIRELESS XT"), 30, true), 9);
        Console.WriteLine("  Virtuoso XT cable 30min: " + f);
        Check(f == "02 08 01 0D 00 01 00 00 00 | 02 08 01 0E 00 40 77 1B 00 | 02 08 01 37 00 40 77 1B 00", "XT cable auto-off 30 min: 0x0D, 0x0E and 0x37");
        f = Frames(M("VOID WIRELESS v2"), 0x08, CorsairBragiHeadset.AutoOffBodies(M("VOID WIRELESS v2"), 30, true), 9);
        Check(f == "02 08 01 0D 00 01 00 00 00 | 02 08 01 0E 00 40 77 1B 00", "VOID v2 cable auto-off unchanged (no 0x37)");
        f = Frames(M("HS80 MAX WIRELESS"), 0x09, CorsairBragiHeadset.AutoOffBodies(M("HS80 MAX WIRELESS"), 0, false), 7);
        Check(f == "02 09 01 0D 00 00 00", "auto-off never: only 0x0D = 0");
        // Probe / reads (HeadsetControl v2w wakeDevice heartbeat {00 02 09 02 12}; battery {00 02 09 02 0f}; XT mic 0x8E)
        Check(Hex(CorsairBragiHeadset.BuildRequest(0x09, CorsairBragiHeadset.GetBody(0x12)), 5) == "02 09 02 12 00", "probe GET 0x12 = 02 09 02 12 00");
        Check(Hex(CorsairBragiHeadset.BuildRequest(0x09, CorsairBragiHeadset.GetBody(M("VIRTUOSO RGB WIRELESS XT").MicProp)), 5) == "02 09 02 8E 00", "XT mic GET = 02 09 02 8E 00");
        Check(Hex(CorsairBragiHeadset.BuildRequest(0x08, CorsairBragiHeadset.SetBody(0x03, new byte[] { 2 })), 6) == "02 08 01 03 00 02", "receiver software mode = 02 08 01 03 00 02");

        Console.WriteLine("== Dry-run: lighting frames per model ==");
        var red = Color.FromRgb(0xFF, 0, 0); var green = Color.FromRgb(0, 0xFF, 0); var blue = Color.FromRgb(0, 0, 0xFF);
        // HS80 MAX: open 0D 00 22, write 06 00 [len 8] 12 00 [Logo RGB 0..2, Mic RGB 3..5, 2 pad] (hs80maxW colorPacketLength = 8)
        var lf = CorsairBragiHeadset.BuildLightingFrames(M("HS80 MAX WIRELESS"), 0x09, new[] { red, blue }, 100);
        Console.WriteLine("  HS80 MAX open : " + Hex(lf[0], 5) + "   write: " + Hex(lf[1], 20));
        Check(Hex(lf[0], 6) == "02 09 0D 00 22 00", "HS80 MAX open alt-lighting endpoint 0x22");
        Check(Hex(lf[1], 20) == "02 09 06 00 08 00 00 00 12 00 FF 00 00 00 00 FF 00 00 00 00", "HS80 MAX write: len 8, type 12 00, logo red, mic blue");
        // Virtuoso MAX: 20-byte packet, 6 zones interleaved at 0,3,...,15 (virtuosomaxW)
        lf = CorsairBragiHeadset.BuildLightingFrames(M("VIRTUOSO MAX WIRELESS"), 0x09, new[] { red, green, blue, red, green, Colors.White }, 50);
        Console.WriteLine("  Virtuoso MAX  : " + Hex(lf[1], 30));
        Check(Hex(lf[1], 30) == "02 09 06 00 14 00 00 00 12 00 80 00 00 00 80 00 00 00 80 80 00 00 00 80 00 80 80 80 00 00",
              "Virtuoso MAX write: 6 zones at 50% (127.5 -> 128 half-to-even), 2 zero pad bytes");
        // Virtuoso XT / SE / Virtuoso / HS80 RGB W: open 0D 00 01, write 06 00 [len 9] [R0 R1 R2 G0 G1 G2 B0 B1 B2],
        // LED 0 = Logo, 1 = Indicator, 2 = Microphone (virtuosorgbXTW ColorIndex {0,3,6} / {1,4,7} / {2,5,8})
        lf = CorsairBragiHeadset.BuildLightingFrames(M("VIRTUOSO RGB WIRELESS XT"), 0x09, new[] { red, green, blue }, 100);
        Console.WriteLine("  Virtuoso XT open: " + Hex(lf[0], 5) + "   write: " + Hex(lf[1], 17));
        Check(Hex(lf[0], 6) == "02 09 0D 00 01 00", "XT open lighting endpoint 0x01");
        Check(Hex(lf[1], 18) == "02 09 06 00 09 00 00 00 FF 00 00 00 00 FF 00 FF 00 00", "XT write: len 9, no type, planar (logo red, mic green, indicator blue)");
        lf = CorsairBragiHeadset.BuildLightingFrames(M("HS80 RGB WIRELESS"), 0x08, new[] { Colors.White }, 100);
        Check(Hex(lf[1], 18) == "02 08 06 00 09 00 00 00 FF 00 00 FF 00 00 FF 00 00 00", "HS80 RGB W cable: only logo white, missing zones black");
        try { CorsairBragiHeadset.SidetoneBodies(M("VOID WIRELESS v2"), 1); Check(true, "sidetone 1% builds"); } catch { Check(false, "sidetone 1% builds"); }
    }

    // ------------------------------------------------------------------ live device (VOID WIRELESS v2 only)
    static void Live()
    {
        Console.WriteLine("== Live: Corsair Bragi discovery ==");
        var v = CorsairBragiHeadset.VoidV2;
        var voidPids = v.ReceiverPids.Concat(v.CablePids).ToArray();
        // Passive enumeration first: only Corsair headset collections from the model table, no traffic.
        var present = CorsairBragiHeadset.FindBragi(null);
        foreach (var i in present) Console.WriteLine("  present (enumeration only): 1B1C:{0:X4}  {1}", CorsairBragiHeadset.PidFromPath(i.Path), i);
        bool onlyVoid = present.All(i => voidPids.Contains(CorsairBragiHeadset.PidFromPath(i.Path)));
        Console.WriteLine("  IsAnyReceiverPresent = " + CorsairBragiHeadset.IsAnyReceiverPresent);
        // Safety: probe everything only if the attached Corsair headset devices are all VOID v2 (the verified target).
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var res = onlyVoid ? CorsairBragiHeadset.Probe() : CorsairBragiHeadset.Probe(voidPids);
        Console.WriteLine("  Probe({0}) took {1} ms -> {2} headset(s); asleep: [{3}]; unrecognised: [{4}]", onlyVoid ? "all" : "VOID v2 only",
            sw.ElapsedMilliseconds, res.Headsets.Count, string.Join("; ", res.AsleepReceivers), string.Join("; ", res.Unrecognised));
        Check(object.ReferenceEquals(CorsairBragiHeadset.LastProbeStatus, res), "LastProbeStatus = last probe result");
        if (res.Headsets.Count == 0)
        {
            Console.WriteLine(res.HeadsetAsleep
                ? "  HEADSET NOT ANSWERING: receiver is plugged in but the headset is off or asleep. Live write tests skipped."
                : "  NO DEVICE: no Corsair Bragi headset route found. Live tests skipped.");
            return;
        }
        foreach (var h in res.Headsets.Skip(1)) h.Dispose();
        var hs = (CorsairBragiHeadset)res.Headsets[0];
        Console.WriteLine("  Opened {0} via 1B1C:{1:X4} addr 0x{2:X2}, headset reports product ID 0x{3:X4}", hs, hs.UsbPid, hs.Address, hs.ReportedHeadsetId);
        if (hs.Model.Name != "VOID WIRELESS v2")
        {
            Console.WriteLine("  Opened headset is not the verified VOID v2 - live writes skipped (read only).");
            using (hs) Console.WriteLine("  ReadStatus: " + hs.ReadStatus());
            return;
        }
        Check(hs.Model.VerifiedOnHardware && hs.Caps.Sidetone && hs.Caps.AutoOff, "identified as VOID WIRELESS v2 with sidetone + auto-off caps");
        IHeadset ih = hs;
        using (ih)
        {
            sw.Restart();
            var orig = ih.ReadStatus();
            Console.WriteLine("  ReadStatus ({0} ms): {1}", sw.ElapsedMilliseconds, orig);
            Check(orig.BatteryKnown ? (orig.BatteryPercent > 0 && orig.BatteryPercent <= 100) : orig.BatteryPercent == 0, "battery in range, or unknown (never a clamped fake value)");
            Console.WriteLine("  Known: battery={0} charging={1} sidetone={2} autoOff={3} mic={4} mode={5}", orig.BatteryKnown, orig.ChargingKnown, orig.SidetoneKnown, orig.AutoOffKnown, orig.MicKnown, orig.ModeKnown);
            if (!orig.SidetoneKnown || !orig.AutoOffKnown || !orig.ModeKnown)
            {
                Console.WriteLine("  SKIP live writes: an original value could not be read, so it could not be restored safely.");
                return;
            }
            Check(orig.Firmware != "n/a", "firmware read");

            // ---- sidetone: record, set test level, read back, restore
            Console.WriteLine("  Sidetone BEFORE: on={0} level={1}%", orig.SidetoneOn, orig.SidetonePercent);
            int testLevel = orig.SidetonePercent == 20 ? 30 : 20;
            try
            {
                ih.SetSidetone(testLevel);
                var s = ih.ReadStatus();
                Console.WriteLine("  Sidetone AFTER SetSidetone({0}): on={1} level={2}%", testLevel, s.SidetoneOn, s.SidetonePercent);
                Check(s.SidetoneOn && s.SidetonePercent == testLevel, "sidetone reads back on @ " + testLevel + "%");
            }
            catch (Exception e) { Check(false, "SetSidetone: " + e.Message); }
            finally
            {
                try
                {
                    if (orig.SidetonePercent > 0) ih.SetSidetone(orig.SidetonePercent);   // restores the stored level (and turns it on)
                    if (!orig.SidetoneOn) ih.SetSidetone(0);                              // then off again if it was off
                    var r = ih.ReadStatus();
                    Console.WriteLine("  Sidetone RESTORED: on={0} level={1}%", r.SidetoneOn, r.SidetonePercent);
                    Check(r.SidetoneOn == orig.SidetoneOn && (r.SidetonePercent == orig.SidetonePercent || orig.SidetonePercent == 0), "sidetone restored");
                }
                catch (Exception e) { Check(false, "sidetone restore: " + e.Message); }
            }

            // ---- auto-off: record, set test value, read back, restore
            Console.WriteLine("  AutoOff BEFORE: {0} min (stored {1})", orig.AutoOffMinutes, orig.AutoOffStoredMinutes);
            int testMin = orig.AutoOffMinutes == 30 ? 15 : 30;
            try
            {
                ih.SetAutoOff(testMin);
                var s = ih.ReadStatus();
                Console.WriteLine("  AutoOff AFTER SetAutoOff({0}): {1} min", testMin, s.AutoOffMinutes);
                Check(s.AutoOffMinutes == testMin, "auto-off reads back " + testMin + " min");
            }
            catch (Exception e) { Check(false, "SetAutoOff: " + e.Message); }
            finally
            {
                try
                {
                    if (orig.AutoOffStoredMinutes > 0 && orig.AutoOffStoredMinutes <= 90) ih.SetAutoOff(orig.AutoOffStoredMinutes);
                    if (orig.AutoOffMinutes == 0) ih.SetAutoOff(0);
                    var r = ih.ReadStatus();
                    Console.WriteLine("  AutoOff RESTORED: {0} min (stored {1})", r.AutoOffMinutes, r.AutoOffStoredMinutes);
                    Check(r.AutoOffMinutes == orig.AutoOffMinutes && r.AutoOffStoredMinutes == orig.AutoOffStoredMinutes, "auto-off restored");
                }
                catch (Exception e) { Check(false, "auto-off restore: " + e.Message); }
            }

            // ---- mode: the writes above switch to software mode; put it back if it was in hardware mode
            if (!orig.SoftwareMode)
            {
                try { ih.ReleaseLighting(); Console.WriteLine("  Mode restored to hardware (was hardware before the test)"); }
                catch (Exception e) { Check(false, "mode restore: " + e.Message); }
            }
            var fin = ih.ReadStatus();
            Console.WriteLine("  FINAL: " + fin);
            Check(fin.SoftwareMode == orig.SoftwareMode, "mode same as before the test");
            Console.WriteLine("  (Lighting writes NOT sent live - dry-run frames verified above.)");
        }

        // ---- compatibility shim used by the current UI: open + read only
        Console.WriteLine("== Live: CorsairVoidHeadset shim (read only) ==");
        Console.WriteLine("  IsReceiverPresent = " + CorsairVoidHeadset.IsReceiverPresent);
        using (var shim = CorsairVoidHeadset.TryOpen())
        {
            Check(shim != null && shim.Model.Name == "VOID WIRELESS v2", "shim TryOpen() opens the VOID v2");
            if (shim != null) Console.WriteLine("  shim ReadStatus: " + shim.ReadStatus());
        }
    }
}
