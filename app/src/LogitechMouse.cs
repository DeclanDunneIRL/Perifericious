// LogitechMouse.cs - Logitech HID++ 2.0 mice: LIGHTSPEED / Unifying / Bolt / Nano receivers (device index 1..6, several mice per
// receiver) and wired / directly connected mice (device index 0xFF). Verified on hardware: G305 on LIGHTSPEED receiver 046D:C53F.
// C# 5 / .NET Framework 4.x. Uses Hid.cs, LogitechReceivers.cs (transport, receiver table, catalog), DeviceException.cs, Devices.cs.
//
// Protocol: HID++ 2.0, as implemented by open-source projects (pwr-Solaar/Solaar @ e7304c4, libratbag/libratbag @ 1aec93b):
//   Solaar lib/logitech_receiver/base.py            framing, request(), ping(), error replies
//   Solaar lib/logitech_receiver/hidpp20.py         get_name, get_kind (DEVICE_NAME fn 0x20), get_firmware, battery
//                                                   (decipher_battery_status / voltage / unified), get/set_onboard_mode,
//                                                   get_polling_rate (0x8060 fn 0x10, 0x8061 fn 0x20 + rate table),
//                                                   LEDEffectsInfo / RGBEffectsInfo / LEDZoneInfo / LEDEffectInfo, LEDEffects (Static = 0x01, color @0)
//   Solaar lib/logitech_receiver/settings_templates.py
//                                                   produce_dpi_list, AdjustableDpi (0x2201 read 0x20 / write 0x30),
//                                                   ExtendedAdjustableDpi (0x2202 caps 0x10, list 0x20 skip 3, read 0x50, write 0x60
//                                                   [00][X][Y][LOD]), ReportRate (0x8060 list 0x00 / read 0x10 / write 0x20),
//                                                   ExtendedReportRate (0x8061 list 0x10 (16-bit flags), read 0x20, write 0x30; index 0..6 =
//                                                   8ms,4ms,2ms,1ms,500us,250us,125us), LEDControl (0x8070 read 0x70 / write 0x80),
//                                                   LEDZoneSetting (0x8070 write 0x30 [zone][effectIdx][10 params]),
//                                                   RGBControl (0x8071 fn 0x50 [01 03 04] claim / [01 00 00] release, onboard mode 2/1 around it),
//                                                   RGBEffectSetting (0x8071 write 0x10 [zone][effectIdx][10 params][01])
//   Solaar lib/logitech_receiver/rgb_power.py       SW_ACTIVE = [01 03 FLAG_NVCONFIG=04], SW_RELEASE = [01 00 00]
//   Solaar lib/logitech_receiver/hidpp20_constants.py, hidpp10_constants.py   feature IDs, error codes, device kinds
//   libratbag src/hidpp20.c                         0x2201, 0x8060, 0x8100 getMode/setMode, 0x8070 get_info/zone_info/zone_effect_info
//
// Only these commands are ever sent: IRoot getFeature/ping, IFeatureSet count/getFeatureId, DeviceName (name, type),
// DeviceFwVersion, battery reads, 0x2201/0x2202 DPI get/list/set, 0x8060/0x8061 report rate get/list/set,
// 0x8100 OnboardProfiles getMode/setMode/getCurrentProfile only, 0x8070/0x8071 info reads + software-control + zone effect (RAM; the
// 0x8070 "persist" byte is left 0 as in Solaar, never libratbag's flash flag), receiver register 0x2B5 pairing-info READ.
// Never onboard-memory read/write, firmware, pairing or reset commands.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Perifericious
{
    public sealed class MouseFeature
    {
        public int Index;       // feature index on the device
        public int Id;          // HID++ 2.0 feature ID, e.g. 0x2201
        public int Type, Version;
        public string Name;     // friendly name if known
        public override string ToString() { return string.Format("[{0,2}] 0x{1:X4} v{2} {3}", Index, Id, Version, Name ?? ""); }
    }

    public enum MouseBatteryKind { None, Status, Voltage, Unified }

    public sealed class MouseBattery
    {
        public int Percent;          // 0..100 (estimated from voltage on 0x1001, as Solaar does)
        public int VoltageMv;        // millivolts, 0 if the device reports percentage only (0x1004)
        public bool? Charging;       // null = not applicable / unknown (G305 runs on one AA cell)
        public int NextLevel;        // 0x1000 only: the next reported level step (%), 0 otherwise
        public string Source;        // "status" (0x1000), "voltage" (0x1001) or "unified" (0x1004)
        public override string ToString()
        {
            return string.Format("{0}%{1}{2}", Percent, VoltageMv > 0 ? " (" + VoltageMv + " mV)" : "",
                Charging == true ? " charging" : "");
        }
    }

    public sealed class DpiOptions
    {
        public int Min, Max;
        public int Step;                    // 0 if the device only gave a discrete list
        public List<int> Values;            // every selectable DPI value, ascending
        public int Default;                 // device default DPI (from getSensorDpi), 0 if unknown
        public bool Extended;               // true = feature 0x2202 EXTENDED_ADJUSTABLE_DPI
        public bool SeparateY;              // 0x2202: sensor has its own Y axis DPI (SetDpi sets X and Y to the same value)
        public bool HasLod;                 // 0x2202: lift-off distance setting exists (kept unchanged by SetDpi)
        public List<int> ValuesY;           // 0x2202 with SeparateY: Y axis values
        /// <summary>Nearest supported value to 'dpi'.</summary>
        public int Snap(int dpi) { return SnapTo(Values, dpi); }
        internal static int SnapTo(List<int> values, int dpi)
        {
            if (values == null || values.Count == 0) return dpi;
            int best = values[0];
            foreach (var v in values) if (Math.Abs(v - dpi) < Math.Abs(best - dpi)) best = v;
            return best;
        }
        public override string ToString()
        {
            return Step > 0 ? string.Format("{0}-{1} step {2}", Min, Max, Step) : string.Join(",", Values);
        }
    }

    /// <summary>One LED zone (0x8070 / 0x8071).</summary>
    public sealed class MouseLedZone
    {
        public int Index;
        public int Location;                // Solaar LEDZoneLocations: 1 primary, 2 logo, 3 left, 4 right, 5 combined, 6.. primary N
        public int EffectCount;
        public int StaticEffectIndex = -1;  // index of effect ID 0x0001 (Static) in this zone's list, -1 if none
        public List<int> EffectIds = new List<int>();
        public string LocationName
        {
            get
            {
                switch (Location)
                {
                    case 1: return "Primary"; case 2: return "Logo"; case 3: return "Left side"; case 4: return "Right side";
                    case 5: return "Combined";
                    default: return Location >= 6 && Location <= 11 ? "Primary " + (Location - 5) : "Zone " + Index;
                }
            }
        }
        public override string ToString() { return string.Format("zone {0} {1} effects=[{2}]", Index, LocationName, string.Join(",", EffectIds.Select(e => "0x" + e.ToString("X2")))); }
    }

    /// <summary>What the last probe saw at one receiver slot / wired interface (for "asleep" reporting and diagnostics).</summary>
    public sealed class LogitechMouseSlot
    {
        public string Connection;       // "LIGHTSPEED receiver", "Bolt receiver", "USB cable", ...
        public int ConnectionPid;       // receiver PID or wired mouse PID
        public int DeviceIndex;         // 1..6, or 0xFF wired
        public int Wpid;                // from the receiver pairing register, 0 if unknown
        public string Kind;             // "mouse", "keyboard", "trackball", "unknown", ...
        public string Name;             // catalog or device name, null if unknown
        public string State;            // "online", "asleep", "empty", "not a mouse", "HID++ 1.0", "error: ..."
        public override string ToString()
        {
            return string.Format("{0} {1:X4} #{2}: {3} wpid={4:X4} kind={5} {6}", Connection, ConnectionPid, DeviceIndex == 0xFF ? "FF" : DeviceIndex.ToString(),
                State, Wpid, Kind, Name ?? "");
        }
    }

    public sealed class LogitechMouse : IDisposable
    {
        public const int VendorId = 0x046D, ReceiverPid = 0xC53F;   // ReceiverPid: the verified G305 receiver (kept for callers)

        // feature IDs (hidpp20_constants.py SupportedFeature)
        public const int F_ROOT = 0x0000, F_FEATURE_SET = 0x0001, F_FW_VERSION = 0x0003, F_DEVICE_NAME = 0x0005,
            F_BATTERY_STATUS = 0x1000, F_BATTERY_VOLTAGE = 0x1001, F_UNIFIED_BATTERY = 0x1004, F_ADJUSTABLE_DPI = 0x2201,
            F_EXTENDED_ADJUSTABLE_DPI = 0x2202, F_REPORT_RATE = 0x8060, F_EXTENDED_REPORT_RATE = 0x8061,
            F_COLOR_LED_EFFECTS = 0x8070, F_RGB_EFFECTS = 0x8071, F_ONBOARD_PROFILES = 0x8100;

        public const int ModeOnboard = 1, ModeHost = 2;    // 0x8100 onboard mode values (libratbag HIDPP20_ONBOARD_MODE / HOST_MODE)
        public const int WiredDeviceIndex = 0xFF;

        /// <summary>0x8061 rate index -> interval in microseconds (Solaar ExtendedReportRate.choices_universe).</summary>
        public static readonly int[] ExtendedRateUs = { 8000, 4000, 2000, 1000, 500, 250, 125 };

        readonly object sync = new object();
        IHidppLink link;
        volatile bool closed;
        int swId = 0x0A;
        readonly Dictionary<int, int> featIndex = new Dictionary<int, int>();

        public int DeviceIndex { get; private set; }
        public double ProtocolVersion { get; private set; }
        public string Name { get; private set; }
        public string Firmware { get; private set; }
        /// <summary>Mode before this app ever switched it (null if never switched by us). Use for restoring.</summary>
        public int? OriginalOnboardMode { get; private set; }

        // ---- identity / connection
        /// <summary>Wireless product ID from the receiver pairing register (e.g. 0x4074 G305), 0 if unknown or wired.</summary>
        public int Wpid { get; private set; }
        /// <summary>USB PID of the receiver (or of the mouse itself when wired).</summary>
        public int ConnectionPid { get; private set; }
        public LogitechLinkKind LinkKind { get; private set; }
        public bool IsWired { get { return LinkKind == LogitechLinkKind.Wired; } }
        /// <summary>"LIGHTSPEED receiver", "Unifying receiver", "Bolt receiver", "Nano receiver" or "USB cable".</summary>
        public string ConnectionName { get; private set; }
        /// <summary>Stable id of this mouse in this session: interface key + device index.</summary>
        public string Key { get; private set; }
        /// <summary>"mouse", "trackball", ... (DEVICE_NAME getDeviceType, else receiver pairing info).</summary>
        public string KindName { get; private set; }
        /// <summary>Catalog entry (null for a mouse the catalog does not list - it still works through feature discovery).</summary>
        public LogitechMouseModel CatalogEntry { get; private set; }
        public SupportedModel Model
        {
            get
            {
                var c = CatalogEntry;
                return new SupportedModel
                {
                    Vendor = "Logitech", Name = c != null ? c.Name : (Name ?? "HID++ mouse"), Kind = DeviceKind.Mouse, Vid = VendorId,
                    Pids = c != null ? c.UsbPids.Concat(c.Wpids).ToArray() : new[] { ConnectionPid }, Module = "logitech-hidpp",
                    VerifiedOnHardware = c != null && c.VerifiedOnHardware, Capabilities = CapabilitySummary,
                    Source = c != null ? c.Source : "run-time HID++ 2.0 feature discovery",
                    Driver = LogitechReceivers.DriverId, Wpids = c != null ? c.Wpids : (Wpid != 0 ? new[] { Wpid } : new int[0]),
                    FromLocalFile = c != null && c.Info != null && c.Info.FromLocalFile, PackFile = c != null && c.Info != null ? c.Info.PackFile : null,
                    Notes = c != null && c.Info != null ? c.Info.Notes : null
                };
            }
        }

        // ---- capabilities (read once at open; safe to read from any thread, never touch the device)
        public bool HasDpi { get; private set; }
        public bool HasExtendedDpi { get; private set; }            // 0x2202
        public bool HasReportRate { get; private set; }
        public bool HasExtendedReportRate { get; private set; }     // 0x8061 (125 us .. 8 ms)
        bool hasOnboard;
        /// <summary>0x8100 present (mode switch only). Cached at open.</summary>
        public bool HasOnboardProfiles { get { return hasOnboard; } }
        public MouseBatteryKind BatteryKind { get; private set; }
        public bool HasBattery { get { return BatteryKind != MouseBatteryKind.None; } }
        /// <summary>A static colour can be set (0x8070 or 0x8071 with a zone offering effect 0x0001 Static). NOT verified on hardware:
        /// the UI should hide or label it.</summary>
        public bool HasLighting { get; private set; }
        public bool LightingVerifiedOnHardware { get { return false; } }
        public int LightingFeature { get; private set; }            // 0x8070, 0x8071 or 0
        public List<MouseLedZone> LightingZones { get; private set; }

        public string CapabilitySummary
        {
            get
            {
                var p = new List<string>();
                if (HasDpi) p.Add(HasExtendedDpi ? "DPI (0x2202)" : "DPI");
                if (HasReportRate) p.Add(HasExtendedReportRate ? "report rate (0x8061)" : "report rate");
                if (hasOnboard) p.Add("onboard profile mode");
                if (HasBattery) p.Add("battery (" + BatteryKind.ToString().ToLowerInvariant() + ")");
                if (HasLighting) p.Add("static colour (untested)");
                return string.Join(", ", p);
            }
        }

        static string lastGoodKey;

        LogitechMouse() { }

        // ------------------------------------------------------------------ discovery

        /// <summary>True if a known Logitech receiver or a wired HID++ mouse is plugged in (the mouse may still be asleep). Enumeration only.</summary>
        public static bool IsReceiverPresent
        {
            get { try { return LogitechReceivers.EnumerateInterfaces().Count > 0; } catch { return false; } }
        }

        /// <summary>Why the last TryOpen/OpenAll found no mouse (human friendly), or null on success.</summary>
        public static string LastProbeStatus { get; private set; }

        /// <summary>Every slot/interface the last OpenAll looked at.</summary>
        public static List<LogitechMouseSlot> LastProbeSlots { get; private set; }

        /// <summary>Mice that are paired to a present receiver but did not answer (asleep / off / out of range) in the last probe.</summary>
        public static List<LogitechMouseSlot> AsleepMice
        {
            get { var l = LastProbeSlots; return l == null ? new List<LogitechMouseSlot>() : l.Where(s => s.State == "asleep" && s.Kind != "touchpad").ToList(); }
        }

        public static IEnumerable<SupportedModel> Models { get { return LogitechReceivers.Models; } }

        /// <summary>Opens every awake HID++ 2.0 mouse on every known receiver and wired interface. Each result must be disposed.
        /// Takes ~100-300 ms per receiver (more when a paired mouse is asleep: up to ~0.7 s per sleeping slot).
        /// Sleeping mice are reported in AsleepMice / LastProbeStatus.</summary>
        public static List<LogitechMouse> OpenAll()
        {
            var found = new List<LogitechMouse>();
            var slots = new List<LogitechMouseSlot>();
            bool busy = false;
            List<HidppInterface> ifaces;
            try { ifaces = LogitechReceivers.EnumerateInterfaces(); } catch (Exception) { ifaces = new List<HidppInterface>(); }
            foreach (var iface in ifaces)
            {
                var lk = HidppLink.Open(iface);
                if (lk == null) { busy = true; slots.Add(new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, State = "error: busy" }); continue; }
                try { ProbeInterface(lk, iface, found, slots); }
                catch (DeviceException ex) { slots.Add(new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, State = "error: " + ex.Message }); }
                finally { lk.Release(); }
            }
            LastProbeSlots = slots;
            if (found.Count > 0) LastProbeStatus = null;
            else if (ifaces.Count == 0) LastProbeStatus = "Logitech receiver not plugged in";
            else
            {
                var asleep = slots.FirstOrDefault(s => s.State == "asleep" && s.Kind != "touchpad");
                if (asleep != null) LastProbeStatus = (asleep.Name != null ? asleep.Name + " is" : "Mouse is") + " asleep - move it to wake it up";
                else if (busy) LastProbeStatus = "Logitech receiver is busy (another app has it open exclusively)";
                else LastProbeStatus = "Mouse not found - move it to wake it up, or check it is switched on";
            }
            return found;
        }

        /// <summary>Opens one mouse (the one used last time if it is still there, else the first found); null if none is awake
        /// (see LastProbeStatus / AsleepMice). A sleeping mouse wakes when moved or clicked.</summary>
        public static LogitechMouse TryOpen()
        {
            var all = OpenAll();
            if (all.Count == 0) return null;
            var pick = all.FirstOrDefault(m => m.Key == lastGoodKey) ?? all[0];
            foreach (var m in all) if (m != pick) m.Dispose();
            lastGoodKey = pick.Key;
            return pick;
        }

        /// <summary>Opens the awake mice on ONE interface (receiver or wired mouse), skipping slots whose Key is in skipKeys
        /// (already open). Every slot looked at is added to slots. Same traffic as OpenAll for that interface. Each result must be disposed.</summary>
        public static List<LogitechMouse> OpenInterface(HidppInterface iface, ICollection<string> skipKeys, List<LogitechMouseSlot> slots)
        {
            var found = new List<LogitechMouse>();
            var lk = HidppLink.Open(iface);
            if (lk == null) { slots.Add(new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, State = "error: busy" }); return found; }
            try { ProbeInterface(lk, iface, found, slots, skipKeys); }
            catch (DeviceException ex) { slots.Add(new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, State = "error: " + ex.Message }); }
            finally { lk.Release(); }
            return found;
        }

        static void ProbeInterface(HidppLink lk, HidppInterface iface, List<LogitechMouse> found, List<LogitechMouseSlot> slots)
        {
            ProbeInterface(lk, iface, found, slots, null);
        }

        static void ProbeInterface(HidppLink lk, HidppInterface iface, List<LogitechMouse> found, List<LogitechMouseSlot> slots, ICollection<string> skipKeys)
        {
            if (!iface.IsReceiver)
            {
                var s = new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, DeviceIndex = WiredDeviceIndex, Kind = "unknown" };
                slots.Add(s);
                if (skipKeys != null && skipKeys.Contains(iface.Key + "/" + WiredDeviceIndex)) { s.State = "online"; return; }
                var cat = LogitechReceivers.FindByUsbPid(iface.Pid);
                if (cat != null) s.Name = cat.Name;
                var m = TryDevice(lk, iface, WiredDeviceIndex, 0, cat, s, 1000);
                if (m != null) found.Add(m);
                return;
            }
            var rec = iface.Receiver;
            for (int idx = 1; idx <= rec.MaxDevices; idx++)
            {
                var s = new LogitechMouseSlot { Connection = iface.ConnectionName, ConnectionPid = iface.Pid, DeviceIndex = idx, Kind = "unknown" };
                if (skipKeys != null && skipKeys.Contains(iface.Key + "/" + idx)) { s.State = "online"; s.Kind = "mouse"; slots.Add(s); continue; }
                // 1) receiver pairing register (read only): tells wpid + kind even when the device sleeps
                int wpid = 0, kind10 = -1;
                try
                {
                    int b2, b3, err;
                    LogitechReceivers.RegisterReadId(LogitechReceivers.RegReceiverInfo, out b2, out b3);
                    var r = lk.Request(0xFF, b2, b3, new[] { (byte)LogitechReceivers.PairingSubRegister(rec.Kind, idx) }, 500, true, out err);
                    if (r != null && r.Length >= 8) LogitechReceivers.ParsePairing(rec.Kind, r, out wpid, out kind10);
                }
                catch (DeviceException) { }   // unsupported on some Nano receivers, or empty slot: fall back to the ping below
                s.Wpid = wpid;
                if (kind10 >= 0) s.Kind = LogitechReceivers.Hidpp10KindName(kind10);
                var cat = LogitechReceivers.FindByWpid(wpid);
                if (cat != null) s.Name = cat.Name;
                // keyboards, numpads, headsets...: never pinged
                if (kind10 > 0 && kind10 != 2 && kind10 != 8 && kind10 != 9) { s.State = "not a mouse"; slots.Add(s); continue; }
                slots.Add(s);
                var m = TryDevice(lk, iface, idx, wpid, cat, s, 700);
                if (m != null) found.Add(m);
            }
        }

        static LogitechMouse TryDevice(HidppLink lk, HidppInterface iface, int idx, int wpid, LogitechMouseModel cat, LogitechMouseSlot s, int pingTimeout)
        {
            var m = new LogitechMouse();
            m.link = lk; lk.AddRef();
            m.DeviceIndex = idx; m.Wpid = wpid; m.CatalogEntry = cat;
            m.ConnectionPid = iface.Pid;
            m.LinkKind = iface.IsReceiver ? iface.Receiver.Kind : LogitechLinkKind.Wired;
            m.ConnectionName = iface.ConnectionName;
            m.Key = iface.Key + "/" + idx;
            bool keep = false;
            try
            {
                int err;
                double proto = m.Ping(idx, pingTimeout, out err);
                if (proto == 0)
                {
                    if (!iface.IsReceiver) s.State = "no answer";
                    else if (err == 0x08) s.State = "empty";                         // UNKNOWN_DEVICE: nothing paired here
                    else if (err == 0x04 || err == 0x09) s.State = "asleep";         // CONNECTION_REQUEST_FAILED / RESOURCE_ERROR
                    else if (err == 0) s.State = s.Kind != "unknown" ? "asleep" : "no answer";   // timeout: asleep if the receiver says it is paired
                    else s.State = string.Format("error 0x{0:X2}", err);
                    return null;
                }
                if (proto < 2.0) { s.State = "HID++ 1.0"; return null; }
                m.ProtocolVersion = proto;
                string kind = null;
                try { if (m.HasFeature(F_DEVICE_NAME)) kind = LogitechReceivers.Hidpp20KindName(m.Call(F_DEVICE_NAME, 0x20)[0]); }
                catch (DeviceException) { }
                if (kind != null) s.Kind = kind;
                m.KindName = s.Kind;
                bool mouseKind = s.Kind == "mouse" || s.Kind == "trackball";
                // not a mouse by kind: keep it only if it has a DPI feature (task rule); nothing else is sent to it
                if (!mouseKind && !m.HasFeature(F_ADJUSTABLE_DPI) && !m.HasFeature(F_EXTENDED_ADJUSTABLE_DPI)) { s.State = "not a mouse"; return null; }
                m.LoadCapabilities();
                try { m.Name = m.ReadName(); } catch (DeviceException) { m.Name = cat != null ? "Logitech " + cat.Name : "Logitech mouse"; }
                try { m.Firmware = m.ReadFirmware(); } catch (DeviceException) { m.Firmware = ""; }
                if (m.CatalogEntry == null && !iface.IsReceiver) m.CatalogEntry = LogitechReceivers.FindByUsbPid(iface.Pid);
                s.Name = m.Name; s.State = "online";
                keep = true;
                return m;
            }
            catch (DeviceException ex) { s.State = "error: " + ex.Message; return null; }
            finally { if (!keep) m.Dispose(); }
        }

        /// <summary>Dry-run / test entry: wraps an arbitrary link (e.g. a scripted fake) and loads capabilities like a real open.</summary>
        internal static LogitechMouse ForLink(IHidppLink lk, int devIdx, double proto, LogitechLinkKind kind, int wpid)
        {
            var m = new LogitechMouse();
            m.link = lk; lk.AddRef();
            m.DeviceIndex = devIdx; m.ProtocolVersion = proto; m.LinkKind = kind; m.Wpid = wpid;
            m.ConnectionName = kind == LogitechLinkKind.Wired ? "USB cable" : LogitechReceivers.KindName(kind) + " receiver";
            m.CatalogEntry = LogitechReceivers.FindByWpid(wpid);
            m.Key = "test/" + devIdx;
            m.LoadCapabilities();
            return m;
        }

        void LoadCapabilities()
        {
            lock (sync)
            {
                HasExtendedDpi = HasFeature(F_EXTENDED_ADJUSTABLE_DPI);
                HasDpi = HasExtendedDpi || HasFeature(F_ADJUSTABLE_DPI);
                HasExtendedReportRate = HasFeature(F_EXTENDED_REPORT_RATE);      // preferred when both exist: only 0x8061 reaches sub-ms rates
                HasReportRate = HasExtendedReportRate || HasFeature(F_REPORT_RATE);
                hasOnboard = HasFeature(F_ONBOARD_PROFILES);
                BatteryKind = HasFeature(F_BATTERY_STATUS) ? MouseBatteryKind.Status : HasFeature(F_BATTERY_VOLTAGE) ? MouseBatteryKind.Voltage
                    : HasFeature(F_UNIFIED_BATTERY) ? MouseBatteryKind.Unified : MouseBatteryKind.None;
                LightingFeature = HasFeature(F_COLOR_LED_EFFECTS) ? F_COLOR_LED_EFFECTS : HasFeature(F_RGB_EFFECTS) ? F_RGB_EFFECTS : 0;
                if (LightingFeature != 0)
                {
                    try { LightingZones = ReadLedZones(); } catch (DeviceException) { LightingZones = null; }
                    HasLighting = LightingZones != null && LightingZones.Any(z => z.StaticEffectIndex >= 0);
                }
            }
        }

        // ------------------------------------------------------------------ transport

        byte NextSw()
        {
            swId++; if (swId > 0x0F) swId = 0x0A;
            return (byte)swId;
        }

        byte[] Request(int devIdx, int featIdx, int funcByte, byte[] prms, int timeoutMs)
        {
            int dummy;
            return Request(devIdx, featIdx, funcByte, prms, timeoutMs, out dummy);
        }

        /// <summary>Raw HID++ 2.0 request. funcByte = function&lt;&lt;4 (e.g. 0x10). Returns the reply params (16 bytes for long replies).</summary>
        byte[] Request(int devIdx, int featIdx, int funcByte, byte[] prms, int timeoutMs, out int hidpp10Error)
        {
            hidpp10Error = 0;
            if (closed) throw new DeviceException("Mouse connection is closed");
            return link.Request(devIdx, featIdx, (funcByte & 0xF0) | NextSw(), prms, timeoutMs, false, out hidpp10Error);
        }

        /// <summary>getProtocolVersion ping (IRoot function 1). Returns protocol version or 0; err = HID++1.0 error code if any.</summary>
        double Ping(int idx, int timeoutMs, out int err)
        {
            err = 0;
            byte mark = (byte)(0x5A + idx);
            try
            {
                var r = Request(idx, 0x00, 0x10, new byte[] { 0, 0, mark }, timeoutMs, out err);
                if (r == null) return 0;
                if (r[2] != mark) return 0;
                return r[0] + r[1] / 10.0;
            }
            catch (HidppException ex)
            {
                // Solaar base.ping: 0x8F INVALID_SUB_ID_COMMAND (1) = a reachable HID++ 1.0 device
                if (ex.Hidpp10 && ex.Code == 0x01) return 1.0;
                return 0;
            }
            catch (DeviceException) { return 0; }
        }

        byte[] Call(int featureId, int funcByte, params byte[] prms)
        {
            int fi = FeatureIndexOf(featureId);
            if (fi <= 0 && featureId != F_ROOT) throw new DeviceException("This mouse does not support that setting");
            var r = Request(DeviceIndex, fi, funcByte, prms, 2000);
            if (r == null) throw new DeviceException("Mouse did not answer - it may be asleep (move it to wake it up)");
            return r;
        }

        /// <summary>Feature index for a HID++ 2.0 feature ID (IRoot.getFeature), 0 if unsupported. Cached.</summary>
        public int FeatureIndexOf(int featureId)
        {
            lock (sync)
            {
                if (featureId == F_ROOT) return 0;
                int fi;
                if (featIndex.TryGetValue(featureId, out fi)) return fi;
                var r = Request(DeviceIndex, 0x00, 0x00, new byte[] { (byte)(featureId >> 8), (byte)featureId }, 2000);
                if (r == null) throw new DeviceException("Mouse did not answer - it may be asleep (move it to wake it up)");
                fi = r[0];
                featIndex[featureId] = fi;
                return fi;
            }
        }

        public bool HasFeature(int featureId) { return FeatureIndexOf(featureId) > 0; }

        // ------------------------------------------------------------------ info

        /// <summary>Lightweight "is it still answering" check (no exception). False if asleep.</summary>
        public bool Ping()
        {
            lock (sync) { int e; return Ping(DeviceIndex, 1000, out e) >= 2.0; }
        }

        /// <summary>All features the device exposes (IFeatureSet 0x0001).</summary>
        public List<MouseFeature> ListFeatures()
        {
            lock (sync)
            {
                var list = new List<MouseFeature>();
                int count = Call(F_FEATURE_SET, 0x00)[0];
                list.Add(new MouseFeature { Index = 0, Id = 0, Name = "ROOT" });
                for (int i = 1; i <= count; i++)
                {
                    var r = Call(F_FEATURE_SET, 0x10, (byte)i);
                    int id = (r[0] << 8) | r[1];
                    list.Add(new MouseFeature { Index = i, Id = id, Type = r[2], Version = r[3], Name = FeatureName(id) });
                    if (!featIndex.ContainsKey(id)) featIndex[id] = i;
                }
                return list;
            }
        }

        public static string FeatureName(int id)
        {
            switch (id)
            {
                case 0x0000: return "ROOT"; case 0x0001: return "FEATURE_SET"; case 0x0002: return "FEATURE_INFO";
                case 0x0003: return "DEVICE_FW_VERSION"; case 0x0005: return "DEVICE_NAME"; case 0x0007: return "DEVICE_FRIENDLY_NAME";
                case 0x0020: return "CONFIG_CHANGE"; case 0x00C2: return "DFUCONTROL_SIGNED"; case 0x00D0: return "DFU";
                case 0x1000: return "BATTERY_STATUS"; case 0x1001: return "BATTERY_VOLTAGE"; case 0x1004: return "UNIFIED_BATTERY";
                case 0x1D4B: return "WIRELESS_DEVICE_STATUS"; case 0x1B04: return "REPROG_CONTROLS_V4"; case 0x1814: return "CHANGE_HOST";
                case 0x1802: return "DEVICE_RESET"; case 0x1803: return "GPIO_ACCESS"; case 0x1806: return "CONFIG_DEVICE_PROPS";
                case 0x1811: return "OOBSTATE"; case 0x1830: return "POWER_MODES"; case 0x1890: return "RF"; case 0x18A1: return "LED_SW_CONTROL";
                case 0x1E00: return "ENABLE_HIDDEN_FEATURES"; case 0x1E22: return "SPI_DIRECT_ACCESS"; case 0x1EB0: return "TDE_ACCESS";
                case 0x1F1F: return "FIRMWARE_PROPERTIES"; case 0x1F20: return "ADC_MEASUREMENT"; case 0x1500: return "FORCE_PAIRING";
                case 0x2201: return "ADJUSTABLE_DPI"; case 0x2202: return "EXTENDED_ADJUSTABLE_DPI"; case 0x2250: return "XY_STATS"; case 0x2251: return "WHEEL_STATS";
                case 0x8060: return "REPORT_RATE"; case 0x8061: return "EXTENDED_ADJUSTABLE_REPORT_RATE"; case 0x8070: return "COLOR_LED_EFFECTS";
                case 0x8071: return "RGB_EFFECTS"; case 0x8090: return "MODE_STATUS";
                case 0x8100: return "ONBOARD_PROFILES"; case 0x8110: return "MOUSE_BUTTON_SPY";
                default: return null;
            }
        }

        string ReadName()
        {
            lock (sync)
            {
                int len = Call(F_DEVICE_NAME, 0x00)[0];
                var bytes = new List<byte>();
                while (bytes.Count < len)
                {
                    var r = Call(F_DEVICE_NAME, 0x10, (byte)bytes.Count);
                    int take = Math.Min(r.Length, len - bytes.Count);
                    if (take <= 0) break;
                    for (int i = 0; i < take; i++) bytes.Add(r[i]);
                }
                return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\0').Trim();
            }
        }

        /// <summary>Main application firmware as "U1 99.02.B0016" style (Solaar get_firmware formatting), all entries joined by ", ".</summary>
        string ReadFirmware()
        {
            lock (sync)
            {
                if (!HasFeature(F_FW_VERSION)) return "";
                int count = Call(F_FW_VERSION, 0x00)[0];
                var parts = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    var r = Call(F_FW_VERSION, 0x10, (byte)i);
                    int level = r[0] & 0x0F;
                    if (level == 0 || level == 1)
                    {
                        string nm = Encoding.ASCII.GetString(r, 1, 3).Trim('\0', ' ');
                        string v = string.Format("{0:X2}.{1:X2}", r[4], r[5]);
                        int build = (r[6] << 8) | r[7];
                        if (build != 0) v += string.Format(".B{0:X4}", build);
                        if (level == 0) parts.Insert(0, nm + " " + v); else parts.Add("boot " + nm + " " + v);
                    }
                }
                return string.Join(", ", parts);
            }
        }

        // ------------------------------------------------------------------ battery

        /// <summary>Battery level. Uses 0x1000 BATTERY_STATUS (G305 fw RQM 68.02 - coarse steps), else 0x1001 BATTERY_VOLTAGE, else 0x1004 UNIFIED_BATTERY.</summary>
        public MouseBattery ReadBattery()
        {
            lock (sync)
            {
                if (HasFeature(F_BATTERY_STATUS))
                {
                    // Solaar decipher_battery_status: [discharge level %][next level %][status]
                    var r = Call(F_BATTERY_STATUS, 0x00);
                    int st = r[2];   // 0 discharging, 1 recharging, 2 almost full, 3 full, 4 slow recharge, 5 invalid battery, 6 thermal error
                    return new MouseBattery
                    {
                        Percent = r[0], NextLevel = r[1], Source = "status",
                        Charging = (st == 1 || st == 2 || st == 4) ? (bool?)true : (st == 0 ? (bool?)false : null)
                    };
                }
                if (HasFeature(F_BATTERY_VOLTAGE))
                {
                    var r = Call(F_BATTERY_VOLTAGE, 0x00);
                    int mv = (r[0] << 8) | r[1];
                    int flags = r[2];
                    return new MouseBattery
                    {
                        VoltageMv = mv, Percent = VoltageToPercent(mv), Source = "voltage",
                        Charging = (flags & 0x80) != 0 ? (bool?)true : null
                    };
                }
                if (HasFeature(F_UNIFIED_BATTERY))
                {
                    var r = Call(F_UNIFIED_BATTERY, 0x10);
                    int pct = r[0];
                    if (pct == 0) pct = r[1] == 8 ? 100 : r[1] == 4 ? 60 : r[1] == 2 ? 20 : r[1] == 1 ? 5 : 0;
                    int st = r[2];   // 0 discharging, 1 charging, 2 charging slow, 3 full, 4 error
                    return new MouseBattery { Percent = pct, Source = "unified", Charging = (st == 1 || st == 2) ? (bool?)true : (st == 0 ? (bool?)false : null) };
                }
                throw new DeviceException("This mouse does not report its battery");
            }
        }

        static readonly int[,] VoltTable = {
            {4186,100},{4067,90},{3989,80},{3922,70},{3859,60},{3811,50},{3778,40},{3751,30},{3717,20},{3671,10},{3646,5},{3579,2},{3500,0} };

        /// <summary>Solaar estimate_battery_level_percentage (linear interpolation over a Li-ion curve).</summary>
        public static int VoltageToPercent(int mv)
        {
            int n = VoltTable.GetLength(0);
            if (mv >= VoltTable[0, 0]) return 100;
            if (mv <= VoltTable[n - 1, 0]) return 0;
            for (int i = 0; i < n - 1; i++)
            {
                int vh = VoltTable[i, 0], ph = VoltTable[i, 1], vl = VoltTable[i + 1, 0], pl = VoltTable[i + 1, 1];
                if (mv <= vh && mv >= vl) return (int)Math.Round(pl + (ph - pl) * (double)(mv - vl) / (vh - vl), MidpointRounding.ToEven);
            }
            return 0;
        }

        // ------------------------------------------------------------------ DPI (0x2201 / 0x2202)

        DpiOptions dpiOpts;

        /// <summary>Solaar produce_dpi_list over the concatenated page bytes (each page reply minus 'ignore' header bytes).
        /// Values are big-endian u16; 0 ends the list; 0b111x_xxxx_xxxx_xxxx = step to the next value.</summary>
        public static List<int> ParseDpiList(List<byte> raw, out int step)
        {
            var vals = new List<int>(); step = 0;
            for (int i = 0; i + 1 < raw.Count; i += 2)
            {
                int v = (raw[i] << 8) | raw[i + 1];
                if (v == 0) break;
                if ((v >> 13) == 7)
                {
                    step = v & 0x1FFF;
                    if (i + 3 >= raw.Count || vals.Count == 0 || step == 0) break;
                    int last = (raw[i + 2] << 8) | raw[i + 3];
                    for (int x = vals[vals.Count - 1] + step; x <= last; x += step) vals.Add(x);
                    i += 2;
                }
                else vals.Add(v);
            }
            return vals.Distinct().OrderBy(x => x).ToList();
        }

        /// <summary>Reads pages of a DPI list: 0x2201 fn 0x10 [sensor 0][0][page] skip 1; 0x2202 fn 0x20 [sensor 0][direction][page] skip 3.</summary>
        List<byte> ReadDpiPages(int feature, int func, int direction, int ignore)
        {
            var raw = new List<byte>();
            for (int page = 0; page < 16; page++)
            {
                var r = Call(feature, func, 0x00, (byte)direction, (byte)page);
                for (int i = ignore; i < r.Length; i++) raw.Add(r[i]);
                int c = raw.Count;
                if (c >= 2 && raw[c - 2] == 0 && raw[c - 1] == 0) break;
                bool zeroPair = false;
                for (int i = 0; i + 1 < raw.Count; i += 2) if (raw[i] == 0 && raw[i + 1] == 0) { zeroPair = true; break; }
                if (zeroPair) break;
            }
            return raw;
        }

        /// <summary>Supported DPI values for sensor 0 (Solaar produce_dpi_list). Cached.</summary>
        public DpiOptions GetDpiOptions()
        {
            lock (sync)
            {
                if (dpiOpts != null) return dpiOpts;
                int step;
                if (HasFeature(F_EXTENDED_ADJUSTABLE_DPI))
                {
                    var caps = Call(F_EXTENDED_ADJUSTABLE_DPI, 0x10, 0x00);      // getSensorCapabilities(0): [2] bit0 = Y, bit1 = LOD
                    bool y = (caps[2] & 0x01) != 0, lod = (caps[2] & 0x02) != 0;
                    var vals = ParseDpiList(ReadDpiPages(F_EXTENDED_ADJUSTABLE_DPI, 0x20, 0, 3), out step);
                    if (vals.Count == 0) throw new DeviceException("Mouse did not report its DPI range");
                    List<int> valsY = null;
                    if (y) { int sy; valsY = ParseDpiList(ReadDpiPages(F_EXTENDED_ADJUSTABLE_DPI, 0x20, 1, 3), out sy); }
                    var cur = Call(F_EXTENDED_ADJUSTABLE_DPI, 0x50, 0x00);       // [sensor][X][defX][Y][defY][LOD]
                    dpiOpts = new DpiOptions
                    {
                        Values = vals, Min = vals[0], Max = vals[vals.Count - 1], Step = step, Default = (cur[3] << 8) | cur[4],
                        Extended = true, SeparateY = y, HasLod = lod, ValuesY = valsY
                    };
                    return dpiOpts;
                }
                var v1 = ParseDpiList(ReadDpiPages(F_ADJUSTABLE_DPI, 0x10, 0, 1), out step);
                if (v1.Count == 0) throw new DeviceException("Mouse did not report its DPI range");
                var c1 = Call(F_ADJUSTABLE_DPI, 0x20, 0x00);
                dpiOpts = new DpiOptions { Values = v1, Min = v1[0], Max = v1[v1.Count - 1], Step = step, Default = (c1[3] << 8) | c1[4] };
                return dpiOpts;
            }
        }

        /// <summary>Current DPI of sensor 0 (X axis on 0x2202). Falls back to the default DPI if the device reports 0.</summary>
        public int GetDpi()
        {
            lock (sync)
            {
                var r = HasFeature(F_EXTENDED_ADJUSTABLE_DPI) ? Call(F_EXTENDED_ADJUSTABLE_DPI, 0x50, 0x00) : Call(F_ADJUSTABLE_DPI, 0x20, 0x00);
                int dpi = (r[1] << 8) | r[2];
                if (dpi == 0) dpi = (r[3] << 8) | r[4];
                return dpi;
            }
        }

        /// <summary>0x2202 setSensorDpi params (Solaar ExtendedAdjustableDpi.prepare_write): [00][X hi][X lo][Y hi][Y lo][LOD].
        /// Y = 0 when the sensor has no separate Y axis, LOD = 0 when it has no LOD setting.</summary>
        public static byte[] ExtendedDpiParams(int x, int y, int lod)
        {
            return new byte[] { 0x00, (byte)(x >> 8), (byte)x, (byte)(y >> 8), (byte)y, (byte)lod };
        }

        /// <summary>Sets DPI (snapped to the nearest supported value; on 0x2202 X and Y together, LOD unchanged). Returns the value the mouse now reports.
        /// In onboard mode the mouse's DPI button / profile can override it; in host mode it sticks until power-off/sleep.</summary>
        public int SetDpi(int dpi)
        {
            lock (sync)
            {
                var o = GetDpiOptions();
                int v = o.Snap(dpi);
                if (o.Extended)
                {
                    int y = 0, lod = 0;
                    if (o.SeparateY) y = DpiOptions.SnapTo(o.ValuesY != null && o.ValuesY.Count > 0 ? o.ValuesY : o.Values, v);
                    if (o.HasLod) lod = Call(F_EXTENDED_ADJUSTABLE_DPI, 0x50, 0x00)[9];
                    Call(F_EXTENDED_ADJUSTABLE_DPI, 0x60, ExtendedDpiParams(v, y, lod));
                }
                else Call(F_ADJUSTABLE_DPI, 0x30, 0x00, (byte)(v >> 8), (byte)v);
                return GetDpi();
            }
        }

        // ------------------------------------------------------------------ report rate (0x8060 / 0x8061)

        /// <summary>0x8061 rate-list flags (16-bit big-endian, Solaar bytes2int(reply[0:2])) -> supported intervals in us, ascending.</summary>
        public static List<int> ParseExtendedRateFlags(byte hi, byte lo)
        {
            int flags = (hi << 8) | lo;
            var l = new List<int>();
            for (int i = 0; i < ExtendedRateUs.Length; i++) if ((flags & (1 << i)) != 0) l.Add(ExtendedRateUs[i]);
            return l.OrderBy(x => x).ToList();
        }

        /// <summary>Supported report intervals in microseconds (0x8060: whole ms; 0x8061: down to 125 us = 8000 Hz).</summary>
        public List<int> GetReportRateOptionsUs()
        {
            lock (sync)
            {
                if (!HasExtendedReportRate)
                {
                    int flags = Call(F_REPORT_RATE, 0x00)[0];
                    var l = new List<int>();
                    for (int i = 0; i < 8; i++) if (((flags >> i) & 1) != 0) l.Add((i + 1) * 1000);
                    return l;
                }
                var r = Call(F_EXTENDED_REPORT_RATE, 0x10);
                return ParseExtendedRateFlags(r[0], r[1]);
            }
        }

        /// <summary>Current report interval in microseconds.</summary>
        public int GetReportRateUs()
        {
            lock (sync)
            {
                if (!HasExtendedReportRate) return Call(F_REPORT_RATE, 0x10)[0] * 1000;
                int idx = Call(F_EXTENDED_REPORT_RATE, 0x20)[0];
                return idx < ExtendedRateUs.Length ? ExtendedRateUs[idx] : 0;
            }
        }

        /// <summary>Sets the report interval (us). The G305 rejects this in onboard mode (HID++ error 0x02, verified live);
        /// with allowHostMode=true it switches to host mode (recorded in OriginalOnboardMode) and retries. Returns read-back (us).</summary>
        public int SetReportRateUs(int us, bool allowHostMode = false)
        {
            lock (sync)
            {
                if (!GetReportRateOptionsUs().Contains(us)) throw new DeviceException(string.Format("{0} Hz report rate is not supported by this mouse", UsToHz(us)));
                bool ext = HasExtendedReportRate;
                int fn = ext ? 0x30 : 0x20;
                int feat = ext ? F_EXTENDED_REPORT_RATE : F_REPORT_RATE;
                byte arg = ext ? (byte)Array.IndexOf(ExtendedRateUs, us) : (byte)(us / 1000);
                try { Call(feat, fn, arg); }
                catch (DeviceException)
                {
                    if (GetOnboardMode() != ModeOnboard) throw;
                    if (!allowHostMode) throw new DeviceException("Report rate can only be changed with onboard profiles off (host mode)");
                    SetOnboardMode(ModeHost);
                    Call(feat, fn, arg);
                }
                return GetReportRateUs();
            }
        }

        /// <summary>Supported report intervals in whole ms (sub-millisecond 0x8061 rates are left out: use GetReportRateOptionsUs).</summary>
        public List<int> GetReportRateOptionsMs()
        {
            return GetReportRateOptionsUs().Where(u => u >= 1000 && u % 1000 == 0).Select(u => u / 1000).ToList();
        }

        /// <summary>Current report interval in ms (1 ms = 1000 Hz); 0 if the mouse runs faster than 1000 Hz (see GetReportRateUs).</summary>
        public int GetReportRateMs()
        {
            int us = GetReportRateUs();
            return us >= 1000 ? us / 1000 : 0;
        }

        /// <summary>Sets the report interval in ms. See SetReportRateUs for the onboard-mode rule. Returns read-back in ms (0 = sub-ms).</summary>
        public int SetReportRateMs(int ms, bool allowHostMode = false)
        {
            lock (sync)
            {
                if (!GetReportRateOptionsMs().Contains(ms)) throw new DeviceException(string.Format("{0} ms report rate is not supported by this mouse", ms));
                int us = SetReportRateUs(ms * 1000, allowHostMode);
                return us >= 1000 ? us / 1000 : 0;
            }
        }

        public static int MsToHz(int ms) { return ms <= 0 ? 0 : 1000 / ms; }
        public static int UsToHz(int us) { return us <= 0 ? 0 : 1000000 / us; }

        // ------------------------------------------------------------------ onboard profiles (0x8100) - mode only

        /// <summary>1 = onboard (profiles stored on the mouse drive DPI/rate/buttons), 2 = host (software controls). 0 if not supported.</summary>
        public int GetOnboardMode()
        {
            lock (sync)
            {
                if (!HasFeature(F_ONBOARD_PROFILES)) return 0;
                return Call(F_ONBOARD_PROFILES, 0x20)[0];
            }
        }

        /// <summary>Switches onboard (1) / host (2) mode. Only toggles the mode - never touches stored profiles.
        /// Remembers the first original mode in OriginalOnboardMode so the caller can restore it.</summary>
        public void SetOnboardMode(int mode)
        {
            if (mode != ModeOnboard && mode != ModeHost) throw new ArgumentOutOfRangeException("mode");
            lock (sync)
            {
                int cur = GetOnboardMode();
                if (cur == 0) throw new DeviceException("This mouse has no onboard profiles");
                if (OriginalOnboardMode == null) OriginalOnboardMode = cur;
                if (cur == mode) return;
                Call(F_ONBOARD_PROFILES, 0x10, (byte)mode);
            }
        }

        /// <summary>Active onboard profile number (0x8100 getCurrentProfile), read only. 0 if unknown.</summary>
        public int GetActiveProfile()
        {
            lock (sync)
            {
                if (!HasFeature(F_ONBOARD_PROFILES)) return 0;
                var r = Call(F_ONBOARD_PROFILES, 0x40);
                return (r[0] << 8) | r[1];
            }
        }

        // ------------------------------------------------------------------ lighting (0x8070 / 0x8071) - static colour only, UNTESTED

        const int EffectStatic = 0x0001;   // Solaar hidpp20.LEDEffects[0x01] "Static": {color: 0, ramp: 3}

        /// <summary>Reads zone and effect tables (read-only): 0x8070 getInfo fn 0x00, zoneInfo fn 0x10 [z][FF][00], effectInfo fn 0x20 [z][e][00];
        /// 0x8071 getInfo fn 0x00 [FF][FF][00], zoneInfo fn 0x00 [z][FF][00] (+1 offset), effectInfo fn 0x00 [z][e][00]. (Solaar hidpp20.py)</summary>
        List<MouseLedZone> ReadLedZones()
        {
            bool rgb = LightingFeature == F_RGB_EFFECTS;
            int f = LightingFeature;
            int count = rgb ? Call(f, 0x00, 0xFF, 0xFF, 0x00)[2] : Call(f, 0x00)[0];
            var zones = new List<MouseLedZone>();
            for (int z = 0; z < count && z < 16; z++)
            {
                var zi = rgb ? Call(f, 0x00, (byte)z, 0xFF, 0x00) : Call(f, 0x10, (byte)z, 0xFF, 0x00);
                int off = rgb ? 1 : 0;
                var zone = new MouseLedZone { Index = z, Location = (zi[1 + off] << 8) | zi[2 + off], EffectCount = zi[3 + off] };
                for (int e = 0; e < zone.EffectCount && e < 32; e++)
                {
                    var ei = rgb ? Call(f, 0x00, (byte)z, (byte)e, 0x00) : Call(f, 0x20, (byte)z, (byte)e, 0x00);
                    int id = (ei[2] << 8) | ei[3];
                    zone.EffectIds.Add(id);
                    if (id == EffectStatic && zone.StaticEffectIndex < 0) zone.StaticEffectIndex = e;
                }
                zones.Add(zone);
            }
            return zones;
        }

        /// <summary>0x8070 setZoneEffect params for Static (Solaar LEDZoneSetting: [zone][effectIndex] + LEDEffectSetting bytes
        /// [R][G][B][ramp=0][0 x6]; byte 12 stays 0 = not persisted).</summary>
        public static byte[] ColorLedStaticParams(int zone, int effectIndex, byte r, byte g, byte b)
        {
            var p = new byte[12];
            p[0] = (byte)zone; p[1] = (byte)effectIndex; p[2] = r; p[3] = g; p[4] = b;
            return p;
        }

        /// <summary>0x8071 setRgbClusterEffect params for Static (Solaar RGBEffectSetting: prefix [zone], [effectIndex] + 10 bytes, suffix [01]).</summary>
        public static byte[] RgbEffectsStaticParams(int zone, int effectIndex, byte r, byte g, byte b)
        {
            var p = new byte[13];
            p[0] = (byte)zone; p[1] = (byte)effectIndex; p[2] = r; p[3] = g; p[4] = b; p[12] = 0x01;
            return p;
        }

        int? originalLedControl;   // 0x8070 LEDControl value before we took it
        bool rgbClaimed;
        bool rgbChangedMode;

        /// <summary>Sets a static colour on one zone (or all zones with zone = -1). Takes software control of the LEDs first
        /// (0x8070 LEDControl = 1; 0x8071 host mode + SetSWControl [01 03 04]). NOT verified on hardware.
        /// Call ReleaseLighting() to hand the LEDs back to the mouse.</summary>
        public void SetStaticColor(int zone, byte r, byte g, byte b)
        {
            lock (sync)
            {
                if (!HasLighting) throw new DeviceException("This mouse has no colour lighting");
                var targets = LightingZones.Where(z => z.StaticEffectIndex >= 0 && (zone < 0 || z.Index == zone)).ToList();
                if (targets.Count == 0) throw new DeviceException("That lighting zone cannot show a static colour");
                if (LightingFeature == F_COLOR_LED_EFFECTS)
                {
                    if (originalLedControl == null) originalLedControl = Call(F_COLOR_LED_EFFECTS, 0x70)[0];
                    Call(F_COLOR_LED_EFFECTS, 0x80, 0x01);
                    foreach (var z in targets) Call(F_COLOR_LED_EFFECTS, 0x30, ColorLedStaticParams(z.Index, z.StaticEffectIndex, r, g, b));
                }
                else
                {
                    if (!rgbClaimed)
                    {
                        if (hasOnboard && GetOnboardMode() == ModeOnboard) { SetOnboardMode(ModeHost); rgbChangedMode = true; }
                        Call(F_RGB_EFFECTS, 0x50, 0x01, 0x03, 0x04);   // rgb_power.SW_ACTIVE
                        rgbClaimed = true;
                    }
                    foreach (var z in targets) Call(F_RGB_EFFECTS, 0x10, RgbEffectsStaticParams(z.Index, z.StaticEffectIndex, r, g, b));
                }
            }
        }

        /// <summary>Hands the LEDs back to the mouse firmware (restores the LEDControl value / SW release + onboard mode we changed).</summary>
        public void ReleaseLighting()
        {
            lock (sync)
            {
                if (LightingFeature == F_COLOR_LED_EFFECTS && originalLedControl != null)
                {
                    Call(F_COLOR_LED_EFFECTS, 0x80, (byte)originalLedControl.Value);
                    originalLedControl = null;
                }
                else if (LightingFeature == F_RGB_EFFECTS && rgbClaimed)
                {
                    Call(F_RGB_EFFECTS, 0x50, 0x01, 0x00, 0x00);   // rgb_power.SW_RELEASE
                    rgbClaimed = false;
                    if (rgbChangedMode) { SetOnboardMode(ModeOnboard); rgbChangedMode = false; }
                }
            }
        }

        // ------------------------------------------------------------------

        public void Dispose()
        {
            if (closed) return;
            closed = true;                     // new requests now fail with DeviceException
            lock (sync)                        // wait for an in-flight request of this mouse
            {
                if (link != null) { link.Release(); link = null; }
            }
        }
    }
}
