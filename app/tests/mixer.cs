// tests\mixer.cs - live harness for Audio\Mixer.cs + Audio\CoreAudio.cs.
// Build: build.ps1 -Test mixer -Src Audio\CoreAudio.cs,Audio\Mixer.cs
// Usage: test-mixer.exe [--read-only] [--leak N] [--endpoint <part of name>]
//
// Safety (the PC is in use): reads everything; writes are limited to ONE endpoint and then ONE session, one at a time:
//   record -> LOWER slightly (never above the original) -> read back -> restore the exact original -> verify the restore.
//   Mute is only toggled when the original is unmuted (mute -> read back -> unmute -> verify); unmuting something muted would
//   make it louder, so that case is skipped. The default-device test re-asserts the CURRENT default for each role (no change)
//   and verifies the defaults are unchanged afterwards. Nothing plays sound.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;

namespace Perifericious
{
    static class MixerTest
    {
        static int failures;
        static void Fail(string m) { failures++; Console.WriteLine("FAIL: " + m); }
        static void Ok(string m) { Console.WriteLine("ok   " + m); }

        static readonly object evGate = new object();
        static readonly List<MixerChangedEventArgs> events = new List<MixerChangedEventArgs>();

        static int Main(string[] args)
        {
            bool readOnly = args.Contains("--read-only");
            int leakN = 1000;
            string want = "VOID";
            bool wantGiven = false;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--leak") leakN = int.Parse(args[i + 1]);
                if (args[i] == "--endpoint") { want = args[i + 1]; wantGiven = true; }
            }

            var sw = Stopwatch.StartNew();
            var mixer = new Mixer();
            long tNew = sw.ElapsedMilliseconds;
            mixer.Changed += (s, e) => { lock (evGate) { events.Add(e); Monitor.PulseAll(evGate); } };
            var outs = mixer.GetEndpoints();
            long tList = sw.ElapsedMilliseconds;
            Console.WriteLine("new Mixer(): {0} ms, first GetEndpoints(): {1} ms", tNew, tList - tNew);

            // ---- endpoints
            Console.WriteLine("\nOUTPUT ENDPOINTS ({0})", outs.Count);
            foreach (var e in outs) Console.WriteLine("  {0}\n      desc='{1}' device='{2}' scalar={3:0.0000} icon={4}", e, e.Description, e.DeviceName, e.VolumeScalar, e.IconPath);
            if (outs.Count == 0) Fail("no active output endpoint");
            if (outs.Count(e => e.IsDefault) > 1) Fail("more than one default output");
            foreach (var e in outs) if (e.Volume < 0 || e.Volume > 100 || string.IsNullOrEmpty(e.Name) || string.IsNullOrEmpty(e.Id)) Fail("bad endpoint " + e.Id);
            var ins = mixer.GetEndpoints(EDataFlow.eCapture);
            Console.WriteLine("INPUT ENDPOINTS ({0})", ins.Count);
            foreach (var e in ins) Console.WriteLine("  {0}  device='{1}'", e, e.DeviceName);

            string defId = mixer.GetDefaultEndpointId(EDataFlow.eRender, ERole.eMultimedia);
            var byId = outs.FirstOrDefault(e => e.Id == defId);
            if (defId != null && (byId == null || !byId.IsDefault)) Fail("default id not flagged in list");

            // ---- sessions
            var timing = new List<long>();
            foreach (var e in outs)
            {
                var t0 = sw.ElapsedTicks;
                var apps = mixer.GetSessions(e.Id);
                timing.Add((sw.ElapsedTicks - t0) * 1000 / Stopwatch.Frequency);
                Console.WriteLine("\nSESSIONS on {0} ({1} app(s))", e.Name, apps.Count);
                foreach (var a in apps)
                {
                    Console.WriteLine("  {0}\n      key={1} pids={2} icon={3}", a, a.Key, string.Join(",", a.ProcessIds), a.IconPath);
                    if (a.Volume < 0 || a.Volume > 100 || string.IsNullOrEmpty(a.DisplayName) || string.IsNullOrEmpty(a.Key)) Fail("bad session " + a.Key);
                }
                if (apps.Count(a => a.IsSystemSounds) > 1) Fail("system sounds not grouped");
                if (apps.Select(a => a.Key).Distinct().Count() != apps.Count) Fail("duplicate group keys");
            }
            Console.WriteLine("\nGetSessions first-call ms per endpoint: " + string.Join(", ", timing));

