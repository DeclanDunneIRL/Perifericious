// Sidetone level probe for a Corsair Bragi headset (listening tests). Writes 0x03 (mode), 0x46 (sidetone on), 0x47 (level).
//   build: build.ps1 -Test bragiset -Src Devices.cs,DeviceException.cs,CorsairBragi.cs,CorsairVoid.cs
//   test-bragiset.exe <level 0-65535>   VOID WIRELESS v2 only: EnterSoftwareMode (0x03 = 2 on receiver + headset unless
//                                       already 2), then 0x46 = 0 (on, VOID polarity) and 0x47 = level, reads both back
//   test-bragiset.exe prop <hex> <value> [baselineMs] [holdMs]   VOID WIRELESS v2 only: record, wait (reference), write,
//                                       wait, write the original back, read back. Finish with hwmode.
//   test-bragiset.exe hwmode           0x03 = 1 (headset, then receiver) on the first Bragi headset found (no model check)
// Record the original values first (test-bragiread.exe 03 46 47), restore them with this same tool, then run hwmode.
using System;
using System.Reflection;
using Perifericious;

static class BragiSet
{
    static int Main(string[] args)
    {
        int level;
        if (args.Length == 1 && args[0] == "hwmode")
        {
            // put the headset back under its own control (prop 0x03 = 1): headset first, then receiver
            var hs1 = CorsairBragiHeadset.OpenAll();
            if (hs1.Count == 0) { Console.WriteLine("No Corsair Bragi headset found"); return 1; }
            using (var h = hs1[0])
            {
                var t = h.GetType(); var bf = BindingFlags.NonPublic | BindingFlags.Instance;
                var set3 = t.GetMethod("Set", bf, null, new[] { typeof(byte), typeof(byte[]), typeof(int) }, null);
                var get1 = t.GetMethod("Get", bf);
                lock (t.GetField("sync", bf).GetValue(h))
                {
                    Console.WriteLine("headset 0x03=1 -> status " + St(set3.Invoke(h, new object[] { (byte)0x03, new byte[] { 1 }, 0x09 })));
                    Console.WriteLine("receiver 0x03=1 -> status " + St(set3.Invoke(h, new object[] { (byte)0x03, new byte[] { 1 }, 0x08 })));
                    var m = get1.Invoke(h, new object[] { (byte)0x03 });
                    Console.WriteLine("read 0x03 -> " + (m == null ? "no reply" : m.GetType().GetField("Value").GetValue(m).ToString()));
                }
            }
            return 0;
        }
        if (args.Length >= 3 && args[0] == "prop") return PropTest(args);
        if (args.Length != 1 || !int.TryParse(args[0], out level) || level < 0 || level > 0xFFFF) { Console.WriteLine("usage: test-bragiset <0-65535>"); return 2; }
        var hs = CorsairBragiHeadset.OpenAll();
        if (hs.Count == 0) { Console.WriteLine("No Corsair Bragi headset found"); return 1; }
        using (var h = hs[0])
        {
            if (!h.Model.Name.Contains("VOID WIRELESS v2")) { Console.WriteLine("Refusing: only for VOID WIRELESS v2, found " + h.Model.Name); return 1; }
            var t = h.GetType(); var bf = BindingFlags.NonPublic | BindingFlags.Instance;
            var sync = t.GetField("sync", bf).GetValue(h);
            var get = t.GetMethod("Get", bf);
            var set = t.GetMethod("Set", bf, null, new[] { typeof(byte), typeof(byte[]) }, null);
            Func<object, string> show = r => r == null ? "no reply" : string.Format("status 0x{0:X2} value {1}",
                Convert.ToInt32(r.GetType().GetField("Status").GetValue(r)), r.GetType().GetField("Value").GetValue(r));
            lock (sync)
            {
                var mode = get.Invoke(h, new object[] { (byte)0x03 });
                Console.WriteLine("mode 0x03: " + show(mode));
                t.GetMethod("EnterSoftwareMode", bf).Invoke(h, null);
                Console.WriteLine("mode now  : " + show(get.Invoke(h, new object[] { (byte)0x03 })));
                Console.WriteLine("set 0x46=0  -> " + show(set.Invoke(h, new object[] { (byte)0x46, new byte[] { 0 } })));
                Console.WriteLine("set 0x47={0} -> {1}", level, show(set.Invoke(h, new object[] { (byte)0x47, new byte[] { (byte)(level & 0xFF), (byte)(level >> 8) } })));
                Console.WriteLine("read 0x46   -> " + show(get.Invoke(h, new object[] { (byte)0x46 })));
                Console.WriteLine("read 0x47   -> " + show(get.Invoke(h, new object[] { (byte)0x47 })));
            }
        }
        return 0;
    }

