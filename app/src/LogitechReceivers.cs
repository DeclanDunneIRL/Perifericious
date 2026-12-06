// LogitechReceivers.cs - Logitech HID++ plumbing shared by LogitechMouse: receiver table, mouse catalog,
// passive interface discovery, and the HID++ request/reply transport. C# 5 / .NET Framework 4.x. Uses Hid.cs.
//
// Sources (pwr-Solaar/Solaar @ e7304c4, libratbag/libratbag @ 1aec93b):
//   Solaar lib/logitech_receiver/base_usb.py      KNOWN_RECEIVERS (Bolt / Unifying / Nano / LIGHTSPEED product IDs)
//   Solaar lib/logitech_receiver/base.py          write() short/long framing, request() reply matching (incl. devnumber ^ 0xFF),
//                                                 0x8F HID++1.0 and 0xFF HID++2.0 error replies, ping(), get_unknown_logitech_device_info()
//                                                 (receiverless USB HID++ range 0xC07D-0xC094)
//   Solaar lib/logitech_receiver/receiver.py      device_pairing_information(): register 0x2B5 sub 0x20+n-1 (Unifying/LIGHTSPEED/Nano:
//                                                 wpid = [3..4], kind = [7] & 0x0F), Bolt sub 0x50+n (wpid = [3],[2], kind = [1] & 0x0F)
//   Solaar lib/logitech_receiver/hidpp10.py       read_register(): request id 0x8100 | (reg & 0x2FF)  -> 0x83B5 for 0x2B5
//   Solaar lib/logitech_receiver/hidpp10_constants.py  DEVICE_KIND (2 mouse, 8 trackball, 9 touchpad), ErrorCode
//   Solaar lib/logitech_receiver/descriptors.py   wpid / usbid of mice;  Solaar docs/devices/*.txt  real feature dumps per mouse
//   libratbag data/devices/logitech-*.device      which HID++ 2.0 mice exist (DeviceMatch usb:046d:xxxx)
// The mouse catalog is data: devices\logitech-hidpp\*.json model packs (wpids, USB PIDs, feature dumps), validated by FromPack().
// Windows framing: each HID++ report ID is its own HID collection on usage page 0xFF00: usage 0x01 = short report 0x10 (7 bytes),
// usage 0x02 = long report 0x11 (20 bytes). Receivers and wired mice look the same; some wired mice only expose the long one.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Perifericious
{
    public enum LogitechLinkKind { Lightspeed, Unifying, Bolt, Nano, Wired }

    /// <summary>One known Logitech receiver product (Solaar base_usb.py KNOWN_RECEIVERS).</summary>
    public sealed class LogitechReceiverInfo
    {
        public int Pid;
        public LogitechLinkKind Kind;
        public int MaxDevices;          // slots probed (device index 1..MaxDevices)
        public string Name { get { return LogitechReceivers.KindName(Kind) + " receiver"; } }
        public override string ToString() { return string.Format("{0} 046D:{1:X4}", Name, Pid); }
    }

    /// <summary>Catalog entry for one Logitech mouse (wireless wpid and/or USB product ID).</summary>
    public sealed class LogitechMouseModel
    {
        public string Name;
        public int[] Wpids;             // wireless product IDs reported by the receiver (0x4xxx LIGHTSPEED/Unifying, 0xBxxx Bolt)
        public int[] UsbPids;           // USB product IDs when connected by cable
        public int[] Features;          // HID++ 2.0 feature IDs seen in a real dump (Solaar docs/devices), null if only libratbag lists it
        public bool LightingAllowed = true; // pack "lighting": false hides 0x8070/0x8071 on mice without user-visible LEDs (libratbag Leds=0)
        public bool VerifiedOnHardware; // tested by this project
        public string Source;
        public SupportedModel Info;     // catalog entry built from the model pack
        public string Capabilities { get { return LogitechReceivers.DescribeFeatures(Features); } }
        public override string ToString() { return "Logitech " + Name; }
    }

    /// <summary>One HID++ capable USB interface: a receiver or a directly connected (wired) mouse.</summary>
    public sealed class HidppInterface
    {
        public int Pid;
        public string Key;                     // stable per physical interface (path without collection suffix)
        public HidInfo Short, Long;            // Short may be null (long-only wired devices)
        public LogitechReceiverInfo Receiver;  // null = wired / receiverless device (device index 0xFF)
        public bool IsReceiver { get { return Receiver != null; } }
        public string ConnectionName
        {
            get { return Receiver != null ? Receiver.Name : "USB cable"; }
        }
        public override string ToString() { return string.Format("{0} 046D:{1:X4}{2}", ConnectionName, Pid, Short == null ? " (long only)" : ""); }
    }

    /// <summary>HID++ error reply turned into a user-facing DeviceException. Code is the raw error byte.</summary>
    public sealed class HidppException : DeviceException
    {
        public readonly int Code;
        public readonly bool Hidpp10;   // true = 0x8F reply (usually from the receiver), false = 0xFF feature error from the device
        public HidppException(string msg, int code, bool hidpp10) : base(msg) { Code = code; Hidpp10 = hidpp10; }
    }

    /// <summary>A HID++ request/reply channel to one interface. b3 is the full third header byte (function nibble | swId,
    /// or the register address for HID++ 1.0 register requests). Returns the reply bytes after the 4-byte header,
    /// null on timeout; throws HidppException on an error reply, DeviceException if the interface is gone.</summary>
    internal interface IHidppLink
    {
        byte[] Request(int devIdx, int b2, int b3, byte[] prms, int timeoutMs, bool matchFirstParam, out int hidpp10Error);
        bool HasShort { get; }
        void AddRef();
        void Release();
    }

    public static class LogitechReceivers
    {
        public const int Vid = 0x046D;

        static LogitechReceiverInfo R(int pid, LogitechLinkKind k, int max) { return new LogitechReceiverInfo { Pid = pid, Kind = k, MaxDevices = max }; }

        /// <summary>Solaar base_usb.py KNOWN_RECEIVERS (Logitech VID only; the 27 MHz EX100 C517 and Lenovo 17EF:6042 are left out).</summary>
        public static readonly LogitechReceiverInfo[] Known =
        {
            R(0xC548, LogitechLinkKind.Bolt, 6),
            R(0xC52B, LogitechLinkKind.Unifying, 6), R(0xC532, LogitechLinkKind.Unifying, 6),
            R(0xC52F, LogitechLinkKind.Nano, 6), R(0xC518, LogitechLinkKind.Nano, 6), R(0xC51A, LogitechLinkKind.Nano, 6),
            R(0xC51B, LogitechLinkKind.Nano, 6), R(0xC521, LogitechLinkKind.Nano, 6), R(0xC525, LogitechLinkKind.Nano, 6),
            R(0xC526, LogitechLinkKind.Nano, 6), R(0xC52E, LogitechLinkKind.Nano, 6), R(0xC531, LogitechLinkKind.Nano, 6),
            R(0xC534, LogitechLinkKind.Nano, 2), R(0xC535, LogitechLinkKind.Nano, 6), R(0xC537, LogitechLinkKind.Nano, 6),
            R(0xC539, LogitechLinkKind.Lightspeed, 6), R(0xC53A, LogitechLinkKind.Lightspeed, 6), R(0xC53D, LogitechLinkKind.Lightspeed, 6),
            R(0xC53F, LogitechLinkKind.Lightspeed, 6), R(0xC541, LogitechLinkKind.Lightspeed, 6), R(0xC545, LogitechLinkKind.Lightspeed, 6),
            R(0xC547, LogitechLinkKind.Lightspeed, 6), R(0xC54D, LogitechLinkKind.Lightspeed, 6),
        };

        public static LogitechReceiverInfo FindReceiver(int pid) { return Known.FirstOrDefault(r => r.Pid == pid); }

        public static string KindName(LogitechLinkKind k)
        {
            switch (k)
            {
                case LogitechLinkKind.Lightspeed: return "LIGHTSPEED";
                case LogitechLinkKind.Unifying: return "Unifying";
                case LogitechLinkKind.Bolt: return "Bolt";
                case LogitechLinkKind.Nano: return "Nano";
                default: return "USB";
            }
        }

        // ------------------------------------------------------------------ catalog

        /// <summary>Driver / model-pack family id.</summary>
        public const string DriverId = "logitech-hidpp";
        public static readonly string[] PackKeys = { "wpids", "usb_pids", "features", "lighting" };

        /// <summary>HID++ 2.0 feature IDs a pack may list (they only describe the model; capabilities are probed at run time).</summary>
        public static readonly int[] DescribedFeatures = { 0x1000, 0x1001, 0x1004, 0x2201, 0x2202, 0x8060, 0x8061, 0x8070, 0x8071, 0x8100 };

        static readonly object catalogSync = new object();
        static List<LogitechMouseModel> catalog;

        /// <summary>Every Logitech HID++ 2.0 mouse known from the sources: model packs devices\logitech-hidpp\*.json (built-in,
        /// then local). Only the G305 is verified on hardware. A model reusing an earlier wpid / USB PID is rejected.</summary>
        public static List<LogitechMouseModel> Catalog
        {
            get
            {
                lock (catalogSync)
                {
                    if (catalog != null) return catalog;
                    var l = new List<LogitechMouseModel>();
                    var wp = new Dictionary<int, string>(); var up = new Dictionary<int, string>();
                    foreach (var m in ModelPacks.Parse(DriverId, FromPack))
                    {
                        string clash = null;
                        foreach (var w in m.Wpids) if (wp.ContainsKey(w)) { clash = string.Format("wpid 0x{0:X4} is already used by {1}", w, wp[w]); break; }
                        if (clash == null) foreach (var u in m.UsbPids) if (up.ContainsKey(u)) { clash = string.Format("USB PID 0x{0:X4} is already used by {1}", u, up[u]); break; }
                        if (clash != null)
                        {
                            var e = ModelPacks.For(DriverId).FirstOrDefault(x => x.File == m.Info.PackFile && x.Name == m.Name);
                            if (e != null) ModelPacks.Reject(e, clash);
                            continue;
                        }
                        foreach (var w in m.Wpids) wp[w] = m.Name;
                        foreach (var u in m.UsbPids) up[u] = m.Name;
                        l.Add(m);
                    }
                    catalog = l;
                    return catalog;
                }
            }
        }

        /// <summary>Validates one pack entry (wpids, usb_pids, features) and builds the catalog row.</summary>
        public static LogitechMouseModel FromPack(PackEntry e)
        {
            e.AllowOnly(PackKeys);
            var info = e.NewModel(DeviceKind.Mouse, DriverId);
            if (info.Vid != Vid) throw new PackException("\"vid\" must be 0x046D (Logitech) for the logitech-hidpp driver");
            if (info.Kind != DeviceKind.Mouse) throw new PackException("the logitech-hidpp driver only drives mice");
            var wpids = e.Ints("wpids") ?? new int[0];
            var usb = e.Ints("usb_pids") ?? new int[0];
            if (wpids.Length == 0 && usb.Length == 0) throw new PackException("needs \"wpids\" (wireless) or \"usb_pids\" (cable)");
            foreach (var w in wpids) if (w <= 0 || w > 0xFFFF) throw new PackException(string.Format("wpid 0x{0:X} is out of range", w));
            foreach (var u in usb)
            {
                if ((u & 0xF000) != 0xC000) throw new PackException(string.Format("USB PID 0x{0:X4} is not a Logitech HID++ mouse ID (0xCxxx)", u));
                if (FindReceiver(u) != null) throw new PackException(string.Format("USB PID 0x{0:X4} is a receiver, not a mouse", u));
            }
            var feats = e.Ints("features");
            if (feats != null) foreach (var f in feats) if (!DescribedFeatures.Contains(f)) throw new PackException(string.Format("feature 0x{0:X4} is not one this driver knows", f));
            var m = new LogitechMouseModel { Name = info.Name, Wpids = wpids.Distinct().ToArray(), UsbPids = usb.Distinct().ToArray(), Features = feats,
                                             VerifiedOnHardware = info.VerifiedOnHardware, Source = info.Source, Info = info };
            // "lighting": false - the firmware lists a LED feature but the mouse has no user-visible LEDs (libratbag Leds=0,
            // Solaar marks the feature internal/hidden): no lighting card, nothing is ever written to it.
            m.LightingAllowed = e.Bool("lighting", true);
            if (!m.LightingAllowed && feats != null) feats = feats.Where(x => x != 0x8070 && x != 0x8071).ToArray();
            info.Pids = m.UsbPids.Concat(m.Wpids).ToArray();
            info.Wpids = m.Wpids;
            if (string.IsNullOrEmpty(info.Capabilities)) info.Capabilities = DescribeFeatures(feats);
            info.Protocol = m;
            return m;
        }

        public static LogitechMouseModel FindByWpid(int wpid) { return wpid == 0 ? null : Catalog.FirstOrDefault(m => m.Wpids.Contains(wpid)); }
        public static LogitechMouseModel FindByUsbPid(int pid) { return Catalog.FirstOrDefault(m => m.UsbPids.Contains(pid)); }

        public static string DescribeFeatures(int[] f)
        {
            if (f == null) return "DPI, report rate, onboard profiles (libratbag hidpp20; probed at run time)";
            var p = new List<string>();
            if (f.Contains(0x2202)) p.Add("DPI (0x2202 extended)"); else if (f.Contains(0x2201)) p.Add("DPI");
            if (f.Contains(0x8061)) p.Add("report rate up to 8000 Hz (0x8061)"); else if (f.Contains(0x8060)) p.Add("report rate");
            if (f.Contains(0x8100)) p.Add("onboard profile mode");
            if (f.Contains(0x1004)) p.Add("battery (unified)"); else if (f.Contains(0x1001)) p.Add("battery (voltage)"); else if (f.Contains(0x1000)) p.Add("battery");
            if (f.Contains(0x8070) || f.Contains(0x8071)) p.Add("LED static colour (" + (f.Contains(0x8070) ? "0x8070" : "0x8071") + ", untested)");
            return string.Join(", ", p);
        }

        /// <summary>Catalog as SupportedModel entries. Pids = USB product IDs followed by wireless wpids (wpids are what the receiver
        /// reports, not USB IDs). The last entry is the generic "any HID++ 2.0 mouse on a known receiver" with the receiver PIDs.</summary>
        public static IEnumerable<SupportedModel> Models
        {
            get
            {
                foreach (var m in Catalog) yield return m.Info;
                yield return new SupportedModel
                {
                    Vendor = "Logitech", Name = "Other HID++ 2.0 mice (LIGHTSPEED / Unifying / Bolt / Nano receiver)", Kind = DeviceKind.Mouse, Vid = Vid,
                    Pids = Known.Select(r => r.Pid).ToArray(), Module = "logitech-hidpp", VerifiedOnHardware = false,
                    Capabilities = "whatever the mouse reports: DPI 0x2201/0x2202, report rate 0x8060/0x8061, battery 0x1000/0x1001/0x1004",
                    Source = "Solaar lib/logitech_receiver/base_usb.py", Driver = DriverId,
                    Notes = "Any HID++ 2.0 mouse paired to a known receiver works through run-time feature discovery, even if it is not listed."
                };
            }
        }

        // ------------------------------------------------------------------ passive discovery

        static readonly Regex ColRx = new Regex("&col[0-9a-f]{2}", RegexOptions.Compiled);
        static readonly Regex PidRx = new Regex("pid_([0-9a-f]{4})", RegexOptions.Compiled);

        /// <summary>Interface key: the path without the collection number and without the per-collection instance suffix
        /// (\\?\hid#vid_046d&amp;pid_c53f&amp;mi_02&amp;col01#7&amp;35ed03b9&amp;0&amp;0000#{guid} -> hid#vid_046d&amp;pid_c53f&amp;mi_02#7&amp;35ed03b9&amp;0).</summary>
        internal static string InterfaceKey(string path)
        {
            string p = ColRx.Replace(path.ToLowerInvariant(), "");
            var parts = p.Split('#');
            if (parts.Length >= 3)
            {
                string inst = parts[2];
                int amp = inst.LastIndexOf('&');
                if (amp > 0) inst = inst.Substring(0, amp);
                return parts[1] + "#" + inst;
            }
            return p;
        }

        /// <summary>True if a wired PID may be probed: catalog USB IDs, or Solaar's receiverless HID++ mouse range (0xC07D-0xC0FF).
        /// Keyboards (0xC3xx), headsets (0x0Axx) and webcams are never probed.</summary>
        internal static bool IsWiredMouseCandidate(int pid)
        {
            if (FindReceiver(pid) != null) return false;
            if (FindByUsbPid(pid) != null) return true;
            return pid >= 0xC07D && pid <= 0xC0FF;
        }

        /// <summary>HID++ interfaces present right now (known receivers + wired mouse candidates). Enumeration only, nothing is sent.</summary>
        public static List<HidppInterface> EnumerateInterfaces() { return EnumerateInterfaces(Hid.Find("vid_046d")); }

        /// <summary>Same rules over already-described collections (DeviceSnapshot). Pure, no I/O.</summary>
        public static List<HidppInterface> EnumerateInterfaces(IEnumerable<HidInfo> logitechCollections)
        {
            var res = new Dictionary<string, HidppInterface>();
            foreach (var i in logitechCollections)
            {
                if (i.UsagePage != 0xFF00 || (i.Usage != 0x01 && i.Usage != 0x02)) continue;
                var mm = PidRx.Match(i.Path);
                if (!mm.Success) continue;
                int pid = Convert.ToInt32(mm.Groups[1].Value, 16);
                var rec = FindReceiver(pid);
                if (rec == null && !IsWiredMouseCandidate(pid)) continue;
                if (i.Usage == 0x01 && i.InputLen != 7) continue;    // HID++ short = 1 + 6 bytes (Solaar hidapi check_hidpp_short)
                if (i.Usage == 0x02 && i.InputLen != 20) continue;   // HID++ long  = 1 + 19 bytes
                string key = InterfaceKey(i.Path);
                HidppInterface h;
                if (!res.TryGetValue(key, out h)) res[key] = h = new HidppInterface { Pid = pid, Key = key, Receiver = rec };
                if (i.Usage == 0x01) h.Short = i; else h.Long = i;
            }
            return res.Values.Where(h => h.Long != null).OrderBy(h => h.IsReceiver ? 0 : 1).ThenBy(h => h.Key).ToList();
        }

        // ------------------------------------------------------------------ frames (shared by the real link and dry-run tests)

        /// <summary>HID++ frame: [0x10|0x11][devIdx][b2][b3][params...], short = 7 bytes, long = 20 bytes (Solaar base.write).</summary>
        public static byte[] BuildPacket(bool isLong, int devIdx, int b2, int b3, byte[] prms)
        {
            prms = prms ?? new byte[0];
            var pkt = new byte[isLong ? 20 : 7];
            pkt[0] = (byte)(isLong ? 0x11 : 0x10); pkt[1] = (byte)devIdx; pkt[2] = (byte)b2; pkt[3] = (byte)b3;
            Array.Copy(prms, 0, pkt, 4, Math.Min(prms.Length, pkt.Length - 4));
            return pkt;
        }

        /// <summary>Solaar: a request is long when its params do not fit the 3 short-report bytes.</summary>
        public static bool NeedsLong(byte[] prms) { return prms != null && prms.Length > 3; }

        public const int RegReceiverInfo = 0x2B5;

        /// <summary>HID++ 1.0 long-register read request bytes b2,b3 (Solaar hidpp10.read_register: 0x8100 | (reg &amp; 0x2FF)).</summary>
        public static void RegisterReadId(int reg, out int b2, out int b3)
        {
            int id = 0x8100 | (reg & 0x2FF);
            b2 = id >> 8; b3 = id & 0xFF;
        }

        /// <summary>Pairing-info sub-register for slot n (Solaar receiver.py): Bolt 0x50+n, others 0x20+n-1.</summary>
        public static int PairingSubRegister(LogitechLinkKind k, int slot) { return k == LogitechLinkKind.Bolt ? 0x50 + slot : 0x20 + slot - 1; }

        /// <summary>Parses a pairing-info reply (bytes after the 4-byte header, [0] = sub-register). kind is the HID++ 1.0 kind
        /// (hidpp10_constants DEVICE_KIND: 1 keyboard, 2 mouse, 3 numpad, 8 trackball, 9 touchpad).</summary>
        public static void ParsePairing(LogitechLinkKind k, byte[] r, out int wpid, out int kind)
        {
            if (k == LogitechLinkKind.Bolt) { wpid = (r[3] << 8) | r[2]; kind = r[1] & 0x0F; }
            else { wpid = (r[3] << 8) | r[4]; kind = r[7] & 0x0F; }
        }

        public static string Hidpp10KindName(int k)
        {
            switch (k)
            {
                case 1: return "keyboard"; case 2: return "mouse"; case 3: return "numpad"; case 4: return "presenter";
                case 7: return "remote"; case 8: return "trackball"; case 9: return "touchpad"; case 0x0A: return "tablet";
                case 0x0B: return "gamepad"; case 0x0C: return "joystick"; case 0x0D: return "headset";
                default: return "unknown";
            }
        }

        /// <summary>HID++ 2.0 DEVICE_NAME getDeviceType kind (hidpp20_constants DEVICE_KIND).</summary>
        public static string Hidpp20KindName(int k)
        {
            switch (k)
            {
                case 0: return "keyboard"; case 1: return "remote"; case 2: return "numpad"; case 3: return "mouse";
                case 4: return "touchpad"; case 5: return "trackball"; case 6: return "presenter"; case 7: return "receiver";
                default: return "unknown";
            }
        }

        internal static string Hidpp10ErrorText(int e)
        {
            switch (e)
            {
                case 0x04: case 0x09: return "Mouse is asleep or out of range - move it to wake it up";
                case 0x08: return "No mouse paired at this receiver slot";
                case 0x07: return "Receiver is busy - try again";
                default: return string.Format("Receiver rejected the request (HID++ error 0x{0:X2})", e);
            }
        }

        internal static string Hidpp20ErrorText(int e)
        {
            switch (e)
            {
                case 0x02: return "Mouse rejected the value (invalid argument)";
                case 0x03: return "Value is out of range for this mouse";
                case 0x04: return "Mouse reported a hardware error";
                case 0x05: return "Mouse refused the request (it may need host mode / onboard profiles off)";
                case 0x06: return "Mouse does not support this feature";
                case 0x07: return "Mouse does not support this function";
                case 0x08: return "Mouse is busy - try again";
                case 0x09: return "Not supported by this mouse";
                default: return string.Format("Mouse returned error 0x{0:X2}", e);
            }
        }
    }

    /// <summary>Real HID++ link over Hid.cs. Separate read and write handles (a synchronous handle serializes WriteFile behind a
    /// pending ReadFile - verified on the G305 setup). Reference counted: all mice on one receiver share one link; requests are
    /// serialized by a link-wide lock so replies can never be stolen by another mouse's request.</summary>
    internal sealed class HidppLink : IHidppLink
    {
        HidDevice shortW, longW, shortR, longR;
        readonly Queue<byte[]> inbox = new Queue<byte[]>();
        readonly object inboxLock = new object();
        readonly object reqLock = new object();
        volatile bool closed;
        int refs = 1;
        public readonly HidppInterface Interface;

        HidppLink(HidppInterface i) { Interface = i; }

        public bool HasShort { get { return shortW != null; } }

        /// <summary>Opens the interface. Null if it cannot be opened (another app holds it exclusively).</summary>
        public static HidppLink Open(HidppInterface i)
        {
            var l = new HidppLink(i);
            l.longW = HidDevice.Open(i.Long);
            l.longR = HidDevice.Open(i.Long);
            if (i.Short != null) { l.shortW = HidDevice.Open(i.Short); l.shortR = HidDevice.Open(i.Short); }
            if (l.longW == null || l.longR == null || (i.Short != null && (l.shortW == null || l.shortR == null))) { l.Close(); return null; }
            Start(l, l.longR, "hidpp-long");
            if (l.shortR != null) Start(l, l.shortR, "hidpp-short");
            return l;
        }

        static void Start(HidppLink l, HidDevice d, string name)
        {
            new Thread(() => l.ReadLoop(d)) { IsBackground = true, Name = name }.Start();
        }

        void ReadLoop(HidDevice d)
        {
            while (!closed)
            {
                byte[] r;
                // Long timeout: replies/notifications still arrive immediately; only idle wake-ups go away.
                try { r = d.Read(15000); } catch { if (closed) return; Thread.Sleep(50); continue; }
                if (r == null) continue;
                lock (inboxLock)
                {
                    inbox.Enqueue(r);
                    while (inbox.Count > 64) inbox.Dequeue();
                    Monitor.PulseAll(inboxLock);
                }
            }
        }

        public void AddRef() { Interlocked.Increment(ref refs); }

        public void Release()
        {
            if (Interlocked.Decrement(ref refs) > 0) return;
            closed = true;
            lock (inboxLock) Monitor.PulseAll(inboxLock);
            lock (reqLock) Close();   // never dispose under an in-flight request's Write
        }

        void Close()
        {
            closed = true;
            if (shortW != null) shortW.Dispose();
            if (longW != null) longW.Dispose();
            if (shortR != null) shortR.Dispose();
            if (longR != null) longR.Dispose();
        }

        public byte[] Request(int devIdx, int b2, int b3, byte[] prms, int timeoutMs, bool matchFirstParam, out int hidpp10Error)
        {
            hidpp10Error = 0;
            lock (reqLock)
            {
                if (closed) throw new DeviceException("Mouse connection is closed");
                prms = prms ?? new byte[0];
                bool isLong = LogitechReceivers.NeedsLong(prms) || shortW == null;
                var pkt = LogitechReceivers.BuildPacket(isLong, devIdx, b2, b3, prms);

                lock (inboxLock) inbox.Clear();   // stale replies are also rejected by the rotating swId match
                bool ok = isLong ? longW.Write(pkt) : shortW.Write(pkt);
                if (!ok) throw new DeviceException("Logitech " + (Interface.IsReceiver ? "receiver" : "mouse") + " was unplugged");

                var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
                while (true)
                {
                    byte[] r = null;
                    lock (inboxLock)
                    {
                        while (inbox.Count == 0)
                        {
                            int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                            if (left <= 0 || closed) return null;
                            Monitor.Wait(inboxLock, left);
                        }
                        r = inbox.Dequeue();
                    }
                    if (r.Length < 7 || (r[0] != 0x10 && r[0] != 0x11)) continue;
                    if (r[1] != (byte)devIdx && r[1] != (byte)(devIdx ^ 0xFF)) continue;   // Solaar: BT/wired may answer with devnumber ^ 0xFF
                    // HID++ 1.0 error (from the receiver, e.g. device unreachable): [10][dev][8F][b2][b3][err]
                    if (r[0] == 0x10 && r[2] == 0x8F && r[3] == pkt[2] && r[4] == pkt[3])
                    {
                        hidpp10Error = r[5];
                        throw new HidppException(LogitechReceivers.Hidpp10ErrorText(r[5]), r[5], true);
                    }
                    // HID++ 2.0 error: [11][dev][FF][featIdx][func|sw][err]
                    if (r[2] == 0xFF && r[3] == pkt[2] && r[4] == pkt[3])
                        throw new HidppException(LogitechReceivers.Hidpp20ErrorText(r[5]), r[5], false);
                    if (r[2] == pkt[2] && r[3] == pkt[3] && (!matchFirstParam || r[4] == pkt[4]))
                    {
                        var res = new byte[r.Length - 4];
                        Array.Copy(r, 4, res, 0, res.Length);
                        return res;
                    }
                }
            }
        }
    }
}