            // ---- peaks (what the UI does at 20 Hz)
            var peaks = new MixerPeaks();
            mixer.ReadPeaks(peaks);
            var ps = Stopwatch.StartNew();
            float maxEp = 0, maxApp = 0;
            const int polls = 40;
            for (int i = 0; i < polls; i++)
            {
                mixer.ReadPeaks(peaks);
                foreach (var v in peaks.Endpoints.Values) { maxEp = Math.Max(maxEp, v); if (v < 0 || v > 1.0001f) Fail("peak out of range"); }
                foreach (var d in peaks.Sessions.Values) foreach (var v in d.Values) maxApp = Math.Max(maxApp, v);
                Thread.Sleep(50);
            }
            double perPoll = (ps.Elapsed.TotalMilliseconds - polls * 50.0) / polls;
            var pt = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++) mixer.ReadPeaks(peaks);
            Console.WriteLine("ReadPeaks: {0} endpoint(s), {1} watched endpoint(s); max endpoint peak {2:0.000}, max app peak {3:0.000}; tight loop {4:0.000} ms/call (20 Hz loop: {5:0.00} ms over the 50 ms sleep, mostly timer granularity)",
                peaks.Endpoints.Count, peaks.Sessions.Count, maxEp, maxApp, pt.Elapsed.TotalMilliseconds / 1000, perPoll);

            if (!readOnly)
            {
                var target = outs.FirstOrDefault(e => (e.DeviceName ?? "").IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0 || e.Name.IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0)
                             ?? (wantGiven ? null : outs.FirstOrDefault(e => e.IsDefault));
                // an explicit --endpoint never falls back to the default device: writing somewhere else than asked is unsafe
                if (target == null && wantGiven) Fail("no endpoint matching '" + want + "': write tests skipped");
                else if (target == null) Fail("no endpoint for the write test");
                else
                {
                    EndpointWriteTest(mixer, target.Id);
                    SessionWriteTest(mixer, target.Id);
                }
                DefaultNoOpTest(mixer);
            }

            // ---- error path
            try { mixer.SetEndpointVolume("{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}", 0); Fail("bogus endpoint accepted"); }
            catch (DeviceException e) { Ok("bogus endpoint -> DeviceException: " + e.Message); }

            lock (evGate) Console.WriteLine("\nEvents seen: " + events.Count + (events.Count > 0 ? " (" + string.Join("; ", events.Take(12).Select(e => e.ToString())) + ")" : ""));
            mixer.Dispose();
            mixer.Dispose();
            try { mixer.GetEndpoints(); Fail("call after Dispose did not throw"); } catch (DeviceException) { Ok("call after Dispose -> DeviceException"); }

            LeakTest(leakN);

