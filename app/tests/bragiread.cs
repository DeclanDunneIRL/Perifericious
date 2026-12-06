// Read-only probe for a Corsair Bragi headset: prints ReadStatus and GETs a list of properties. Sends GET requests only.
//   build: build.ps1 -Test bragiread -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs
//   test-bragiread.exe [hexprop ...]     default list: 03 46 47 D1 A6 plus a 0x00-0xFF GET sweep with "scan"
using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Perifericious;

static class BragiRead
{
    static int Main(string[] args)
    {
        var hs = CorsairBragiHeadset.OpenAll();
        if (hs.Count == 0) { Console.WriteLine("No Corsair Bragi headset found"); return 1; }
        foreach (var h in hs)
        {
            using (h)
            {
                Console.WriteLine("{0} via {1}", h.Model.Name, h.Route);
                Console.WriteLine("  status: " + h.ReadStatus());
                var get = h.GetType().GetMethod("Get", BindingFlags.NonPublic | BindingFlags.Instance);
                var props = args.Contains("scan") ? Enumerable.Range(0, 256).ToArray()
                          : args.Length > 0 ? args.Select(a => int.Parse(a, NumberStyles.HexNumber)).ToArray()
                          : new[] { 0x03, 0x46, 0x47, 0xD1, 0xA6 };
                foreach (var p in props)
                {
                    object r = null;
                    lock (h.GetType().GetField("sync", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(h))
                        r = get.Invoke(h, new object[] { (byte)p });
                    if (r == null) { if (!args.Contains("scan")) Console.WriteLine("  0x{0:X2}: no reply", p); continue; }
                    var t = r.GetType();
                    int st = Convert.ToInt32(t.GetField("Status").GetValue(r));
                    uint v = (uint)t.GetField("Value").GetValue(r);
                    if (args.Contains("scan") && st != 0) continue;
                    Console.WriteLine("  0x{0:X2}: status 0x{1:X2} value {2} (0x{2:X8})", p, st, v);
                }
            }
        }
        return 0;
    }
}
