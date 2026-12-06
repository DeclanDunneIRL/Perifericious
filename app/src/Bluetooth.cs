// Bluetooth.cs - generic, READ-ONLY Bluetooth peripheral status for Perifericious (C# 5).
// Lists every paired Bluetooth headset / mouse / keyboard with its connection state and the battery level Windows
// already caches, using only the PnP property store (SetupAPI + CfgMgr32). It never opens a device, never sends a
// report, never pairs/unpairs/connects/disconnects anything and never starts an inquiry.
//
// Sources (property keys / constants; see docs\Bluetooth.md for the full list):
//  - Windows SDK 10.0.26100.0 shared\devpkey.h: DEVPKEY_Device_FriendlyName {A45C254E-..},14, DEVPKEY_Device_ContainerId
//    {8C7ED206-..},2, DEVPKEY_DeviceContainer_Category {78C34FC8-..},90.
//  - Windows SDK shared\cfg.h: DN_DEVICE_DISCONNECTED = DN_NEEDS_LOCKING = 0x02000000 ("the function driver for a
//    device reported that the device is not connected. Typically this means a wireless device is out of range").
//  - Windows SDK um\propkey.h: {2BD67D8B-8BEB-48D5-87E0-6CDA3428040A} pid 1 = Bluetooth device address, pid 3 = flags.
//  - Windows SDK shared\bthdef.h: BDIF_CONNECTED 0x20; GET_COD_MAJOR/GET_COD_MINOR, COD_MAJOR_AUDIO 0x04,
//    COD_MAJOR_PERIPHERAL 0x05, COD_PERIPHERAL_MINOR_KEYBOARD_MASK 0x10, COD_PERIPHERAL_MINOR_POINTER_MASK 0x20.
//  - {2BD67D8B-...} pid 10 = class of device: name "DEVPKEY_Bluetooth_ClassOfDevice" as resolved by Windows' own
//    Get-PnpDeviceProperty on this PC (not in the public SDK headers).
//  - Battery: {104EA319-6EE2-4701-BD47-8DDBF425BBE5} pid 2 (DEVPROP_TYPE_BYTE, percent), pid 7 (FILETIME of the last
//    report). Undocumented; used by github.com/HaonanBian/BatteryTray batterytray/drivers/bluetooth.py and
//    github.com/nikvoronin/WmiPnp; verified on this PC (lives on the HFP "Hands-Free AG" BTHENUM node).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace Perifericious
{
    /// <summary>One physical paired Bluetooth device (all of its Windows device nodes merged by container ID).</summary>
    public sealed class BtPeripheral
    {
        public string Name;               // friendly name, e.g. "Bose NC 700 HP"
        public string Address;            // "AA:BB:CC:DD:EE:FF" (full). Use RedactedAddress in logs / UI.
        public DeviceKind? Kind;          // Headset / Mouse / Keyboard, null = other (gamepad, phone, speaker ...)
        public string KindLabel;          // "Headset", "Headphones", "Mouse", "Keyboard", "Gamepad", "Other" ...
        public bool? Connected;           // null = Windows does not say
        public int? BatteryPercent;       // live-ish level: only set when Connected != false and Windows has a reading
        public int? LastBatteryPercent;   // the last level Windows cached, even while disconnected (stale!)
        public DateTime? BatteryReportedUtc; // when the device last reported LastBatteryPercent, if Windows recorded it
        public bool Classic, LowEnergy;   // which Bluetooth transports Windows has nodes for
        public Guid ContainerId;
        public string ConnectionDetail;   // debug: which indicator said what
        public List<string> InstanceIds = new List<string>();

        /// <summary>Address with the first 4 bytes hidden, e.g. "xx:xx:xx:xx:72:BA".</summary>
        public string RedactedAddress { get { return BluetoothPeripherals.Redact(Address); } }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture, "{0} [{1}] {2} connected={3} battery={4} (last {5}{6})",
                Name, RedactedAddress, KindLabel,
                Connected.HasValue ? Connected.Value.ToString() : "?",
                BatteryPercent.HasValue ? BatteryPercent.Value + "%" : "null",
                LastBatteryPercent.HasValue ? LastBatteryPercent.Value + "%" : "none",
                BatteryReportedUtc.HasValue ? " at " + BatteryReportedUtc.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z" : "");
        }
    }

    /// <summary>Read-only enumeration of paired Bluetooth peripherals. Thread-safe (no shared state); ~10-50 ms.</summary>
    public static class BluetoothPeripherals
    {
        /// <summary>Catalog entry: one generic entry for any paired Bluetooth peripheral.</summary>
        public static IEnumerable<SupportedModel> Models
        {
            get
            {
                return new[]
                {
                    new SupportedModel
                    {
                        Vendor = "Any", Name = "Any Bluetooth headset/mouse/keyboard",
                        Kind = DeviceKind.Other,     // generic entry; per-device kind is BtPeripheral.Kind
                        Vid = 0, Pids = new int[0], Module = "bluetooth", Driver = "bluetooth",
                        // Verified means a record / write / read back / restore test passed; this entry is read-only, so it stays
                        // false. It was read on this PC: Bose NC 700 HP + Razer BlackShark V2 HS BT (see docs\Bluetooth.md).
                        VerifiedOnHardware = false,
                        Capabilities = "connection state, battery when Windows reports it",
                        Source = "Windows PnP properties: SDK devpkey.h/cfg.h/bthdef.h/propkey.h; battery key {104EA319-6EE2-4701-BD47-8DDBF425BBE5},2 (HaonanBian/BatteryTray drivers/bluetooth.py)"
                    }
                };
            }
        }

        // ---- property keys ----
        static readonly Guid FmtDevice = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");      // devpkey.h
        static readonly Guid FmtContainer = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C");   // devpkey.h
        static readonly Guid FmtDevContainer = new Guid("78C34FC8-104A-4ACA-9EA4-524D52996E57"); // devpkey.h
        static readonly Guid FmtBluetooth = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A");   // propkey.h
        static readonly Guid FmtBattery = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5");     // undocumented
        static readonly Guid FmtDevEnum = new Guid("83DA6326-97A6-4088-9453-A1923F573B29");     // devpkey.h namespace

        const int PidFriendlyName = 14, PidDeviceDesc = 2, PidContainerId = 2, PidCategory = 90;
        const int PidBtAddress = 1, PidBtFlags = 3, PidBtCod = 10, PidBattery = 2, PidBatteryTime = 7, PidIsConnected = 15;

        const int DEVPROP_TYPE_BYTE = 0x03, DEVPROP_TYPE_UINT32 = 0x07, DEVPROP_TYPE_GUID = 0x0D, DEVPROP_TYPE_FILETIME = 0x10,
                  DEVPROP_TYPE_BOOLEAN = 0x11, DEVPROP_TYPE_STRING = 0x12, DEVPROP_TYPEMOD_LIST = 0x2000;
        const uint DN_DEVICE_DISCONNECTED = 0x02000000;  // cfg.h
        const uint BDIF_CONNECTED = 0x20;                // bthdef.h
        const int DIGCF_PRESENT = 0x02, DIGCF_ALLCLASSES = 0x04;

        static readonly string[] Enumerators = { "BTHENUM", "BTHLE", "BTHLEDEVICE", "BTHHFENUM" };

        // ---- P/Invoke ----
        [StructLayout(LayoutKind.Sequential)]
        struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public int DevInst; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public int pid; public DEVPROPKEY(Guid g, int p) { fmtid = g; pid = p; } }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string enumerator, IntPtr hwndParent, int flags);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiEnumDeviceInfo(IntPtr set, int index, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", SetLastError = true)]
        static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDeviceInstanceIdW(IntPtr set, ref SP_DEVINFO_DATA data, StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool SetupDiGetDevicePropertyW(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out int type,
                                                     byte[] buffer, int size, out int required, int flags);
        [DllImport("cfgmgr32.dll")]
        static extern int CM_Get_DevNode_Status(out uint status, out uint problem, int devInst, int flags);

        // One raw device node.
        sealed class Node
        {
            public string Id; public bool IsRoot, IsLe; public Guid Container; public Guid Service;
            public string Name; public string Address; public uint? Cod; public uint? BtFlags; public string[] Category;
            public uint? DevNodeStatus; public bool? IsConnectedProp; public int? Battery; public DateTime? BatteryTime;
        }

        /// <summary>All paired Bluetooth devices Windows knows, one entry per physical device. Never throws for
        /// per-device problems (unreadable properties become null); returns an empty list if SetupAPI fails.</summary>
        public static List<BtPeripheral> Enumerate()
        {
            var nodes = new List<Node>();
            foreach (var e in Enumerators) ReadNodes(e, nodes);
            var result = new List<BtPeripheral>();
            foreach (var g in nodes.Where(n => n.Container != Guid.Empty).GroupBy(n => n.Container))
            {
                var all = g.ToList();
                var roots = all.Where(n => n.IsRoot).ToList();
                if (roots.Count == 0) continue;   // local services / not a paired remote device
                result.Add(Merge(g.Key, roots, all));
            }
            return result.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static BtPeripheral Merge(Guid container, List<Node> roots, List<Node> all)
        {
            var classic = roots.FirstOrDefault(r => !r.IsLe);
            var main = classic ?? roots[0];
            var p = new BtPeripheral { ContainerId = container };
            p.Classic = roots.Any(r => !r.IsLe);
            p.LowEnergy = roots.Any(r => r.IsLe);
            p.Name = roots.Select(r => r.Name).FirstOrDefault(n => !string.IsNullOrEmpty(n)) ?? "Bluetooth device";
            p.Address = FormatAddress(roots.Select(r => r.Address).FirstOrDefault(a => !string.IsNullOrEmpty(a)));
            p.InstanceIds.AddRange(all.Select(n => n.Id));

            // Connection: CfgMgr devnode status of the device's root node(s) (cfg.h DN_DEVICE_DISCONNECTED), with the
            // classic BDIF_CONNECTED flag as a second opinion. A dual-mode device counts as connected if either
            // transport is. Undocumented {83DA6326-..},15 is only recorded in ConnectionDetail (stays False even
            // for connected devices according to BatteryTray's notes).
            bool anyKnown = false, anyConnected = false;
            var detail = new List<string>();
            foreach (var r in roots)
            {
                string tag = r.IsLe ? "LE" : "classic";
                if (r.DevNodeStatus.HasValue)
                {
                    bool c = (r.DevNodeStatus.Value & DN_DEVICE_DISCONNECTED) == 0;
                    anyKnown = true; if (c) anyConnected = true;
                    detail.Add(tag + " devnode=" + (c ? "connected" : "disconnected"));
                }
                if (!r.IsLe && r.BtFlags.HasValue)
                {
                    bool c = (r.BtFlags.Value & BDIF_CONNECTED) != 0;
                    anyKnown = true; if (c) anyConnected = true;
                    detail.Add(tag + " BDIF=" + (c ? "connected" : "disconnected"));
                }
                if (r.IsConnectedProp.HasValue) detail.Add(tag + " {83DA6326},15=" + r.IsConnectedProp.Value);
            }
            p.Connected = anyKnown ? (bool?)anyConnected : null;
            p.ConnectionDetail = string.Join(", ", detail);

            // Battery: the node with the newest report wins (HFP AG node for classic headsets, a GATT node for BLE).
            var bat = all.Where(n => n.Battery.HasValue)
                         .OrderByDescending(n => n.BatteryTime.HasValue ? n.BatteryTime.Value : DateTime.MinValue).FirstOrDefault();
            if (bat != null)
            {
                p.LastBatteryPercent = bat.Battery;
                p.BatteryReportedUtc = bat.BatteryTime;
                if (p.Connected != false) p.BatteryPercent = bat.Battery;   // a disconnected device keeps a stale value
            }

            Classify(p, roots, all, main);
            return p;
        }

        static void Classify(BtPeripheral p, List<Node> roots, List<Node> all, Node main)
        {
            // 1) Class of Device (classic). bthdef.h: major = (cod & 0x1F00) >> 8, minor = (cod & 0xFC) >> 2.
            var codNode = roots.FirstOrDefault(r => r.Cod.HasValue && r.Cod.Value != 0);
            if (codNode != null)
            {
                uint cod = codNode.Cod.Value, major = (cod & 0x1F00) >> 8, minor = (cod & 0xFC) >> 2;
                if (major == 0x04)
                {
                    p.Kind = DeviceKind.Headset;
                    p.KindLabel = minor == 0x06 ? "Headphones" : minor == 0x05 ? "Speaker" : "Headset";
                    if (minor == 0x05) p.Kind = null;   // loudspeaker: show, but not as a headset
                    return;
                }
                if (major == 0x05)
                {
                    if ((minor & 0x10) != 0 && (minor & 0x20) == 0) { p.Kind = DeviceKind.Keyboard; p.KindLabel = "Keyboard"; return; }
                    if ((minor & 0x20) != 0 && (minor & 0x10) == 0) { p.Kind = DeviceKind.Mouse; p.KindLabel = "Mouse"; return; }
                    if ((minor & 0x30) == 0x30) { p.Kind = DeviceKind.Keyboard; p.KindLabel = "Keyboard + pointer"; return; }
                    int sub = (int)(minor & 0x0F);
                    p.Kind = null; p.KindLabel = sub == 1 ? "Joystick" : sub == 2 ? "Gamepad" : sub == 3 ? "Remote" : "Input device";
                    return;
                }
                if (major == 0x02) { p.Kind = null; p.KindLabel = "Phone"; return; }
                if (major == 0x01) { p.Kind = null; p.KindLabel = "Computer"; return; }
            }

            // 2) Windows container category (devpkey.h DEVPKEY_DeviceContainer_Category), e.g. "Audio.Headphone",
            //    "Communication.Headset.Bluetooth", "Input.Mouse", "Input.Keyboard".
            foreach (var cat in roots.Where(r => r.Category != null).SelectMany(r => r.Category))
            {
                string c = cat.ToLowerInvariant();
                if (c.Contains("keyboard")) { p.Kind = DeviceKind.Keyboard; p.KindLabel = "Keyboard"; return; }
                if (c.Contains("mouse") || c.Contains("pointing") || c.Contains("trackball")) { p.Kind = DeviceKind.Mouse; p.KindLabel = "Mouse"; return; }
                if (c.Contains("headset") || c.Contains("headphone") || c.Contains("earbud")) { p.Kind = DeviceKind.Headset; p.KindLabel = "Headset"; return; }
                if (c.Contains("gaming") || c.Contains("gamepad") || c.Contains("controller")) { p.Kind = null; p.KindLabel = "Gamepad"; return; }
            }

            // 3) Service UUIDs of the child nodes (Bluetooth SIG assigned numbers: 0x1108 HSP, 0x111E HFP, 0x110B A2DP
            //    sink, 0x184E/0x1850 LE Audio ASCS/PACS => audio; 0x1124 HID, 0x1812 HID over GATT => input).
            var svc = new HashSet<uint>(all.Where(n => n.Service != Guid.Empty && IsSigUuid(n.Service)).Select(n => SigShort(n.Service)));
            if (svc.Contains(0x1108) || svc.Contains(0x111E) || svc.Contains(0x110B) || svc.Contains(0x184E) || svc.Contains(0x1850))
            { p.Kind = DeviceKind.Headset; p.KindLabel = "Headset"; return; }
            if (svc.Contains(0x1124) || svc.Contains(0x1812))
            {
                string n = (p.Name ?? "").ToLowerInvariant();
                if (n.Contains("keyboard") || n.Contains("keys")) { p.Kind = DeviceKind.Keyboard; p.KindLabel = "Keyboard"; return; }
                if (n.Contains("mouse") || n.Contains("mx ") || n.Contains("trackball")) { p.Kind = DeviceKind.Mouse; p.KindLabel = "Mouse"; return; }
                p.Kind = null; p.KindLabel = "Input device"; return;
            }
            p.Kind = null; p.KindLabel = "Other";
        }

        static readonly Guid SigBaseTail = new Guid("00000000-0000-1000-8000-00805F9B34FB");
        static bool IsSigUuid(Guid g)
        {
            byte[] a = g.ToByteArray(), b = SigBaseTail.ToByteArray();
            for (int i = 4; i < 16; i++) if (a[i] != b[i]) return false;
            return true;
        }
        static uint SigShort(Guid g) { return BitConverter.ToUInt32(g.ToByteArray(), 0); }

        // ---- node reading ----
        static void ReadNodes(string enumerator, List<Node> into)
        {
            IntPtr set = SetupDiGetClassDevsW(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return;
            try
            {
                var buf = new byte[1024];
                for (int i = 0; ; i++)
                {
                    var d = new SP_DEVINFO_DATA(); d.cbSize = Marshal.SizeOf(typeof(SP_DEVINFO_DATA));
                    if (!SetupDiEnumDeviceInfo(set, i, ref d)) break;
                    try { into.Add(ReadNode(set, ref d, buf)); }
                    catch (Exception ex) { Debug.WriteLine("Bluetooth: skipped node: " + ex.Message); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }

        static Node ReadNode(IntPtr set, ref SP_DEVINFO_DATA d, byte[] buf)
        {
            var sb = new StringBuilder(512); int req;
            var n = new Node();
            n.Id = SetupDiGetDeviceInstanceIdW(set, ref d, sb, sb.Capacity, out req) ? sb.ToString() : "";
            string up = n.Id.ToUpperInvariant();
            n.IsRoot = up.StartsWith(@"BTHENUM\DEV_") || up.StartsWith(@"BTHLE\DEV_");
            n.IsLe = up.StartsWith("BTHLE");
            n.Service = ServiceFromId(up);
            object v;
            v = Get(set, ref d, FmtContainer, PidContainerId, buf); if (v is Guid) n.Container = (Guid)v;
            v = Get(set, ref d, FmtBattery, PidBattery, buf);
            if (v is byte && (byte)v <= 100) n.Battery = (byte)v;
            else if (v is uint && (uint)v <= 100) n.Battery = (int)(uint)v;
            v = Get(set, ref d, FmtBattery, PidBatteryTime, buf); if (v is DateTime) n.BatteryTime = (DateTime)v;
            if (n.IsRoot)
            {
                v = Get(set, ref d, FmtDevice, PidFriendlyName, buf); n.Name = v as string;
                if (string.IsNullOrEmpty(n.Name)) { v = Get(set, ref d, FmtDevice, PidDeviceDesc, buf); n.Name = v as string; }
                v = Get(set, ref d, FmtBluetooth, PidBtAddress, buf); n.Address = v as string;
                if (string.IsNullOrEmpty(n.Address)) n.Address = AddressFromId(up);
                v = Get(set, ref d, FmtBluetooth, PidBtCod, buf); if (v is uint) n.Cod = (uint)v;
                v = Get(set, ref d, FmtBluetooth, PidBtFlags, buf); if (v is uint) n.BtFlags = (uint)v;
                v = Get(set, ref d, FmtDevContainer, PidCategory, buf); n.Category = v as string[];
                v = Get(set, ref d, FmtDevEnum, PidIsConnected, buf); if (v is bool) n.IsConnectedProp = (bool)v;
                uint status, problem;
                if (CM_Get_DevNode_Status(out status, out problem, d.DevInst, 0) == 0) n.DevNodeStatus = status;
            }
            return n;
        }

        /// <summary>Reads one property; returns byte/uint/bool/Guid/DateTime(UTC)/string/string[] or null.</summary>
        static object Get(IntPtr set, ref SP_DEVINFO_DATA d, Guid fmt, int pid, byte[] buf)
        {
            var key = new DEVPROPKEY(fmt, pid); int type, req;
            byte[] b = buf;
            if (!SetupDiGetDevicePropertyW(set, ref d, ref key, out type, b, b.Length, out req, 0))
            {
                if (req <= b.Length || req > 65536) return null;
                b = new byte[req];
                if (!SetupDiGetDevicePropertyW(set, ref d, ref key, out type, b, b.Length, out req, 0)) return null;
            }
            switch (type)
            {
                case DEVPROP_TYPE_BYTE: return req >= 1 ? (object)b[0] : null;
                case DEVPROP_TYPE_UINT32: return req >= 4 ? (object)BitConverter.ToUInt32(b, 0) : null;
                case DEVPROP_TYPE_BOOLEAN: return req >= 1 ? (object)(b[0] != 0) : null;
                case DEVPROP_TYPE_GUID: if (req < 16) return null; var g = new byte[16]; Array.Copy(b, g, 16); return new Guid(g);
                case DEVPROP_TYPE_FILETIME:
                    if (req < 8) return null;
                    long ft = BitConverter.ToInt64(b, 0);
                    if (ft <= 0) return null;
                    try { return DateTime.FromFileTimeUtc(ft); } catch (ArgumentOutOfRangeException) { return null; }
                case DEVPROP_TYPE_STRING: return Encoding.Unicode.GetString(b, 0, Math.Max(0, req)).TrimEnd('\0');
                case DEVPROP_TYPE_STRING | DEVPROP_TYPEMOD_LIST:
                    return Encoding.Unicode.GetString(b, 0, Math.Max(0, req)).Split(new[] { '\0' }, StringSplitOptions.RemoveEmptyEntries);
                default: return null;
            }
        }

        static Guid ServiceFromId(string up)
        {
            // BTHENUM\{0000111E-0000-1000-8000-00805F9B34FB}_VID&...  /  BTHLEDEVICE\{00001812-...}_DEV_...
            int a = up.IndexOf('{'), b = up.IndexOf('}');
            if (a < 0 || b <= a) return Guid.Empty;
            Guid g;
            return Guid.TryParse(up.Substring(a, b - a + 1), out g) ? g : Guid.Empty;
        }

        static string AddressFromId(string up)
        {
            int i = up.IndexOf(@"\DEV_");
            if (i < 0 || up.Length < i + 17) return null;
            return up.Substring(i + 5, 12);
        }

        static string FormatAddress(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return null;
            var hex = new string(raw.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            if (raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && hex.Length == 13) hex = hex.Substring(1);
            if (hex.Length != 12) return raw;
            return string.Join(":", Enumerable.Range(0, 6).Select(k => hex.Substring(k * 2, 2)));
        }

        /// <summary>"AA:BB:CC:DD:EE:FF" -> "xx:xx:xx:xx:EE:FF" (for logs, docs and screenshots).</summary>
        public static string Redact(string address)
        {
            if (string.IsNullOrEmpty(address)) return "?";
            var parts = address.Split(':');
            if (parts.Length != 6) return "xx";
            return "xx:xx:xx:xx:" + parts[4] + ":" + parts[5];
        }
    }
}