            Console.WriteLine(failures == 0 ? "\nALL OK" : "\n" + failures + " FAILURE(S)");
            return failures == 0 ? 0 : 1;
        }

        static MixerChangedEventArgs WaitEvent(Func<MixerChangedEventArgs, bool> match, int ms)
        {
            var end = Environment.TickCount + ms;
            lock (evGate)
            {
                while (true)
                {
                    var hit = events.LastOrDefault(match);
                    if (hit != null) return hit;
                    int left = end - Environment.TickCount;
                    if (left <= 0) return null;
                    Monitor.Wait(evGate, left);
                }
            }
        }

        static void ClearEvents() { lock (evGate) events.Clear(); }

        static float Lowered(float orig) { return Math.Max(0f, orig - 0.02f); }

        static void EndpointWriteTest(Mixer mixer, string id)
        {
            var before = mixer.GetEndpoint(id);
            Console.WriteLine("\nENDPOINT WRITE TEST on '{0}': before volume={1:0.0000} muted={2}", before.Name, before.VolumeScalar, before.Muted);
            float orig = before.VolumeScalar;
            if (orig <= 0f) Console.WriteLine("  volume is 0: cannot lower; volume step skipped");
            else
            {
                float low = Lowered(orig);
                ClearEvents();
                mixer.SetEndpointVolumeScalar(id, low);
                var mid = mixer.GetEndpoint(id).VolumeScalar;
                var ev = WaitEvent(e => e.Kind == MixerChange.EndpointVolume && e.EndpointId == id, 1500);
                mixer.SetEndpointVolumeScalar(id, orig);
                var after = mixer.GetEndpoint(id).VolumeScalar;
                Console.WriteLine("  volume: before={0:0.0000} lowered-to={1:0.0000} read-back={2:0.0000} restored={3:0.0000}", orig, low, mid, after);
                if (Math.Abs(mid - low) > 0.002f) Fail("endpoint volume read-back");
                if (Math.Abs(after - orig) > 0.0005f) Fail("endpoint volume restore"); else Ok("endpoint volume restored exactly");
                if (mid > orig + 0.0001f) Fail("endpoint volume went above the original");
                if (ev == null) Fail("no EndpointVolume event"); else Ok("event: " + ev);
            }
            if (before.Muted) Console.WriteLine("  endpoint is muted: unmuting would make it louder; mute toggle skipped");
            else
            {
                mixer.SetEndpointMute(id, true);
                bool mid = mixer.GetEndpoint(id).Muted;
                mixer.SetEndpointMute(id, false);
                bool after = mixer.GetEndpoint(id).Muted;
                Console.WriteLine("  mute: before={0} set=True read-back={1} restored={2}", before.Muted, mid, after);
                if (!mid) Fail("endpoint mute read-back");
                if (after) Fail("endpoint mute restore"); else Ok("endpoint mute restored");
            }
            var final = mixer.GetEndpoint(id);
            Console.WriteLine("  final: volume={0:0.0000} muted={1}", final.VolumeScalar, final.Muted);
        }

        static void SessionWriteTest(Mixer mixer, string id)
        {
            var apps = mixer.GetSessions(id);
            // Only single-session groups: a group write sets every member, so a multi-session group could not be restored member by member.
            var single = apps.Where(x => x.SessionCount == 1).ToList();
            var a = single.FirstOrDefault(x => !x.IsSystemSounds && x.IsActive) ?? single.FirstOrDefault(x => !x.IsSystemSounds) ?? single.FirstOrDefault();
            if (a == null) { Console.WriteLine("\nSESSION WRITE TEST: no session on this endpoint; skipped"); return; }
            Console.WriteLine("\nSESSION WRITE TEST on '{0}' ({1}, {2} session(s)): before volume={3:0.0000} muted={4}", a.DisplayName, a.Key, a.SessionCount, a.VolumeScalar, a.Muted);
            Func<AudioSessionInfo> read = () => mixer.GetSessions(id).FirstOrDefault(x => x.Key == a.Key);
            float orig = a.VolumeScalar;
            if (orig <= 0f) Console.WriteLine("  volume is 0: cannot lower; volume step skipped");
            else
            {
                float low = Lowered(orig);
                ClearEvents();
                mixer.SetSessionVolumeScalar(id, a.Key, low);
                var r = read();
                float mid = r == null ? -1 : r.VolumeScalar;
                var ev = WaitEvent(e => e.Kind == MixerChange.SessionVolume && e.SessionKey == a.Key, 1500);
                mixer.SetSessionVolumeScalar(id, a.Key, orig);
                r = read();
                float after = r == null ? -1 : r.VolumeScalar;
                Console.WriteLine("  volume: before={0:0.0000} lowered-to={1:0.0000} read-back={2:0.0000} restored={3:0.0000}", orig, low, mid, after);
                if (Math.Abs(mid - low) > 0.002f) Fail("session volume read-back");
                if (Math.Abs(after - orig) > 0.0005f) Fail("session volume restore"); else Ok("session volume restored exactly");
                if (ev == null) Fail("no SessionVolume event"); else Ok("event: " + ev);
            }
            if (a.Muted) Console.WriteLine("  session is muted: unmute would be louder; mute toggle skipped");
            else
            {
                mixer.SetSessionMute(id, a.Key, true);
                var r = read(); bool mid = r != null && r.Muted;
                mixer.SetSessionMute(id, a.Key, false);
                r = read(); bool after = r == null || r.Muted;
                Console.WriteLine("  mute: before={0} set=True read-back={1} restored={2}", a.Muted, mid, after);
                if (!mid) Fail("session mute read-back");
                if (after) Fail("session mute restore"); else Ok("session mute restored");
            }
        }

        static void DefaultNoOpTest(Mixer mixer)
        {
            var roles = new[] { ERole.eConsole, ERole.eMultimedia, ERole.eCommunications };
            var before = roles.Select(r => mixer.GetDefaultEndpointId(EDataFlow.eRender, r)).ToArray();
            Console.WriteLine("\nDEFAULT DEVICE (IPolicyConfig) no-op test: re-assert the current default for each role");
            for (int i = 0; i < roles.Length; i++)
            {
                if (before[i] == null) { Console.WriteLine("  {0}: no default; skipped", roles[i]); continue; }
                try { mixer.SetDefaultEndpoint(before[i], roles[i]); Ok(roles[i] + ": SetDefaultEndpoint(current) accepted"); }
                catch (DeviceException e) { Fail(roles[i] + ": " + e.Message); }
            }
            var after = roles.Select(r => mixer.GetDefaultEndpointId(EDataFlow.eRender, r)).ToArray();
            for (int i = 0; i < roles.Length; i++)
            {
                Console.WriteLine("  {0}: before={1} after={2}", roles[i], Short(before[i]), Short(after[i]));
                if (before[i] != after[i]) Fail("default changed for " + roles[i]);
            }
        }

        static string Short(string id) { return id == null ? "null" : (id.Length > 20 ? "..." + id.Substring(id.Length - 14) : id); }

        static void LeakTest(int n)
        {
            if (n <= 0) return;
            Console.WriteLine("\nLEAK TEST: {0} x (new Mixer, GetEndpoints, GetSessions(each), ReadPeaks, Dispose)", n);
            var peaks = new MixerPeaks();
            Action once = () =>
            {
                using (var m = new Mixer())
                {
                    foreach (var e in m.GetEndpoints()) m.GetSessions(e.Id);
                    m.ReadPeaks(peaks);
                }
            };
            for (int i = 0; i < 20; i++) once();
            var b = Snap();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < n; i++) once();
            var t = sw.ElapsedMilliseconds;
            var a = Snap();
            Console.WriteLine("  {0:0.00} ms per open/close", (double)t / n);
            Console.WriteLine("  before: handles={0} threads={1} workingSet={2:0.0} MB private={3:0.0} MB", b[0], b[1], b[2] / 1048576.0, b[3] / 1048576.0);
            Console.WriteLine("  after : handles={0} threads={1} workingSet={2:0.0} MB private={3:0.0} MB", a[0], a[1], a[2] / 1048576.0, a[3] / 1048576.0);
            if (a[0] - b[0] > 50) Fail("handle growth " + (a[0] - b[0]));
            if (a[1] - b[1] > 3) Fail("thread growth " + (a[1] - b[1]));
            if (a[3] - b[3] > 8L * 1048576) Fail("private bytes growth " + (a[3] - b[3]) / 1048576 + " MB");

            // Same mixer, sessions opened and closed repeatedly.
            using (var m = new Mixer())
            {
                var ids = m.GetEndpoints().Select(e => e.Id).ToList();
                for (int i = 0; i < 20; i++) foreach (var id in ids) { m.GetSessions(id); m.StopSessions(id); }
                var b2 = Snap();
                for (int i = 0; i < n; i++) foreach (var id in ids) { m.GetSessions(id); m.ReadPeaks(peaks); m.StopSessions(id); }
                var a2 = Snap();
                Console.WriteLine("  sessions open/close x{0}: handles {1} -> {2}, private {3:0.0} -> {4:0.0} MB", n, b2[0], a2[0], b2[3] / 1048576.0, a2[3] / 1048576.0);
                if (a2[0] - b2[0] > 50) Fail("handle growth (sessions) " + (a2[0] - b2[0]));
                if (a2[3] - b2[3] > 8L * 1048576) Fail("private bytes growth (sessions)");
            }
        }

        static long[] Snap()
        {
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            using (var p = Process.GetCurrentProcess())
            {
                p.Refresh();
                return new long[] { p.HandleCount, p.Threads.Count, p.WorkingSet64, p.PrivateMemorySize64 };
            }
        }
    }
}
