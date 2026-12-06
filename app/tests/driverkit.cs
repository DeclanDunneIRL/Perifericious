// tests\driverkit.cs - test scaffold for every plug-in driver (src\Drivers\*.cs) and model pack (devices\<family>\*.json).
//   build: build.ps1 -Test driverkit            (all of src\ except App.cs / Ui*.cs, packs embedded like the app)
//
//   test-driverkit.exe [--driver <id>]
//       DRY RUN (default, no device I/O at all):
//       1. driver discovery + catalog sanity (ids, kinds, statuses, VID:PID clashes, pack problems)
//       2. frame vectors: every driver implementing IFrameVectors encodes its frames without I/O and they are compared byte for
//          byte with the expected bytes taken from the reference source (FrameVector.Source)
//       3. pack validation: each family's FromPack rejects unknown keys / bad values; malformed JSON and unknown drivers in a temp
//          folder are reported as problems with a reason
//       4. detection on SYNTHETIC HID collections (DeviceSnapshot.FromInfos), conflict resolution by priority, the registry
//          (added / removed events, serial worker) with an in-memory fake driver, and the generic live check run on demo devices
//
//   test-driverkit.exe --live [--device <key|text>] [--no-write]
//       LIVE, opt-in. Passive detection + the registry's normal open, then for every device "read everything".
//       With --device (exactly one device must match its key, model name or driver id) also the generic
//       record -> write -> read back -> restore -> verify check for every capability that is both readable and writable:
//       sidetone, auto-off, DPI, report rate, onboard mode, brightness. A value that cannot be read is never written.
//       Write-only or profile-memory capabilities (zone lighting, zone effects, per-key effects / profiles / logo) are only read.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using Perifericious;

static class DriverKit
{
    static int passes, fails;

    static void Check(bool ok, string what)
    {
        if (ok) passes++; else fails++;
        Console.WriteLine("  [{0}] {1}", ok ? "PASS" : "FAIL", what);
    }