    // prop <hex> <value> [baselineMs] [holdMs]: VOID WIRELESS v2 only. Reads the property, enters software mode, waits
    // baselineMs unchanged (listening reference), writes value (2 bytes LE), waits holdMs, writes the original back and
    // reads it back. Leaves software mode on: finish with 'hwmode'.
    static int PropTest(string[] a)
    {
        byte prop = byte.Parse(a[1], System.Globalization.NumberStyles.HexNumber);
        int val = int.Parse(a[2]);
        int baseMs = a.Length > 3 ? Math.Min(int.Parse(a[3]), 15000) : 6000;
        int holdMs = a.Length > 4 ? Math.Min(int.Parse(a[4]), 15000) : 6000;
        var hs = CorsairBragiHeadset.OpenAll();
        if (hs.Count == 0) { Console.WriteLine("No Corsair Bragi headset found"); return 1; }
        using (var h = hs[0])
        {
            if (!h.Model.Name.Contains("VOID WIRELESS v2")) { Console.WriteLine("Refusing: only for VOID WIRELESS v2, found " + h.Model.Name); return 1; }
            var t = h.GetType(); var bf = BindingFlags.NonPublic | BindingFlags.Instance;
            var sync = t.GetField("sync", bf).GetValue(h);
            var get = t.GetMethod("Get", bf);
            var set = t.GetMethod("Set", bf, null, new[] { typeof(byte), typeof(byte[]) }, null);
            Func<object, string> show = r => r == null ? "no reply" : string.Format("status 0x{0:X2} value {1}",
                Convert.ToInt32(r.GetType().GetField("Status").GetValue(r)), r.GetType().GetField("Value").GetValue(r));
            Func<object, uint> value = r => (uint)r.GetType().GetField("Value").GetValue(r);
            object orig;
            lock (sync)
            {
                orig = get.Invoke(h, new object[] { prop });
                Console.WriteLine("0x{0:X2} before: {1}", prop, show(orig));
                if (orig == null || Convert.ToInt32(orig.GetType().GetField("Status").GetValue(orig)) != 0) { Console.WriteLine("Refusing: could not record the original value"); return 1; }
                t.GetMethod("EnterSoftwareMode", bf).Invoke(h, null);
                Console.WriteLine("mode now: " + show(get.Invoke(h, new object[] { (byte)0x03 })));
            }
            Console.WriteLine("BASELINE (unchanged) for {0} ms - talk now", baseMs); System.Threading.Thread.Sleep(baseMs);
            lock (sync) Console.WriteLine("set 0x{0:X2}={1} -> {2}", prop, val, show(set.Invoke(h, new object[] { prop, new byte[] { (byte)(val & 0xFF), (byte)(val >> 8) } })));
            lock (sync) Console.WriteLine("read 0x{0:X2} -> {1}", prop, show(get.Invoke(h, new object[] { prop })));
            Console.WriteLine("CHANGED for {0} ms - talk now", holdMs); System.Threading.Thread.Sleep(holdMs);
            uint o = value(orig);
            lock (sync)
            {
                Console.WriteLine("restore 0x{0:X2}={1} -> {2}", prop, o, show(set.Invoke(h, new object[] { prop, new byte[] { (byte)(o & 0xFF), (byte)(o >> 8) } })));
                var back = get.Invoke(h, new object[] { prop });
                Console.WriteLine("read 0x{0:X2} -> {1}  {2}", prop, show(back), back != null && value(back) == o ? "RESTORED" : "NOT RESTORED");
            }
        }
        return 0;
    }

    static string St(object r) { return r == null ? "no reply" : "0x" + Convert.ToInt32(r.GetType().GetField("Status").GetValue(r)).ToString("X2"); }
}
