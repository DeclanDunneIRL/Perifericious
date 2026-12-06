using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Perifericious;

// "Hear mic through Windows" (src\Audio\MicMonitor.cs, Windows "Listen to this device").
//   build.ps1 -Test micmonitor -Src Audio\MicMonitor.cs
//   test-micmonitor.exe                 read-only: endpoints, pairs, listen state, mic level, boost parts
//   test-micmonitor.exe --live <name>   records everything, enables listen BRIEFLY on that headset at a mic level no
//                                       higher than the original (default: min(original, 10 %)), routed only to the same
//                                       headset's output, reads back, disables, restores every value, verifies.
//   test-micmonitor.exe --write-test    no headset needed: on the built-in PC microphone (listen stays OFF the whole
//                                       time) proves the writes work without admin: listen off (no-op), listen target
//                                       (changed + restored), mic level (lowered + restored), boost (lowered + restored);
//                                       and that Enable() refuses a PC speaker target before writing anything.
//   options: --level <percent>  (lower only)   --hold <ms> (default 1500, max 5000)
static class MicMonitorTest
{
    static int fails;

    static int Main(string[] args)
    {
        string live = null; double level = 10; int hold = 1500; bool writeTest = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--live" && i + 1 < args.Length) live = args[++i];
            else if (args[i] == "--level" && i + 1 < args.Length) level = double.Parse(args[++i], System.Globalization.CultureInfo.InvariantCulture);
            else if (args[i] == "--write-test") writeTest = true;
            else if (args[i] == "--hold" && i + 1 < args.Length) hold = Math.Min(5000, int.Parse(args[++i]));
        }
        ListAll();
        if (writeTest) WriteTest();
        if (live != null) Live(live, level, hold);
        Console.WriteLine(fails == 0 ? "PASS" : "FAIL (" + fails + ")");
        return fails == 0 ? 0 : 1;
    }

    static void Ok(bool cond, string what) { Console.WriteLine((cond ? "  ok   " : "  FAIL ") + what); if (!cond) fails++; }

    static void ListAll()
    {
        var en = MicMonitor.CreateEnumerator();
        try
        {
            foreach (var flow in new[] { MicMonitor.EDataFlow.Capture, MicMonitor.EDataFlow.Render })
                foreach (var x in MicMonitor.List(en, flow))
                {
                    Console.WriteLine("{0,-7} ff={1,2} {2} | {3} | {4}", flow, x.FormFactor, x.Container, x.Name, x.Adapter);
                    if (flow != MicMonitor.EDataFlow.Capture) continue;
                    var m = MicMonitor.For(new HeadsetEndpoints { CaptureId = x.Id, CaptureName = x.Name, RenderId = "" });
                    Console.WriteLine("        state   : " + m.ReadState());
                    Console.WriteLine("        snapshot: " + m.Capture());
                    ListParts(x.Id);
                    Console.WriteLine("        open property store read-write (no write): " + OpenRw(x.Id));
                }
        }
        finally { MicMonitor.Rel(en); }
        var all = MicMonitor.FindHeadsets(true);
        Console.WriteLine("Headset pairs incl. not connected ({0}), Listen setting Windows has stored:", all.Count);
        foreach (var p in all)
        {
            try { Console.WriteLine("  " + p.DeviceName + " -> " + p.RenderName + " (ff " + p.RenderFormFactor + "): " + MicMonitor.For(p).ReadState()); }
            catch (Exception ex) { Console.WriteLine("  " + p.DeviceName + ": " + ex.Message); }
        }
        var sw = Stopwatch.StartNew();
        var pairs = MicMonitor.FindHeadsets();
        Console.WriteLine("Headset pairs ({0}, {1} ms):", pairs.Count, sw.ElapsedMilliseconds);
        foreach (var p in pairs)
        {
            Console.WriteLine("  " + p.DeviceName + "  container " + p.ContainerId + "  renderFF " + p.RenderFormFactor);
            Console.WriteLine("    mic : " + p.CaptureName + "  " + p.CaptureId);
            Console.WriteLine("    out : " + p.RenderName + "  " + p.RenderId);
            var m = MicMonitor.For(p);
            try
            {
                sw.Restart();
                var s = m.ReadState();
                Console.WriteLine("    available=" + m.IsAvailable + "  state (" + sw.ElapsedMilliseconds + " ms): " + s);
                Console.WriteLine("    snapshot: " + m.Capture());
                ListParts(p.CaptureId);
                Console.WriteLine("    open property store read-write (no write): " + OpenRw(p.CaptureId));
            }
            catch (Exception e) { Console.WriteLine("    error: " + e.GetType().Name + ": " + e.Message); }
        }
    }

    static void ListParts(string captureId)
    {
        var en = MicMonitor.CreateEnumerator();
        MicMonitor.IMMDevice d = null;
        try
        {
            en.GetDevice(captureId, out d);
            var parts = MicMonitor.ListLevelParts(d);
            Console.WriteLine("    volume-level parts on the capture path: " + parts.Count);
            foreach (var kv in parts)
            {
                float mn, mx, st, v; kv.Value.GetLevelRange(0, out mn, out mx, out st); kv.Value.GetLevel(0, out v);
                Console.WriteLine("      \"" + kv.Key + "\" " + v + " dB (" + mn + ".." + mx + " step " + st + ")");
                MicMonitor.Rel(kv.Value);
            }
        }
        finally { MicMonitor.Rel(d); MicMonitor.Rel(en); }
    }

    static string OpenRw(string id)
    {
        var en = MicMonitor.CreateEnumerator();
        MicMonitor.IMMDevice d = null;
        try
        {
            en.GetDevice(id, out d);
            MicMonitor.IPropertyStore ps;
            int hr = d.OpenPropertyStore(2 /* STGM_READWRITE */, out ps);
            MicMonitor.Rel(ps);
            return "0x" + hr.ToString("X8") + (hr == unchecked((int)0x80070005) ? " (access denied: needs admin)" : "");
        }
        finally { MicMonitor.Rel(d); MicMonitor.Rel(en); }
    }

    static void Live(string hint, double level, int hold)
    {
        Console.WriteLine();
        Console.WriteLine("LIVE test on \"" + hint + "\"");
        var m = MicMonitor.Find(hint);
        if (m == null) { Ok(false, "headset found"); return; }
        var e = m.Endpoints;
        Ok(e.ContainerId != new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF") && (e.RenderFormFactor == 3 || e.RenderFormFactor == 5 || e.RenderFormFactor == 6 || e.RenderFormFactor == 10),
            "target is a headset output in the same container (" + e.RenderName + ", form factor " + e.RenderFormFactor + ")");
        Ok(m.IsAvailable, "both endpoints active");

        var before = m.Capture();
        var stBefore = m.ReadState();
        Console.WriteLine("  BEFORE   : " + before);
        Console.WriteLine("             " + stBefore);
        Console.WriteLine("  out vol  : " + RenderVolume(e.RenderId) + " (not changed by this test)");
        double lowPct = Math.Min(level, stBefore.MicLevel.Percent);   // never above the original level
        try
        {
            var sw = Stopwatch.StartNew();
            m.Enable(lowPct, double.NaN);    // boost untouched (never raised)
            long enableMs = sw.ElapsedMilliseconds;
            var on = m.ReadState();
            Console.WriteLine("  ENABLED  (" + enableMs + " ms): " + on);
            Ok(on.Listening, "listen on");
            Ok(on.TargetIsHeadset, "listen target = headset output");
            Ok(on.MicLevel.Percent <= stBefore.MicLevel.Percent + 0.01, "mic level not above original (" + on.MicLevel.Percent + " <= " + stBefore.MicLevel.Percent + ")");
            Ok(Math.Abs(on.MicLevel.Percent - lowPct) < 1, "mic level read back " + on.MicLevel.Percent + " ~ " + lowPct);
            Thread.Sleep(Math.Max(0, hold));
            sw.Restart();
            m.Disable();
            var off = m.ReadState();
            Console.WriteLine("  DISABLED (" + sw.ElapsedMilliseconds + " ms): " + off);
            Ok(!off.Listening, "listen off");
        }
        catch (Exception ex) { Ok(false, "enable/disable: " + ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            try { m.Restore(before); } catch (Exception ex) { Ok(false, "restore: " + ex.Message); }
        }
        var after = m.Capture();
        Console.WriteLine("  RESTORED : " + after);
        Console.WriteLine("             " + m.ReadState());
        Ok(after.ToString() == before.ToString(), "every value restored exactly");
        Console.WriteLine("  out vol  : " + RenderVolume(e.RenderId));
    }

    static string RenderVolume(string id)
    {
        var en = MicMonitor.CreateEnumerator();
        MicMonitor.IMMDevice d = null; object o = null;
        try
        {
            en.GetDevice(id, out d);
            var iid = typeof(MicMonitor.IAudioEndpointVolume).GUID;
            d.Activate(ref iid, 23, IntPtr.Zero, out o);
            var v = (MicMonitor.IAudioEndpointVolume)o; float sc; bool mu;
            v.GetMasterVolumeLevelScalar(out sc); v.GetMute(out mu);
            return Math.Round(sc * 100, 1) + " %" + (mu ? " muted" : "");
        }
        finally { MicMonitor.Rel(o); MicMonitor.Rel(d); MicMonitor.Rel(en); }
    }

    static void WriteTest()
    {
        Console.WriteLine();
        Console.WriteLine("WRITE test on the built-in PC microphone (listen stays off)");
        var en = MicMonitor.CreateEnumerator();
        MicMonitor.Ep cap, spk;
        try
        {
            var pcGuid = new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF");
            cap = MicMonitor.List(en, MicMonitor.EDataFlow.Capture).FirstOrDefault(x => x.Container == pcGuid);
            spk = MicMonitor.List(en, MicMonitor.EDataFlow.Render).FirstOrDefault(x => x.Container == pcGuid);
        }
        finally { MicMonitor.Rel(en); }
        if (cap == null) { Console.WriteLine("  no built-in microphone; skipped"); return; }
        var m = MicMonitor.For(new HeadsetEndpoints { CaptureId = cap.Id, CaptureName = cap.Name, RenderId = spk == null ? "" : spk.Id, RenderName = spk == null ? "" : spk.Name });
        var before = m.Capture();
        var st0 = m.ReadState();
        Console.WriteLine("  BEFORE   : " + before);
        Console.WriteLine("             " + st0);
        if (st0.Listening) { Console.WriteLine("  listen is ON on this microphone (user setting): not touching it"); return; }

        // 1) guard: Enable() towards the laptop speakers must refuse before writing anything
        try { m.Enable(); Ok(false, "Enable() to PC speakers refused"); m.Disable(); }
        catch (DeviceException ex) { Ok(true, "Enable() to PC speakers refused: \"" + ex.Message + "\""); }
        Ok(m.Capture().ToString() == before.ToString(), "nothing written by the refused Enable()");

        try
        {
            // 2) listen off -> off (no-op write through IPolicyConfig: permission check)
            var sw = Stopwatch.StartNew();
            m.Disable();
            Ok(!m.ReadState().Listening, "listen off written without admin (" + sw.ElapsedMilliseconds + " ms)");

            // 3) listen target changed (listen stays off, so nothing is routed) and read back
            string probe = before.ToString().Contains("target=\"\"") ? null : "";
            m.WriteListenTargetOnly(probe);
            var mid = m.Capture();
            Console.WriteLine("  TARGET   : " + mid);
            Ok(probe == null ? !mid.ToString().Contains("target=\"") : mid.ToString().Contains("target=\"\""), "listen target write read back");
            Ok(!m.ReadState().Listening, "listen still off");

            // 4) mic level lowered (never raised) and read back
            var lv = m.ReadMicLevel();
            double low = Math.Max(0, lv.Percent - 5);
            m.SetMicLevelPercent(low);
            var lv2 = m.ReadMicLevel();
            Console.WriteLine("  MIC LEVEL: " + lv + "  ->  " + lv2);
            Ok(Math.Abs(lv2.Percent - low) < 1, "mic level read back " + lv2.Percent + " ~ " + low);

            // 5) boost lowered to its minimum (when there is one) and read back
            var b = m.ReadBoost();
            if (b == null) Console.WriteLine("  BOOST    : none on this microphone");
            else if (b.Db <= b.MinDb) Console.WriteLine("  BOOST    : already at minimum " + b);
            else
            {
                m.SetBoostDb(b.MinDb);
                var b2 = m.ReadBoost();
                Console.WriteLine("  BOOST    : " + b + "  ->  " + b2);
                Ok(Math.Abs(b2.Db - b.MinDb) < 0.01, "boost read back");
            }
        }
        catch (Exception ex) { Ok(false, "write test: " + ex.GetType().Name + ": " + ex.Message); }
        finally
        {
            try { m.Restore(before); } catch (Exception ex) { Ok(false, "restore: " + ex.Message); }
        }
        var after = m.Capture();
        Console.WriteLine("  RESTORED : " + after);
        Console.WriteLine("             " + m.ReadState());
        Ok(after.ToString() == before.ToString(), "every value restored exactly");
    }
}