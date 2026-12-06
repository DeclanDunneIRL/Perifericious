// VendorApps.cs - "is the vendor's own app running?" for the device page notice (C# 5, ASCII only).
// iCUE, G HUB and friends write the same settings Perifericious does, so they can quietly put a change back. A device page
// asks Check(vendor, ...) when it shows a read; the answer is the app's name or null. Rules:
//   - Only process NAMES are looked up (Process.GetProcessesByName, one call per name, off the UI thread, every Process
//     object disposed). Nothing else about the process is read, and the process is never touched, closed or killed.
//   - One scan per vendor at most every 5 s (cached); the UI thread never waits for a scan.
//   - Demo devices never look at real processes. Fake (--fake-vendor-app <name>, testing) makes an app count as running,
//     for screenshots without the real app; it matches a process name or an app name from the table below.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Perifericious
{
    static class VendorApps
    {
        /// <summary>One vendor app. Process = the process name without ".exe" (what GetProcessesByName wants).</summary>
        sealed class Known
        {
            public readonly string Vendor, Process, Name; public readonly bool Tray;
            public Known(string vendor, string process, string name, bool tray) { Vendor = vendor; Process = process; Name = name; Tray = tray; }
        }

        // Vendor = SupportedModel.Vendor. Tray = the app keeps running in the notification area after its window closes.
        // Only apps that write device settings are listed; background updaters and services that only install updates are not.
        static readonly Known[] Table =
        {
            // Corsair: iCUE 4 / 5 (iCUE.exe). It also switches Bragi headsets to its own software mode.
            new Known("Corsair", "iCUE", "iCUE", true),
            // Logitech: G HUB (UI, the agent that applies profiles, the tray icon) and the older Logitech Gaming Software.
            new Known("Logitech", "lghub", "G HUB", true),
            new Known("Logitech", "lghub_agent", "G HUB", true),
            new Known("Logitech", "lghub_system_tray", "G HUB", true),
            new Known("Logitech", "LCore", "Logitech Gaming Software", true),
            // SteelSeries: GG (SteelSeriesGG.exe) runs its Engine as SteelSeriesEngine.exe; Engine 3 was SteelSeriesEngine3.exe.
            new Known("SteelSeries", "SteelSeriesGG", "SteelSeries GG", true),
            new Known("SteelSeries", "SteelSeriesEngine", "SteelSeries GG", true),
            new Known("SteelSeries", "SteelSeriesEngine3", "SteelSeries Engine", true),
            // HyperX: NGENUITY (Microsoft Store app). Both names have been seen for its process; not checked on this PC.
            new Known("HyperX", "NGenuity2", "HyperX NGENUITY", false),
            new Known("HyperX", "HyperX NGENUITY", "HyperX NGENUITY", false),
            // Lenovo keyboards: Lenovo Vantage (older Store app and newer desktop app) and Legion Zone. The always-on
            // LenovoVantageService is left out: it runs whether or not the app is open.
            new Known("Lenovo", "LenovoVantage", "Lenovo Vantage", false),
            new Known("Lenovo", "Lenovo.Vantage", "Lenovo Vantage", false),
            new Known("Lenovo", "LegionZone", "Legion Zone", true),
            // ROCCAT: Swarm.
            new Known("ROCCAT", "ROCCAT_Swarm", "ROCCAT Swarm", true),
        };

        /// <summary>Testing (--fake-vendor-app): names that count as running (process or app name, any case).</summary>
        public static readonly List<string> Fake = new List<string>();

        const double CacheSeconds = 5;

        sealed class Entry { public DateTime At = DateTime.MinValue; public Known Found; public bool Busy; public List<Action<Known>> Waiting = new List<Action<Known>>(); }
        static readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);

        /// <summary>True when the table lists an app for this vendor (no scan needed otherwise).</summary>
        public static bool Knows(string vendor)
        {
            if (string.IsNullOrEmpty(vendor)) return false;
            foreach (var a in Table) if (string.Equals(a.Vendor, vendor, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>UI thread. Calls done(app name, how to quit it) on the UI thread with the vendor app that is running, or
        /// (null, null). From the cache when it is fresh, otherwise after a background scan. demo = never look at real processes.</summary>
        public static void Check(string vendor, bool demo, Action<string, string> done)
        {
            if (!Knows(vendor)) { done(null, null); return; }
            string key = vendor + (demo ? "|demo" : "");
            Entry e;
            if (!cache.TryGetValue(key, out e)) { e = new Entry(); cache[key] = e; }
            Action<Known> cb = a => done(a != null ? a.Name : null, a == null ? null : a.Tray ? "Quit it from the tray" : "Close it");
            if ((DateTime.UtcNow - e.At).TotalSeconds < CacheSeconds) { cb(e.Found); return; }
            e.Waiting.Add(cb);
            if (e.Busy) return;
            e.Busy = true;
            var fake = Fake.ToArray();
            Task.Run(() => Scan(vendor, demo, fake)).ContinueWith(t =>
            {
                e.Busy = false; e.At = DateTime.UtcNow;
                e.Found = t.IsFaulted ? null : t.Result;
                var w = e.Waiting.ToArray(); e.Waiting.Clear();
                foreach (var x in w) { try { x(e.Found); } catch { } }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>Worker thread: the first listed app of this vendor that is running (fakes first), or null.</summary>
        static Known Scan(string vendor, bool demo, string[] fake)
        {
            foreach (var a in Table)
            {
                if (!string.Equals(a.Vendor, vendor, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in fake)
                    if (string.Equals(f, a.Process, StringComparison.OrdinalIgnoreCase) || string.Equals(f, a.Name, StringComparison.OrdinalIgnoreCase)) return a;
            }
            if (demo) return null;
            foreach (var a in Table)
            {
                if (!string.Equals(a.Vendor, vendor, StringComparison.OrdinalIgnoreCase)) continue;
                Process[] ps = null;
                try
                {
                    ps = Process.GetProcessesByName(a.Process);
                    if (ps.Length > 0) return a;
                }
                catch { }
                finally { if (ps != null) foreach (var p in ps) p.Dispose(); }
            }
            return null;
        }
    }
}
