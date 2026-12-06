// tests\bluetooth.cs - live, read-only harness for BluetoothPeripherals (src\Bluetooth.cs).
// Sends nothing to any device: only reads the Windows PnP property store. Addresses are printed redacted.
// Build: build.ps1 -Test bluetooth -Src Bluetooth.cs,Devices.cs,DeviceException.cs
// Usage: test-bluetooth.exe [--verbose]
using System;
using System.Diagnostics;
using System.Linq;

namespace Perifericious
{
    static class BluetoothTest
    {
        static int failures;
        static void Fail(string m) { failures++; Console.WriteLine("FAIL: " + m); }

        static int Main(string[] args)
        {
            bool verbose = args.Contains("--verbose");

            // Models catalog sanity.
            var models = BluetoothPeripherals.Models.ToList();
            if (models.Count != 1 || models[0].Module != "bluetooth" || models[0].Pids == null) Fail("Models entry malformed");
            else Console.WriteLine("Model: " + models[0] + " | " + models[0].Capabilities + " | verified=" + models[0].VerifiedOnHardware);

            // Redaction.
            if (BluetoothPeripherals.Redact("00:11:22:33:72:BA") != "xx:xx:xx:xx:72:BA") Fail("Redact");

            // Warm-up + timed runs.
            BluetoothPeripherals.Enumerate();
            long best = long.MaxValue, worst = 0;
            System.Collections.Generic.List<BtPeripheral> list = null;
            for (int i = 0; i < 5; i++)
            {
                var sw = Stopwatch.StartNew();
                list = BluetoothPeripherals.Enumerate();
                sw.Stop();
                best = Math.Min(best, sw.ElapsedMilliseconds); worst = Math.Max(worst, sw.ElapsedMilliseconds);
            }
            Console.WriteLine("Enumerate(): {0} device(s), best {1} ms, worst {2} ms", list.Count, best, worst);
            if (worst > 250) Fail("Enumerate slower than 250 ms");

            foreach (var p in list)
            {
                Console.WriteLine("  " + p);
                Console.WriteLine("      kind=" + (p.Kind.HasValue ? p.Kind.Value.ToString() : "null") + " classic=" + p.Classic + " le=" + p.LowEnergy +
                                  " nodes=" + p.InstanceIds.Count + " | " + p.ConnectionDetail);
                if (verbose) foreach (var id in p.InstanceIds) Console.WriteLine("        " + Mask(id));
                if (p.BatteryPercent.HasValue && (p.BatteryPercent < 0 || p.BatteryPercent > 100)) Fail("battery out of range: " + p.Name);
                if (p.Connected == false && p.BatteryPercent.HasValue) Fail("disconnected device reports live battery: " + p.Name);
                if (string.IsNullOrEmpty(p.Name)) Fail("empty name");
            }

            // Duplicates: one entry per physical device.
            foreach (var g in list.GroupBy(p => p.Address).Where(g => g.Key != null && g.Count() > 1)) Fail("duplicate address " + BluetoothPeripherals.Redact(g.Key));
            foreach (var p in list.Where(p => p.Name.EndsWith("Avrcp Transport") || p.Name.EndsWith("Hands-Free AG"))) Fail("service node leaked as device: " + p.Name);

            // Expected devices on the dev machine (informational if absent: other PCs).
            foreach (var want in new[] { "Bose NC 700 HP", "Razer BlackShark V2 HS BT" })
            {
                var p = list.FirstOrDefault(x => x.Name == want);
                Console.WriteLine("EXPECTED {0}: {1}", want, p == null ? "not paired here" :
                    string.Format("connected={0} battery={1} lastBattery={2} kind={3}",
                        p.Connected.HasValue ? p.Connected.Value.ToString() : "null",
                        p.BatteryPercent.HasValue ? p.BatteryPercent.Value.ToString() : "null",
                        p.LastBatteryPercent.HasValue ? p.LastBatteryPercent.Value.ToString() : "null", p.KindLabel));
            }

            Console.WriteLine(failures == 0 ? "ALL OK" : failures + " FAILURE(S)");
            return failures == 0 ? 0 : 1;
        }

        // Hide all but the last 2 address bytes inside instance IDs.
        static string Mask(string id)
        {
            return System.Text.RegularExpressions.Regex.Replace(id, "([0-9A-Fa-f]{8})([0-9A-Fa-f]{4})(?=(_|\\\\|$))", "xxxxxxxx$2");
        }
    }
}