    static string Arg(string[] a, string name)
    {
        for (int i = 0; i + 1 < a.Length; i++) if (a[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return a[i + 1];
        return null;
    }

    static bool Flag(string[] a, string name) { return a.Any(x => x.Equals(name, StringComparison.OrdinalIgnoreCase)); }

    static int Main(string[] args)
    {
        string only = Arg(args, "--driver");
        if (Flag(args, "--live"))
        {
            Live(Arg(args, "--device"), Flag(args, "--no-write"));
        }
        else
        {
            if (only != null && DriverCatalog.Find(only) == null)
            {
                Check(false, "--driver '" + only + "' names a loaded driver (" + string.Join(", ", DriverCatalog.Drivers.Select(d => d.Id)) + ")");
            }
            else
            {
                PackKeysPerDriver(only);      // must run before any driver's Models are built (they are cached)
                Catalog(only);
                Vectors(only);
                PassiveDetect(only);
                DetectSyntheticPerDriver(only);
                DemoPerDriver(only);
                if (only == null)
                {
                    PackValidation();
                    Detection();
                    Conflicts();
                    RegistryFake();
                    Demo();
                }
            }
        }
        Console.WriteLine();
        Console.WriteLine("{0} passed, {1} failed", passes, fails);
        Console.WriteLine(fails == 0 ? "ALL CHECKS PASSED" : fails + " CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ 1. catalog
    static void Catalog(string only)
    {
        Console.WriteLine("== Drivers and catalog ==");
        var drivers = DriverCatalog.Drivers;
        foreach (var d in drivers)
            Console.WriteLine("  {0,-16} prio {1,3}  {2,3} models  {3}{4}", d.Id, d.Priority, d.Models.Count(), d.DisplayName,
                d is IFrameVectors ? "  [frame vectors]" : "");
        foreach (var p in DriverCatalog.Problems) Console.WriteLine("  driver problem: " + p);
        foreach (var p in ModelPacks.Problems) Console.WriteLine("  pack problem: " + p);

        Check(drivers.Count >= 10, "at least 10 drivers discovered by reflection (" + drivers.Count + ")");
        Check(drivers.Select(d => d.Id).Distinct().Count() == drivers.Count, "driver ids are unique");
        Check(!drivers.Any(d => d is HeadsetControlDriverBase && d.GetType().IsAbstract), "abstract base classes are not registered");
        Check(DriverCatalog.Problems.Count == 0, "no driver failed to load");
        Check(ModelPacks.Problems.Count(p => !IsLocal(p.File)) == 0, "every built-in pack file is valid");

        foreach (var d in drivers.Where(x => only == null || x.Id == only))
        {
            var models = d.Models.ToList();
            if (d.Id == DemoDriver.DriverId) { Check(models.Count == 0, "demo: borrows other drivers' models, lists none itself"); continue; }
            Check(models.Count > 0, d.Id + ": has models");
            Check(models.All(m => m.Driver == d.Id), d.Id + ": every model names its driver");
            Check(models.All(m => !string.IsNullOrEmpty(m.Vendor) && !string.IsNullOrEmpty(m.Name) && !string.IsNullOrEmpty(m.Source)), d.Id + ": vendor, name and source set");
            Check(models.All(m => !m.FromLocalFile || !m.VerifiedOnHardware), d.Id + ": local packs are never Verified");
            var placeholder = models.Where(m => (m.Source ?? "").IndexOf("<project>", StringComparison.OrdinalIgnoreCase) >= 0 || (m.Name ?? "").IndexOf("<", StringComparison.Ordinal) >= 0).Select(m => m.Name).ToList();
            Check(placeholder.Count == 0, d.Id + ": no template placeholder left in a source or name" + (placeholder.Count > 0 ? " (" + string.Join(", ", placeholder) + ")" : ""));
            Check(d is IDemoSource, d.Id + ": implements IDemoSource (--demo builds it without a per-driver switch)");
            Check(models.All(m => m.Status == (m.VerifiedOnHardware ? "Verified" : m.FromLocalFile ? "Untested (from local device file)" : "Untested")), d.Id + ": status text matches flags");
        }
        var verified = DriverCatalog.AllModels.Where(m => m.VerifiedOnHardware).Select(m => m.Driver + " " + m.Name).ToList();
        Console.WriteLine("  verified on hardware: " + string.Join("; ", verified));
        Check(verified.Any(v => v.Contains("VOID WIRELESS v2")) && verified.Any(v => v.Contains("G305")) && verified.Any(v => v.StartsWith("legion-spectrum")),
              "VOID v2, G305 and the Spectrum keyboard keep VerifiedOnHardware");

        // VID:PID claimed by two drivers (the generic Logitech receiver entry and Bluetooth have no fixed PIDs)
        var owners = new Dictionary<string, string>();
        var clashes = new List<string>();
        foreach (var m in DriverCatalog.AllModels.Where(x => x.Vid != 0 && x.Pids != null))
            foreach (var p in m.Pids)
            {
                string k = UsbIds.Format(m.Vid, p), o;
                if (owners.TryGetValue(k, out o) && o != m.Driver) clashes.Add(k + " " + o + "/" + m.Driver);
                else owners[k] = m.Driver;
            }
        foreach (var c in clashes) Console.WriteLine("  clash: " + c);
        Check(clashes.Count == 0, "no USB VID:PID belongs to two drivers");
    }

    static bool IsLocal(string file) { return file != null && (file.Contains(":\\") || file.StartsWith("\\\\")); }

    // ------------------------------------------------------------------ 2. frame vectors
    static void Vectors(string only)
    {
        Console.WriteLine("== Frame vectors (encoded without I/O, compared byte for byte) ==");
        int n = 0;
        foreach (var d in DriverCatalog.Drivers.Where(x => only == null || x.Id == only))
        {
            var fv = d as IFrameVectors;
            if (fv == null) { Console.WriteLine("  {0}: no frame vectors ({1})", d.Id, d.Id == BluetoothDriver.DriverId ? "sends nothing" : d.Id == DemoDriver.DriverId ? "in memory" : "none"); continue; }
            foreach (var v in fv.FrameVectors())
            {
                n++;
                string err = v.Verify();
                Check(err == null, d.Id + ": " + v.Name + (err != null ? " -> " + err : "") + "   [" + v.Source + "]");
            }
        }
        if (only == null) Check(n >= 30, n + " frame vectors ran");
        else if (DriverCatalog.Find(only) is IFrameVectors) Check(n >= 1, n + " frame vector(s) ran for " + only);
    }

    // ------------------------------------------------------------------ per-driver generic checks (also run with --driver)
    const int DetectBudgetMs = 2000;   // DeviceRegistry.DetectTimeoutMs default
    const string ProbeName = "DriverKit unknown-key probe";

    /// <summary>For every driver that reads model packs: copy one built-in entry into a temporary LOCAL pack, add an unknown
    /// key, and check that the driver's FromPack rejects it with a reason naming the key (the model must not appear).</summary>
    static void PackKeysPerDriver(string only)
    {
        Console.WriteLine("== Per-driver pack check: an unknown key in a local pack is rejected with a reason ==");
        var drivers = DriverCatalog.Drivers.Where(d => d is IUsesModelPacks && (only == null || d.Id == only)).ToList();
        if (drivers.Count == 0) { Console.WriteLine("  (this driver reads no model packs)"); return; }
        string dir = Path.Combine(Path.GetTempPath(), "perifericious-driverkit-keys-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        var probed = new List<IDeviceDriver>();
        try
        {
            foreach (var d in drivers)
            {
                var e = ModelPacks.For(d.Id).FirstOrDefault(x => x.BuiltIn);
                if (e == null) { Check(false, d.Id + ": has a built-in pack entry to copy"); continue; }
                var data = new Dictionary<string, object>(e.Data);
                data["driver"] = d.Id;
                data["name"] = ProbeName + " " + d.Id;
                data["driverkit_bogus_key"] = true;
                File.WriteAllText(Path.Combine(dir, d.Id + ".json"), ToJson(data));
                probed.Add(d);
            }
            ModelPacks.ExtraFolders.Add(dir);
            ModelPacks.Reload();
            var all = DriverCatalog.Drivers;
            ModelPacks.RejectUnknownDrivers(all.Where(x => x is IUsesModelPacks).Select(x => x.Id).ToList(), all.Select(x => x.Id).ToList());
            foreach (var d in probed)
            {
                var models = d.Models.ToList();
                string file = Path.Combine(dir, d.Id + ".json");
                var p = ModelPacks.Problems.FirstOrDefault(x => string.Equals(x.File, file, StringComparison.OrdinalIgnoreCase));
                bool ok = p != null && p.Reason.Contains("driverkit_bogus_key") && !models.Any(m => m.Name == ProbeName + " " + d.Id);
                Check(ok, d.Id + ": FromPack rejects an unknown key -> " + (p != null ? p.Reason : "NOT rejected"));
            }
        }
        finally
        {
            ModelPacks.ExtraFolders.Remove(dir);
            ModelPacks.Reload();
            var all = DriverCatalog.Drivers;
            ModelPacks.RejectUnknownDrivers(all.Where(x => x is IUsesModelPacks).Select(x => x.Id).ToList(), all.Select(x => x.Id).ToList());
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static string ToJson(object o)
    {
        if (o == null) return "null";
        if (o is bool) return (bool)o ? "true" : "false";
        if (o is double || o is int || o is long) return Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture);
        var s = o as string;
        if (s != null)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20 || c > 0x7E) sb.AppendFormat("\\u{0:x4}", (int)c);
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }
        var dict = o as IDictionary<string, object>;
        if (dict != null) return "{" + string.Join(",", dict.Select(kv => ToJson(kv.Key) + ":" + ToJson(kv.Value))) + "}";
        var list = o as System.Collections.IEnumerable;
        if (list != null) return "[" + string.Join(",", list.Cast<object>().Select(ToJson)) + "]";
        return ToJson(Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>Detect must be passive: an IL walk from each driver's Detect (calls, ldftn lambdas, iterator MoveNext, depth 8,
    /// this assembly only) must not reach HidDevice.Open / Read / Write / SetFeature / GetFeature / Flush. Interface and
    /// virtual calls cannot be followed statically; the walk covers the direct call graph.</summary>
    static void PassiveDetect(string only)
    {
        Console.WriteLine("== Detect is passive (IL scan for HID I/O reachable from Detect) ==");
        foreach (var d in DriverCatalog.Drivers.Where(x => only == null || x.Id == only))
        {
            var m = d.GetType().GetMethod("Detect", new[] { typeof(DeviceSnapshot) });
            var seen = new HashSet<MethodBase>();
            var hits = new List<string>();
            Scan(m, 0, seen, hits, d.GetType().Name + ".Detect");
            Check(m != null && hits.Count == 0, d.Id + ": Detect reaches no HID I/O (" + seen.Count + " methods walked)" + (hits.Count > 0 ? ": " + string.Join("; ", hits.Distinct()) : ""));
        }
    }

    static readonly string[] HidIo = { "Open", "Read", "Write", "SetFeature", "GetFeature", "Flush" };
    static Dictionary<short, System.Reflection.Emit.OpCode> ops;

    static void Scan(MethodBase m, int depth, HashSet<MethodBase> seen, List<string> hits, string path)
    {
        if (m == null || depth > 8 || m.DeclaringType == null || m.DeclaringType.Assembly != typeof(HidDevice).Assembly || !seen.Add(m)) return;
        if (m.DeclaringType == typeof(DriverKit)) return;
        MethodBody body;
        try { body = m.GetMethodBody(); } catch { return; }
        if (body == null) return;
        if (ops == null)
        {
            ops = new Dictionary<short, System.Reflection.Emit.OpCode>();
            foreach (var f in typeof(System.Reflection.Emit.OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var oc = (System.Reflection.Emit.OpCode)f.GetValue(null);
                ops[oc.Value] = oc;
            }
        }
        var il = body.GetILAsByteArray();
        int i = 0;
        while (i < il.Length)
        {
            short v = il[i++];
            if (v == 0xFE && i < il.Length) v = (short)(0xFE00 | il[i++]);
            System.Reflection.Emit.OpCode op;
            if (!ops.TryGetValue(v, out op)) return;
            int size;
            switch (op.OperandType)
            {
                case System.Reflection.Emit.OperandType.InlineNone: size = 0; break;
                case System.Reflection.Emit.OperandType.ShortInlineBrTarget:
                case System.Reflection.Emit.OperandType.ShortInlineI:
                case System.Reflection.Emit.OperandType.ShortInlineVar: size = 1; break;
                case System.Reflection.Emit.OperandType.InlineVar: size = 2; break;
                case System.Reflection.Emit.OperandType.InlineI8:
                case System.Reflection.Emit.OperandType.InlineR: size = 8; break;
                case System.Reflection.Emit.OperandType.InlineSwitch: size = 4 + 4 * BitConverter.ToInt32(il, i); break;
                default: size = 4; break;
            }
            if (op.OperandType == System.Reflection.Emit.OperandType.InlineMethod)
            {
                MethodBase callee = null;
                try
                {
                    callee = m.Module.ResolveMethod(BitConverter.ToInt32(il, i),
                        m.DeclaringType.IsGenericType ? m.DeclaringType.GetGenericArguments() : null,
                        m.IsGenericMethod ? m.GetGenericArguments() : null);
                }
                catch { }
                if (callee != null && callee.DeclaringType != null)
                {
                    string step = path + " -> " + callee.DeclaringType.Name + "." + callee.Name;
                    if (callee.DeclaringType == typeof(HidDevice) && (callee.IsConstructor || HidIo.Contains(callee.Name))) hits.Add(step);
                    else
                    {
                        Scan(callee, depth + 1, seen, hits, step);
                        if (callee.IsConstructor)   // iterator / closure: walk its MoveNext as well
                        {
                            var mn = callee.DeclaringType.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
                            if (mn != null) Scan(mn, depth + 1, seen, hits, step + ".MoveNext");
                        }
                    }
                }
            }
            i += size;
        }
    }

    // Collection shapes used by the drivers (usage page, usage, input, output, feature length). Each shape group gets its own
    // snapshot so one family's exclusion rule (4-zone skips a PID that also has a 960-byte Spectrum collection) is not
    // triggered by another family's shape. Paired collections (HID++ short + long) share one group.
    static readonly int[][][] ShapeGroups =
    {
        new[] { new[] { 0xFF42, 0x01, 65, 65, 0 } },
        new[] { new[] { 0xFF00, 0x01, 7, 7, 0 }, new[] { 0xFF00, 0x02, 20, 20, 0 } },
        new[] { new[] { 0xFF43, 0x0202, 32, 31, 0 } },
        new[] { new[] { 0xFF89, 0x07, 0, 0, 960 } },
        new[] { new[] { 0xFF89, 0x00CC, 0, 0, 33 } },
        new[] { new[] { 0xFFC0, 0x01, 64, 64, 0 } },
        new[] { new[] { 0x000C, 0x01, 64, 64, 0 } },
        new[] { new[] { 0xFF13, 0x01, 64, 64, 0 } },
    };

    static IEnumerable<HidInfo> Shapes(int vid, int pid, int[][] group)
    {
        for (int mi = 0; mi < 5; mi++)
            foreach (var s in group)
                yield return Col(vid, pid, mi, s[0], s[1], s[2], s[3], s[4], "kit" + mi + "x" + s[0].ToString("x") + "x" + s[1].ToString("x"));
    }

    /// <summary>Synthetic detection per driver: a snapshot holding every VID:PID of its own catalog (several collection
    /// shapes each) plus collections of every OTHER driver's VID:PIDs. Detect must finish inside the registry budget, claim
    /// only its own VID:PIDs, return well-formed candidates and claim at least one of its own models.</summary>
    static void DetectSyntheticPerDriver(string only)
    {
        Console.WriteLine("== Per-driver synthetic detection (no device is opened) ==");
        var allPairs = new HashSet<long>();
        foreach (var m in DriverCatalog.AllModels.Where(x => x.Vid != 0 && x.Pids != null))
            foreach (var p in m.Pids) allPairs.Add(((long)m.Vid << 16) | (uint)p);
        var snaps = ShapeGroups.Select(g => DeviceSnapshot.FromInfos(allPairs.SelectMany(k => Shapes((int)(k >> 16), (int)(k & 0xFFFF), g)).ToList())).ToList();
        int total = allPairs.Count * 5 * ShapeGroups.Sum(g => g.Length);
        foreach (var d in DriverCatalog.Drivers.Where(x => (only == null || x.Id == only) && x is IUsesModelPacks))
        {
            var own = new HashSet<long>();
            foreach (var m in d.Models.Where(x => x.Vid != 0 && x.Pids != null)) foreach (var p in m.Pids) own.Add(((long)m.Vid << 16) | (uint)p);
            var ownVids = new HashSet<int>(d.Models.Where(x => x.Vid != 0).Select(x => x.Vid));
            var cands = new List<DeviceCandidate>(); string err = null; long slowest = 0;
            foreach (var snap in snaps)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                DetectPhase.Enter();
                try { cands.AddRange(d.Detect(snap)); }
                catch (Exception ex) { err = ex.GetType().Name + ": " + ex.Message; }
                finally { DetectPhase.Exit(); }
                slowest = Math.Max(slowest, sw.ElapsedMilliseconds);
            }
            Check(err == null, d.Id + ": Detect on " + total + " synthetic collections (" + snaps.Count + " snapshots) does not throw" + (err != null ? " (" + err + ")" : ""));
            Check(slowest < DetectBudgetMs, d.Id + ": slowest Detect " + slowest + " ms (budget " + DetectBudgetMs + " ms)");
            var foreign = cands.SelectMany(c => c.Interfaces ?? new List<HidInfo>()).Where(h => !ownVids.Contains(UsbIds.Vid(h.Path)))
                .Select(h => UsbIds.Format(UsbIds.Vid(h.Path), UsbIds.Pid(h.Path))).Distinct().ToList();
            Check(foreign.Count == 0, d.Id + ": claims only USB vendors from its own catalog" + (foreign.Count > 0 ? " (also " + string.Join(", ", foreign) + ")" : ""));
            int byShape = cands.SelectMany(c => c.Interfaces ?? new List<HidInfo>())
                .Where(h => !own.Contains(((long)UsbIds.Vid(h.Path) << 16) | (uint)UsbIds.Pid(h.Path)))
                .Select(h => UsbIds.Format(UsbIds.Vid(h.Path), UsbIds.Pid(h.Path))).Distinct().Count();
            if (byShape > 0) Console.WriteLine("  {0}: also matched {1} unlisted PID(s) of its vendor by collection shape (shape-based rule)", d.Id, byShape);
            Check(cands.All(c => !string.IsNullOrEmpty(c.Key) && !string.IsNullOrEmpty(c.Label) && c.Interfaces != null && c.Interfaces.Count > 0)
                  && cands.Select(c => c.Key).Distinct().Count() == cands.Count, d.Id + ": " + cands.Count + " candidate(s), each with a unique key, a label and its interfaces");
            Check(cands.Count > 0 || own.Count == 0, d.Id + ": claims at least one of its own " + own.Count + " VID:PIDs");
        }
    }

    /// <summary>One demo device per driver, built through the driver's own IDemoSource (DemoDriver has no per-driver switch),
    /// then the generic read / write-readback-restore check in memory.</summary>
    static void DemoPerDriver(string only)
    {
        Console.WriteLine("== Per-driver demo device (IDemoSource) + generic check ==");
        foreach (var d in DriverCatalog.Drivers.Where(x => (only == null || x.Id == only) && x is IDemoSource))
        {
            var m = d.Models.FirstOrDefault(x => !x.FromLocalFile);
            if (m == null) { Console.WriteLine("  {0}: no built-in model", d.Id); continue; }
            using (var dev = DemoDriver.Create(m, "demo:kit:" + d.Id))
            {
                Check(dev != null && dev.IsDemo && dev.DriverId == DemoDriver.DriverId && dev.Model == m,
                      d.Id + ": demo " + m.Name + " built by the driver (" + string.Join(", ", DeviceCaps.List(dev).Select(DeviceCaps.Label)) + ")");
                Check(DeviceCaps.List(dev).Count > 0, d.Id + ": demo " + m.Name + " has at least one capability");
                int before = fails;
                GenericCheck(dev, null, true);
                Check(fails == before, d.Id + ": generic read / write-readback-restore passes on the demo");
            }
        }
    }

    // ------------------------------------------------------------------ 3. pack validation
    static PackEntry Entry(string driver, string json)
    {
        return new PackEntry { File = "inline.json", Driver = driver, Data = (Dictionary<string, object>)Json.Parse(json) };
    }

    static string Rejects(Action a)
    {
        try { a(); return null; }
        catch (PackException ex) { return ex.Message; }
        catch (Exception ex) { return ex.GetType().Name + ": " + ex.Message; }
    }

    static void PackValidation()
    {
        Console.WriteLine("== Model pack validation ==");
        string ok = "{\"driver\":\"logitech-hidpp\",\"vendor\":\"Logitech\",\"name\":\"Kit Mouse\",\"kind\":\"mouse\",\"vid\":\"0x046D\",\"wpids\":[\"0x40FF\"],\"features\":[\"0x2201\"],\"source\":\"Solaar\"}";
        string r = Rejects(() => LogitechReceivers.FromPack(Entry("logitech-hidpp", ok)));
        Check(r == null, "logitech-hidpp: a minimal valid entry parses" + (r != null ? " (" + r + ")" : ""));
        r = Rejects(() => LogitechReceivers.FromPack(Entry("logitech-hidpp", ok.Replace("\"features\"", "\"featurez\""))));
        Check(r != null, "logitech-hidpp: unknown key rejected -> " + r);
        r = Rejects(() => LogitechReceivers.FromPack(Entry("logitech-hidpp", ok.Replace("0x2201", "0x1F20"))));
        Check(r != null, "logitech-hidpp: feature outside the supported list rejected -> " + r);
        r = Rejects(() => CorsairBragiHeadset.FromPack(Entry("corsair-bragi", "{\"driver\":\"corsair-bragi\",\"vendor\":\"Corsair\",\"name\":\"X\",\"vid\":\"0x1B1C\",\"receivers\":[\"0x0A00\"],\"cable_addrs\":[\"0x07\"]}")));
        Check(r != null, "corsair-bragi: cable address other than 08/09 rejected -> " + r);
        r = Rejects(() => LegionKeyboard4Zone.FromPack(Entry("legion-4zone", "{\"driver\":\"legion-4zone\",\"vendor\":\"Lenovo\",\"name\":\"X\",\"vid\":\"0x048D\",\"pids\":[\"0xC988\"]}")));
        Check(r != null, "legion-4zone: a Spectrum PID is rejected -> " + r);
        r = Rejects(() => OtherHeadsets.FromPack(Entry("hc-hyperx", "{\"driver\":\"hc-hyperx\",\"vendor\":\"Corsair\",\"name\":\"X\",\"vid\":\"0x1B1C\",\"pids\":[\"0x2A08\"],\"protocol\":\"HxCloudFlight\"}")));
        Check(r != null, "hc-hyperx: a forbidden VID:PID (Corsair receiver) is rejected -> " + r);

        // malformed / unknown-driver files in a temporary local folder
        string dir = Path.Combine(Path.GetTempPath(), "perifericious-driverkit-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ \"driver\": \"logitech-hidpp\", \"name\": ");
            File.WriteAllText(Path.Combine(dir, "nodriver.json"), "{ \"driver\": \"no-such-driver\", \"vendor\": \"X\", \"name\": \"Y\" }");
            File.WriteAllText(Path.Combine(dir, "good.json"), ok);
            ModelPacks.ExtraFolders.Add(dir);
            ModelPacks.Reload();
            ModelPacks.RejectUnknownDrivers(DriverCatalog.Drivers.Where(d => d is IUsesModelPacks).Select(d => d.Id).ToList(), DriverCatalog.Drivers.Select(d => d.Id).ToList());
            var probs = ModelPacks.Problems;
            foreach (var p in probs.Where(x => x.File.StartsWith(dir, StringComparison.OrdinalIgnoreCase))) Console.WriteLine("  problem: " + p);
            Check(probs.Any(p => p.File.EndsWith("broken.json") && p.Reason.Length > 0), "malformed JSON skipped with a reason");
            Check(probs.Any(p => p.File.EndsWith("nodriver.json") && p.Reason.Contains("no-such-driver")), "unknown driver skipped with a reason");
            Check(ModelPacks.For("logitech-hidpp").Any(e => e.File.EndsWith("good.json") && !e.BuiltIn), "a valid local pack is loaded (not built in)");
            var pe = ModelPacks.For("logitech-hidpp").First(e => e.File.EndsWith("good.json"));
            var info = LogitechReceivers.FromPack(pe).Info;
            Check(!info.VerifiedOnHardware && info.FromLocalFile && info.Status == "Untested (from local device file)", "local pack model is Untested (from local device file)");
        }
        finally
        {
            ModelPacks.ExtraFolders.Remove(dir);
            ModelPacks.Reload();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ------------------------------------------------------------------ 4. detection, conflicts, registry, demo
    static HidInfo Col(int vid, int pid, int mi, int page, int usage, int inLen, int outLen, int featLen, string tag)
    {
        return new HidInfo
        {
            Path = string.Format("\\\\?\\hid#vid_{0:x4}&pid_{1:x4}&mi_{2:x2}#synthetic&{3}#{{4d1e55b2-f16f-11cf-88cb-001111000030}}", vid, pid, mi, tag),
            Product = "synthetic", UsagePage = page, Usage = usage, InputLen = inLen, OutputLen = outLen, FeatureLen = featLen
        };
    }

    static void Detection()
    {
        Console.WriteLine("== Detection on synthetic collections (no device is opened) ==");
        int fourZonePid = LegionKeyboard4Zone.Models.First().Pids[0];
        var infos = new List<HidInfo>
        {
            Col(0x1B1C, 0x2A08, 3, 0xFF42, 0x01, 65, 65, 0, "void"),            // VOID v2 receiver, Bragi collection
            Col(0x046D, 0xC53F, 2, 0xFF00, 0x01, 7, 7, 0, "lsS"),               // LIGHTSPEED receiver, HID++ short
            Col(0x046D, 0xC53F, 2, 0xFF00, 0x02, 20, 20, 0, "lsL"),             // ... long
            Col(0x048D, 0xC988, 0, 0xFF89, 0x07, 0, 0, 960, "spec"),            // Spectrum keyboard
            Col(0x048D, fourZonePid, 0, 0xFF89, 0x00CC, 0, 0, 33, "4z"),        // 4-zone keyboard
            Col(0x1038, 0x12B3, 3, 0xFF43, 0x0202, 32, 31, 0, "a1"),            // SteelSeries Arctis 1 Wireless
            Col(0x1234, 0x5678, 0, 0x0001, 0x02, 8, 0, 0, "other"),             // something nobody owns
        };
        var snap = DeviceSnapshot.FromInfos(infos);
        var all = new List<DeviceCandidate>();
        foreach (var d in DriverCatalog.Drivers.Where(x => x.Id != BluetoothDriver.DriverId && x.Id != DemoDriver.DriverId))
            foreach (var c in d.Detect(snap)) { c.Driver = d; all.Add(c); }
        foreach (var c in all) Console.WriteLine("  {0,-16} {1}", c.Driver.Id, c.Label);
        Func<string, int> count = id => all.Count(c => c.Driver.Id == id);
        Check(count("corsair-bragi") == 1, "corsair-bragi claims the VOID v2 receiver");
        Check(count("logitech-hidpp") == 1, "logitech-hidpp claims the LIGHTSPEED receiver (short + long = one candidate)");
        Check(count("legion-spectrum") == 1, "legion-spectrum claims the 960-byte keyboard");
        Check(count("legion-4zone") == 1, "legion-4zone claims the 33-byte keyboard and not the Spectrum one");
        Check(count("hc-steelseries") == 1, "hc-steelseries claims the Arctis 1");
        Check(all.All(c => !c.Label.Contains("1234:5678")), "an unknown device is not claimed");
        var conflicts = new List<string>();
        var winners = DeviceRegistry.ResolveConflicts(all, conflicts);
        Check(winners.Count == all.Count && conflicts.Count == 0, "no conflicts among the real drivers");
    }

    sealed class FakeDevice : IDevice, IBrightness
    {
        readonly SupportedModel model; readonly string key; int level = 3;
        public FakeDevice(SupportedModel m, string k) { model = m; key = k; }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return model.Kind; } }
        public string Route { get { return "Fake"; } }
        public string StateText { get { return "Connected"; } }
        public string Key { get { return key; } }
        public string DriverId { get { return model.Driver; } }
        public bool IsDemo { get { return false; } }
        public int MinBrightness { get { return 0; } }
        public int MaxBrightness { get { return 9; } }
        public Reading<int> ReadBrightness() { return Reading<int>.Of(level); }
        public void SetBrightness(int l) { if (l < 0 || l > 9) throw new ArgumentOutOfRangeException("l"); level = l; }
        public bool Disposed;
        public void Dispose() { Disposed = true; }
    }

    /// <summary>In-memory driver: claims every synthetic collection whose path contains its marker.</summary>
    sealed class FakeDriver : IDeviceDriver
    {
        readonly string id, marker; readonly int prio;
        public int Opens;
        public FakeDriver(string id, int prio, string marker) { this.id = id; this.prio = prio; this.marker = marker; }
        public string Id { get { return id; } }
        public string DisplayName { get { return "fake " + id; } }
        public int Priority { get { return prio; } }
        SupportedModel M { get { return new SupportedModel { Vendor = "Fake", Name = "Thing " + id, Kind = DeviceKind.Other, Driver = id, Source = "test", Pids = new int[0] }; } }
        public IEnumerable<SupportedModel> Models { get { return new[] { M }; } }
        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            return present.AllHid.Where(e => e.Path.Contains(marker)).Select(e => new DeviceCandidate
            {
                Key = id + ":" + e.Path, Label = "fake " + id, Model = M, Kind = DeviceKind.Other, Interfaces = new List<HidInfo> { e.Info }
            }).ToList();
        }
        public IDevice Open(DeviceCandidate c) { Opens++; return new FakeDevice(c.Model, c.Key); }
    }

    static void Conflicts()
    {
        Console.WriteLine("== Conflict resolution ==");
        var snap = DeviceSnapshot.FromInfos(new[] { Col(0x1111, 0x2222, 0, 0xFF00, 1, 8, 8, 0, "shared") });
        var hi = new FakeDriver("fake-high", 100, "shared"); var lo = new FakeDriver("fake-low", 50, "shared");
        var all = new List<DeviceCandidate>();
        foreach (var d in new IDeviceDriver[] { lo, hi }) foreach (var c in d.Detect(snap)) { c.Driver = d; all.Add(c); }
        var conflicts = new List<string>();
        var win = DeviceRegistry.ResolveConflicts(all, conflicts);
        foreach (var c in conflicts) Console.WriteLine("  logged: " + c);
        Check(win.Count == 1 && win[0].Driver == hi, "higher priority driver wins the shared collection");
        Check(conflicts.Count == 1 && conflicts[0].Contains("fake-low") && conflicts[0].Contains("fake-high"), "the conflict is logged with both driver ids");
    }

    static void RegistryFake()
    {
        Console.WriteLine("== Registry (fake driver, synthetic snapshots) ==");
        var drv = new FakeDriver("fake", 100, "regdev");
        var present = DeviceSnapshot.FromInfos(new[] { Col(0x1111, 0x3333, 0, 0xFF00, 1, 8, 8, 0, "regdev") });
        var empty = DeviceSnapshot.FromInfos(new HidInfo[0]);
        int added = 0, removed = 0;
        using (var reg = new DeviceRegistry(new IDeviceDriver[] { drv }))
        {
            reg.Added += (s, e) => added++;
            reg.Removed += (s, e) => removed++;
            reg.Refresh(present);
            Check(reg.WaitIdle(5000), "registry settles");
            Check(added == 1 && reg.Devices.Count == 1, "device added once (" + added + ")");
            reg.Refresh(present);
            reg.WaitIdle(5000);
            Check(added == 1 && drv.Opens == 1, "a second scan does not reopen it");
            var dev = reg.Devices[0];
            int b = reg.Run(dev, () => { dev.Cap<IBrightness>().SetBrightness(7); return dev.Cap<IBrightness>().ReadBrightness().Value; }).Result;
            Check(b == 7, "Run() executes on the device worker and returns the result");
            reg.Refresh(empty);
            reg.WaitIdle(5000);
            var fd = (FakeDevice)dev;
            for (int i = 0; i < 100 && !fd.Disposed; i++) System.Threading.Thread.Sleep(20);   // disposed on its own worker
            Check(removed == 1 && reg.Devices.Count == 0 && fd.Disposed, "unplug -> removed event, device disposed on its worker");
            foreach (var l in reg.Log) Console.WriteLine("  log: " + l);
        }
    }

    static void Demo()
    {
        Console.WriteLine("== Demo devices + generic live check (in memory) ==");
        foreach (var spec in new[] { "headset:VOID WIRELESS v2", "mouse:G305", "keyboard:Spectrum", "keyboard:4-zone", "headset:Arctis Nova 7" })
        {
            var m = DemoDriver.Resolve(spec);
            if (m == null) { Check(false, "demo spec resolves: " + spec); continue; }
            using (var d = DemoDriver.Create(m, "demo:test:" + m.Name))
            {
                Check(d.IsDemo && d.Route == "Demo", "demo " + m.Name + " is tagged demo (" + string.Join(", ", DeviceCaps.List(d).Select(DeviceCaps.Label)) + ")");
                int before = fails;
                GenericCheck(d, null, true);
                Check(fails == before, "generic read / write-readback-restore passes on demo " + m.Name);
            }
        }
        Check(DemoDriver.Resolve("headset:no such headset") == null, "an unknown demo spec resolves to nothing");
    }

    // ------------------------------------------------------------------ live
    static void Live(string want, bool noWrite)
    {
        Console.WriteLine("== LIVE: passive detection + open ==");
        using (var reg = new DeviceRegistry())
        {
            reg.Refresh();
            reg.WaitIdle(30000);
            foreach (var c in reg.Candidates) Console.WriteLine("  candidate: " + c);
            foreach (var l in reg.Log) Console.WriteLine("  log: " + l);
            var devs = reg.Devices.Where(d => !d.IsDemo).ToList();
            foreach (var d in devs) Console.WriteLine("  device: {0}  [{1}] {2} / {3}", d.Key, d.DriverId, d.Model.Vendor + " " + d.Model.Name, d.Route);
            Check(devs.Count > 0, devs.Count + " device(s) opened");
            if (want == null)
            {
                foreach (var d in devs) { Console.WriteLine("-- " + d.Model.Name + " (read only)"); GenericCheck(d, reg, false); }
                return;
            }
            var match = devs.Where(d => d.Key == want).ToList();
            if (match.Count == 0) match = devs.Where(d => d.DriverId == want || (d.Model.Vendor + " " + d.Model.Name).IndexOf(want, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (match.Count != 1)
            {
                Check(false, "--device '" + want + "' must match exactly one device (matched " + match.Count + "); nothing written");
                return;
            }
            Console.WriteLine("-- " + match[0].Model.Name + (noWrite ? " (read only)" : " (read + write-readback-restore)"));
            GenericCheck(match[0], reg, !noWrite);
        }
    }

    /// <summary>Runs f on the device worker when a registry is given (live), directly otherwise (demo).</summary>
    static T On<T>(DeviceRegistry reg, IDevice d, Func<T> f) { return reg != null ? reg.Run(d, f).Result : f(); }
    static void On(DeviceRegistry reg, IDevice d, Action a) { On<bool>(reg, d, () => { a(); return true; }); }

    static string Try<T>(Func<T> f)
    {
        try { return Convert.ToString(f()); }
        catch (AggregateException ex) { return "error: " + ex.InnerException.Message; }
        catch (Exception ex) { return "error: " + ex.Message; }
    }

    static void GenericCheck(IDevice d, DeviceRegistry reg, bool write)
    {
        // read everything
        var b = d.Cap<IBattery>(); if (b != null) Console.WriteLine("    battery     : " + Try(() => On(reg, d, () => b.ReadBattery())));
        var fw = d.Cap<IFirmwareInfo>(); if (fw != null) Console.WriteLine("    firmware    : " + Try(() => On(reg, d, () => fw.ReadFirmware())));
        var mic = d.Cap<IMicState>(); if (mic != null) Console.WriteLine("    mic muted   : " + Try(() => On(reg, d, () => mic.ReadMicMuted())));
        var cm = d.Cap<IChatMix>(); if (cm != null) Console.WriteLine("    chat-mix    : " + Try(() => On(reg, d, () => cm.ReadChatMix())));
        var zl = d.Cap<IZoneLighting>(); if (zl != null) Console.WriteLine("    lighting    : zones " + string.Join("/", zl.Zones) + " = " + Try(() => On(reg, d, () => zl.ReadZones())) + " (writes not tested: " + (zl.LightingReadable ? "restore needs onboard state" : "not readable") + ")");
        var ze = d.Cap<IZoneEffects>(); if (ze != null) Console.WriteLine("    effects     : " + string.Join(",", ze.EffectNames) + "; last " + ze.LastSet + " (write-only: not written)");
        var pk = d.Cap<IPerKeyEffects>();
        if (pk != null)
        {
            Console.WriteLine("    profile     : " + Try(() => On(reg, d, () => pk.ReadProfile())) + "; logo " + Try(() => On(reg, d, () => pk.ReadLogo())));
            var p = On(reg, d, () => pk.ReadProfile());
            if (p.Known) Console.WriteLine("    profile {0}   : {1} (profile memory: not written)", p.Value, Try(() => On(reg, d, () => pk.DescribeProfile(p.Value))));
        }
        var st = d.Cap<ISidetone>(); if (st != null) Console.WriteLine("    sidetone    : " + (st.SidetoneReadable ? Try(() => On(reg, d, () => st.ReadSidetone())) : "write-only (" + st.SidetoneSteps + " steps)"));
        var ao = d.Cap<IAutoOff>(); if (ao != null) Console.WriteLine("    auto-off    : " + (ao.AutoOffReadable ? Try(() => On(reg, d, () => ao.ReadAutoOff())) : "write-only") + " choices " + string.Join(",", ao.AutoOffChoices));
        var dpi = d.Cap<IDpi>(); if (dpi != null) Console.WriteLine("    DPI         : " + Try(() => On(reg, d, () => dpi.ReadDpi())));
        var rr = d.Cap<IReportRate>(); if (rr != null) Console.WriteLine("    rate (us)   : " + Try(() => On(reg, d, () => rr.ReadRateUs())) + " choices " + Try(() => string.Join(",", On(reg, d, () => rr.ReadRateChoicesUs()))));
        var ob = d.Cap<IOnboardProfiles>(); if (ob != null) Console.WriteLine("    onboard mode: " + Try(() => On(reg, d, () => ob.ReadOnboardMode())) + " profile " + Try(() => On(reg, d, () => ob.ReadActiveProfile())));
        var br = d.Cap<IBrightness>(); if (br != null) Console.WriteLine("    brightness  : " + Try(() => On(reg, d, () => br.ReadBrightness())) + " (" + br.MinBrightness + "-" + br.MaxBrightness + ")");
        var snapCap = d.Cap<IStateSnapshot>();
        StateSnapshot recorded = null;
        if (snapCap != null)
        {
            try { recorded = On(reg, d, () => snapCap.CaptureState()); }
            catch (Exception ex) { Console.WriteLine("    state       : error " + Inner(ex)); }
            Console.WriteLine("    state       : " + (recorded == null ? "not recorded" : recorded.Text + (recorded.Complete ? "" : " (INCOMPLETE)")));
        }
        if (!write) return;
        if (snapCap != null && (recorded == null || !recorded.Complete))
        {
            Console.WriteLine("    writes SKIPPED: the device state could not be recorded completely, so it could not be restored");
            return;
        }

        // record -> write -> read back -> restore -> verify, one capability at a time
        Reading<bool> onboardBefore = ob != null ? Safe(() => On(reg, d, () => ob.ReadOnboardMode())) : Reading<bool>.Unknown("n/a");
        if (st != null && st.SidetoneReadable)
            RoundTrip(d.Model.Name + " sidetone %", () => On(reg, d, () => st.ReadSidetone()),
                o => st.SidetoneSteps <= 2 ? (o == 0 ? 100 : 0) : (o >= 50 ? o - 10 : o + 10),
                v => On(reg, d, () => st.SetSidetone(v)), (w, g) => st.SidetoneSteps <= 2 ? (w == 0) == (g == 0) : Math.Abs(w - g) <= 1);
        if (ao != null && ao.AutoOffReadable)
            RoundTrip(d.Model.Name + " auto-off min", () => On(reg, d, () => ao.ReadAutoOff()),
                o => ao.AutoOffChoices.Where(c => c != o && c != 0).DefaultIfEmpty(ao.AutoOffChoices.First(c => c != o)).First(),
                v => On(reg, d, () => ao.SetAutoOff(v)), (w, g) => w == g);
        if (dpi != null)
        {
            var choices = Safe(() => On(reg, d, () => dpi.ReadDpiChoices()));
            if (choices != null && choices.Length > 1)
                RoundTrip(d.Model.Name + " DPI", () => On(reg, d, () => dpi.ReadDpi()),
                    o => { int i = Array.IndexOf(choices, o); return i > 0 ? choices[i - 1] : choices[Math.Min(1, choices.Length - 1)]; },
                    v => On(reg, d, () => dpi.SetDpi(v)), (w, g) => w == g);
        }
        if (rr != null)
        {
            var choices = Safe(() => On(reg, d, () => rr.ReadRateChoicesUs()));
            if (choices != null && choices.Length > 1)
                RoundTrip(d.Model.Name + " report interval us", () => On(reg, d, () => rr.ReadRateUs()),
                    o => choices.First(c => c != o),
                    v => On(reg, d, () => rr.SetRateUs(v, true)), (w, g) => w == g);
        }
        if (ob != null)
        {
            var now = Safe(() => On(reg, d, () => ob.ReadOnboardMode()));
            if (onboardBefore.Known && now.Known && now.Value != onboardBefore.Value)
            {
                On(reg, d, () => ob.SetOnboardMode(onboardBefore.Value));
                var back = Safe(() => On(reg, d, () => ob.ReadOnboardMode()));
                Console.WriteLine("    onboard mode: before {0}, after rate test {1}, restored {2}", onboardBefore.Value, now.Value, back);
                Check(back.Known && back.Value == onboardBefore.Value, d.Model.Name + " onboard mode restored to " + onboardBefore.Value);
            }
            else if (onboardBefore.Known)
                RoundTrip(d.Model.Name + " onboard mode (RAM state, 0/1)", () => { var r = On(reg, d, () => ob.ReadOnboardMode()); return r.Known ? Reading<int>.Of(r.Value ? 1 : 0) : Reading<int>.Unknown(r.Why); },
                    o => 1 - o, v => On(reg, d, () => ob.SetOnboardMode(v == 1)), (w, g) => w == g);
        }
        if (br != null)
            RoundTrip(d.Model.Name + " brightness", () => On(reg, d, () => br.ReadBrightness()),
                o => o < br.MaxBrightness ? o + 1 : o - 1, v => On(reg, d, () => br.SetBrightness(v)), (w, g) => w == g);

        // whole recorded state (headsets: sidetone, auto-off, control mode ...) put back as recorded, then compared
        if (recorded != null)
        {
            string after;
            try
            {
                On(reg, d, () => snapCap.RestoreState(recorded));
                var again = On(reg, d, () => snapCap.CaptureState());
                after = again.Text + (again.Complete ? "" : " (INCOMPLETE)");
            }
            catch (Exception ex) { after = "error: " + Inner(ex); }
            Console.WriteLine("    state restore: recorded [{0}] -> after restore [{1}]", recorded.Text, after);
            Check(after == recorded.Text, d.Model.Name + " recorded device state restored");
        }
    }

    static T Safe<T>(Func<T> f) { try { return f(); } catch { return default(T); } }
    static Reading<bool> Safe(Func<Reading<bool>> f) { try { return f(); } catch (Exception ex) { return Reading<bool>.Unknown(ex.Message); } }

    /// <summary>Record the original (skip when unknown), write a different value, read back, restore, verify the restore.</summary>
    static void RoundTrip(string what, Func<Reading<int>> read, Func<int, int> pick, Action<int> set, Func<int, int, bool> same)
    {
        Reading<int> orig;
        try { orig = read(); } catch (Exception ex) { orig = Reading<int>.Unknown(Inner(ex)); }
        if (!orig.Known) { Console.WriteLine("    {0}: original unreadable ({1}) - NOT written", what, orig.Why); return; }
        int test = pick(orig.Value);
        string after = "?", restored = "?";
        bool wrote = false, restoredOk = false, readbackOk = false;
        try
        {
            set(test); wrote = true;
            var a = read(); after = a.ToString();
            readbackOk = a.Known && same(test, a.Value);
        }
        catch (Exception ex) { after = "error: " + Inner(ex); }
        finally
        {
            if (wrote || after.StartsWith("error"))
            {
                try
                {
                    set(orig.Value);
                    var r = read(); restored = r.ToString();
                    restoredOk = r.Known && same(orig.Value, r.Value);
                }
                catch (Exception ex) { restored = "error: " + Inner(ex); }
            }
        }
        Console.WriteLine("    {0}: before {1} -> wrote {2} -> read back {3} -> restored {4}", what, orig.Value, test, after, restored);
        Check(wrote && readbackOk, what + " write + read back");
        Check(restoredOk, what + " restored to " + orig.Value);
    }

    static string Inner(Exception ex) { var a = ex as AggregateException; return a != null && a.InnerException != null ? a.InnerException.Message : ex.Message; }
}
