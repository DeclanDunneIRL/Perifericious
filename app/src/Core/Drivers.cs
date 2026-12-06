// Core\Drivers.cs - the driver plug-in contract (C# 5).
//   A driver = one protocol family, one file under src\Drivers\. It is found by reflection (public, non-abstract, implements
//   IDeviceDriver, public parameterless constructor) - adding a protocol never touches a central list or the UI.
//   Detect() is PASSIVE: it may only look at the DeviceSnapshot (HID enumeration: VID/PID/interface/usage/report lengths/product
//   string; Bluetooth property store). It never opens a handle for writing and never sends a report.
//   Open() may send documented read / ping requests to the exact device of the candidate, and returns null or throws
//   DeviceException("<reason the UI can show>") when the device is absent or asleep.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Perifericious
{
    public interface IDeviceDriver
    {
        /// <summary>Stable family id, also the "driver" value of its model packs ("corsair-bragi").</summary>
        string Id { get; }
        string DisplayName { get; }
        /// <summary>When two drivers claim the same HID collection the higher priority wins (and the conflict is logged).
        /// Vendor-specific protocol drivers use 100, generic/multi-vendor drivers 50, catch-alls 10, demo 0.</summary>
        int Priority { get; }
        /// <summary>Catalog: built-in models plus valid model packs (local packs are marked Untested).</summary>
        IEnumerable<SupportedModel> Models { get; }
        IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present);
        IDevice Open(DeviceCandidate c);
    }

    /// <summary>Optional: a candidate that can hold several devices (a Logitech receiver with up to 6 mice).</summary>
    public interface IMultiDeviceDriver : IDeviceDriver
    {
        /// <summary>Opens the devices behind the candidate that are not open yet (keys in alreadyOpen are skipped).
        /// Throws DeviceException with a reason when none answers and nothing is open.</summary>
        IList<IDevice> OpenAll(DeviceCandidate c, ICollection<string> alreadyOpen);
    }

    /// <summary>Marker: the driver reads model packs (devices\<Id>\*.json). Packs naming a driver without it are rejected with a reason.</summary>
    public interface IUsesModelPacks { }

    /// <summary>Optional: an in-memory stand-in for one catalog model, used by --demo / screenshots / driverkit. It must not touch
    /// any hardware. The returned device should hand out the same capabilities (and limits) the real driver would for this model.</summary>
    public interface IDemoSource
    {
        IDevice CreateDemo(SupportedModel model, string key);
    }

    /// <summary>Optional marker: devices of this driver are listed on the compact Bluetooth page instead of getting their own page.</summary>
    public interface IListsOnBluetoothPage { }

    /// <summary>Set by DeviceRegistry while a driver's Detect runs on this thread. Transports can check it to refuse I/O
    /// (Detect must be passive); driverkit also checks Detect's IL for transport calls.</summary>
    public static class DetectPhase
    {
        [ThreadStatic] static bool active;
        public static bool Active { get { return active; } }
        public static void Enter() { active = true; }
        public static void Exit() { active = false; }
    }

    /// <summary>Optional: frame vectors for tests\driverkit.cs dry-run. Encode must be pure (no device, no I/O);
    /// Expected comes from the reference source named in Source, never from running the encoder.</summary>
    public interface IFrameVectors
    {
        IEnumerable<FrameVector> FrameVectors();
    }

    public sealed class FrameVector
    {
        public string Name;            // "VOID WIRELESS v2 sidetone 20 %"
        public string Source;          // file/function the expected bytes were taken from
        public string[] Expected;      // one hex string per frame ("02 09 01 47 00 C8"); bytes after it must be zero
        public int FrameLength;        // exact length of every frame, 0 = any
        public Func<IList<byte[]>> Encode;

        public static FrameVector Of(string name, string source, int frameLength, Func<IList<byte[]>> encode, params string[] expected)
        {
            return new FrameVector { Name = name, Source = source, FrameLength = frameLength, Encode = encode, Expected = expected };
        }

        /// <summary>Runs the encoder and compares; null = match, else a short reason with the first difference.</summary>
        public string Verify()
        {
            IList<byte[]> got;
            try { got = Encode(); }
            catch (Exception ex) { return "encoder threw " + ex.GetType().Name + ": " + ex.Message; }
            if (got == null) return "encoder returned nothing";
            if (got.Count != Expected.Length) return "expected " + Expected.Length + " frame(s), got " + got.Count;
            for (int f = 0; f < got.Count; f++)
            {
                var g = got[f];
                var e = ParseHex(Expected[f]);
                if (g == null) return "frame " + f + " is null";
                if (FrameLength > 0 && g.Length != FrameLength) return "frame " + f + " is " + g.Length + " bytes, expected " + FrameLength;
                if (g.Length < e.Length) return "frame " + f + " is " + g.Length + " bytes, shorter than the expected " + e.Length;
                for (int i = 0; i < g.Length; i++)
                {
                    int want = i < e.Length ? e[i] : 0;
                    if (g[i] != want)
                        return string.Format("frame {0} byte {1}: got {2:X2}, expected {3:X2} (got {4})", f, i, g[i], want, Hex(g, Math.Max(e.Length, i + 1)));
                }
            }
            return null;
        }

        public static byte[] ParseHex(string s)
        {
            var parts = (s ?? "").Split(new[] { ' ', ',', '-' }, StringSplitOptions.RemoveEmptyEntries);
            var b = new byte[parts.Length];
            for (int i = 0; i < parts.Length; i++) b[i] = Convert.ToByte(parts[i], 16);
            return b;
        }

        public static string Hex(byte[] b, int n)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < n && i < b.Length; i++) { if (i > 0) sb.Append(' '); sb.Append(b[i].ToString("X2")); }
            return sb.ToString();
        }
    }

    /// <summary>Something a driver found during the passive pass. Opening it is the registry's decision.</summary>
    public sealed class DeviceCandidate
    {
        public IDeviceDriver Driver;          // set by the registry
        /// <summary>Physical identity within the driver ("hid#vid_1b1c&amp;pid_2a08&amp;mi_04#..."). Stable while plugged in.</summary>
        public string Key;
        /// <summary>User-facing label, e.g. "VOID WIRELESS v2 receiver (1B1C:2A08)".</summary>
        public string Label;
        /// <summary>Best passive guess (null when only Open can tell, e.g. a shared receiver).</summary>
        public SupportedModel Model;
        public DeviceKind Kind;
        public int Vid, Pid;
        /// <summary>HID collections this candidate claims (conflict detection). Empty for non-HID candidates.</summary>
        public List<HidInfo> Interfaces = new List<HidInfo>();
        /// <summary>Driver-private data from Detect for Open.</summary>
        public object Tag;
        /// <summary>Set by IMultiDeviceDriver.OpenAll when some devices behind the candidate did not answer ("G502 is asleep");
        /// the registry keeps retrying while it is non-null.</summary>
        public string Waiting;
        public override string ToString() { return (Driver != null ? Driver.Id + ": " : "") + (Label ?? Key); }
    }

    /// <summary>One HID collection seen by the snapshot (path parsed, caps described on demand).</summary>
    public sealed class HidEntry
    {
        public string Path;
        public int Vid, Pid;
        public int Interface = -1;            // "&amp;mi_XX", -1 when the device has a single interface
        HidInfo info; bool described;
        readonly object sync = new object();
        public HidEntry(string path) { Path = path; Vid = UsbIds.Vid(path); Pid = UsbIds.Pid(path); Interface = UsbIds.Interface(path); }
        /// <summary>Usage page, report lengths, product string (zero-access open, cached). Null when it vanished.</summary>
        public HidInfo Info { get { lock (sync) { if (!described) { described = true; try { info = Hid.Describe(Path); } catch { info = null; } } return info; } } }
    }

    /// <summary>A single, passive enumeration of what is plugged in, shared by every driver's Detect pass.
    /// HID paths are enumerated once; caps are described lazily per vendor so unrelated devices are never touched.</summary>
    public sealed class DeviceSnapshot
    {
        readonly List<HidEntry> hid;
        readonly Dictionary<string, object> shared = new Dictionary<string, object>();
        public readonly DateTime TakenUtc = DateTime.UtcNow;

        DeviceSnapshot(List<HidEntry> entries) { hid = entries; }

        public static DeviceSnapshot Take()
        {
            List<string> paths;
            try { paths = Hid.EnumeratePaths(); } catch { paths = new List<string>(); }
            return new DeviceSnapshot(paths.Select(p => new HidEntry(p)).ToList());
        }

        /// <summary>For tests: a snapshot of synthetic collections (Info pre-filled, nothing is enumerated).</summary>
        public static DeviceSnapshot FromInfos(IEnumerable<HidInfo> infos)
        {
            var l = new List<HidEntry>();
            foreach (var i in infos)
            {
                var e = new HidEntry(i.Path);
                typeof(HidEntry).GetField("info", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(e, i);
                typeof(HidEntry).GetField("described", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(e, true);
                l.Add(e);
            }
            return new DeviceSnapshot(l);
        }

        /// <summary>Every HID collection path (nothing described).</summary>
        public IList<HidEntry> AllHid { get { return hid.AsReadOnly(); } }

        /// <summary>Described collections of one vendor ID (optionally one PID). Vanished collections are left out.</summary>
        public List<HidInfo> HidOf(int vid, int pid = -1)
        {
            return hid.Where(e => e.Vid == vid && (pid < 0 || e.Pid == pid)).Select(e => e.Info).Where(i => i != null).ToList();
        }

        /// <summary>Per-snapshot cache for other passive enumerations (e.g. "bluetooth"), produced at most once per snapshot.</summary>
        public T Shared<T>(string key, Func<T> produce)
        {
            lock (shared)
            {
                object o;
                if (!shared.TryGetValue(key, out o)) { o = produce(); shared[key] = o; }
                return (T)o;
            }
        }
    }

    /// <summary>VID / PID / interface parsing of Windows device paths.</summary>
    public static class UsbIds
    {
        static readonly Regex VidRx = new Regex(@"vid_([0-9a-f]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex PidRx = new Regex(@"pid_([0-9a-f]{4})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static readonly Regex MiRx = new Regex(@"&mi_([0-9a-f]{2})", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        static int Hex(Regex r, string p) { if (p == null) return -1; var m = r.Match(p); return m.Success ? int.Parse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture) : -1; }
        public static int Vid(string path) { return Hex(VidRx, path); }
        public static int Pid(string path) { return Hex(PidRx, path); }
        public static int Interface(string path) { return Hex(MiRx, path); }
        public static string Format(int vid, int pid) { return vid.ToString("X4") + ":" + pid.ToString("X4"); }
    }

    /// <summary>Finds the drivers (reflection over this assembly, once) and wires the model packs to them.</summary>
    public static class DriverCatalog
    {
        static readonly object sync = new object();
        static List<IDeviceDriver> drivers;
        static readonly List<string> problems = new List<string>();

        /// <summary>Every driver, highest priority first. The first access reflects over the assembly (a few ms); call
        /// WarmUp() at startup to do it off the UI thread.</summary>
        public static IList<IDeviceDriver> Drivers
        {
            get
            {
                lock (sync)
                {
                    if (drivers == null) drivers = Discover();
                    return drivers.AsReadOnly();
                }
            }
        }

        /// <summary>Drivers that failed to load ("DemoDriver: constructor threw ..."). Never fatal.</summary>
        public static IList<string> Problems { get { var _ = Drivers; lock (sync) return problems.ToList(); } }

        public static void WarmUp() { System.Threading.Tasks.Task.Run(() => { try { var _ = AllModels.Count(); } catch { } }); }

        public static IDeviceDriver Find(string id) { return Drivers.FirstOrDefault(d => d.Id == id); }

        /// <summary>The whole catalog (every driver's models). Bad drivers are skipped.</summary>
        public static IEnumerable<SupportedModel> AllModels
        {
            get
            {
                var all = new List<SupportedModel>();
                foreach (var d in Drivers)
                {
                    try { all.AddRange(d.Models); }
                    catch (Exception ex) { lock (sync) problems.Add(d.Id + ": model list failed: " + ex.Message); }
                }
                return all;
            }
        }

        /// <summary>Discovers drivers in the given assembly (tests may pass another one).</summary>
        public static List<IDeviceDriver> Discover(Assembly asm = null)
        {
            asm = asm ?? Assembly.GetExecutingAssembly();
            var list = new List<IDeviceDriver>();
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }
            foreach (var t in types)
            {
                if (!t.IsClass || t.IsAbstract || !typeof(IDeviceDriver).IsAssignableFrom(t)) continue;
                if (!t.IsPublic)
                {
                    // nested non-public types are test fakes; a top-level driver that is not public is a mistake worth showing
                    if (!t.IsNested) lock (sync) problems.Add(t.Name + ": not registered (a driver class must be public)");
                    continue;
                }
                if (t.GetConstructor(Type.EmptyTypes) == null)
                {
                    lock (sync) problems.Add(t.Name + ": not registered (a driver needs a public parameterless constructor)");
                    continue;
                }
                try { list.Add((IDeviceDriver)Activator.CreateInstance(t)); }
                catch (Exception ex) { lock (sync) problems.Add(t.Name + ": " + (ex.InnerException ?? ex).Message); }
            }
            var dup = list.GroupBy(d => d.Id).Where(g => g.Count() > 1).ToList();
            foreach (var g in dup)
            {
                lock (sync) problems.Add("two drivers use the id \"" + g.Key + "\"; only " + g.First().GetType().Name + " is used");
                foreach (var extra in g.Skip(1)) list.Remove(extra);
            }
            list = list.OrderByDescending(d => d.Priority).ThenBy(d => d.Id, StringComparer.Ordinal).ToList();
            try { ModelPacks.RejectUnknownDrivers(list.Where(d => d is IUsesModelPacks).Select(d => d.Id).ToList(), list.Select(d => d.Id).ToList()); } catch { }
            return list;
        }
    }
}
