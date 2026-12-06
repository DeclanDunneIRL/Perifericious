// CorsairBragi.cs - Corsair "Bragi" wireless/wired headsets (VOID v2, VOID MAX v2, HS80 MAX, Virtuoso MAX,
// Virtuoso RGB Wireless / XT / SE, HS80 RGB Wireless) over one generic IHeadset implementation (C# 5).
//
// Frame  (Windows output report 0x02, 64 bytes): [02][addr][cmd][prop][00][value LE ...]
// Reply  (input report 0x01):                    [01][addr-8][cmd][status][value LE ...]
//   cmd 0x01 = SET, 0x02 = GET, 0x0D = open handle, 0x06 = write data; status 0x00 = ok, 0x05 = unsupported.
//   addr 0x08 = device on the USB cable (or the receiver itself), 0x09 = headset through the receiver.
//
// Protocol references (fetched 2026-12-02; see docs/Corsair.md for the full per-model table):
//   Sapd/HeadsetControl  lib/devices/corsair_void_v2w.hpp      (VOID v2 2A08, Virtuoso MAX 2A02, HS80 MAX 0A97: framing,
//                                                               ANC 0xD1 + sidetone 0x46/0x47, sleep 0x0D/0x0E, mic 0xA6,
//                                                               battery plausibility retries)
//                        lib/devices/corsair_virtuoso_xt.hpp   (Virtuoso XT 0A64/0A62, SE 0A3E/0A3D: sidetone 0x46 = 1 ON,
//                                                               wired XT answers on 0x08, wired SE on 0x09, battery probe)
//   jurkovic-nikola/OpenLinkHub src/devices/devices.go         (PID table)
//     voidV2dongle, hs80maxdongle, virtuosomaxdongle, headsetdongle  (receiver PID -> paired headset PID, endpoint 0x09)
//     voidV2W, hs80maxW, virtuosomaxW                         (alt lighting: open 0D 00 22, write 06 00 [len] 12 00 [packet])
//     virtuosorgbXTW(U), virtuosoW(U), virtuosoSEW(U), hs80rgbW(U) (lighting: open 0D 00 01, write 06 00 [len] [9-byte planar],
//                                                               wired sleep also on prop 0x37, XT mic prop 0x8E)
//   ckb-next src/daemon/bragi_proto.h                          (command / property / resource IDs: 0x01 lighting, 0x22 alt lighting)
// Only the VOID WIRELESS v2 (1B1C:2A08 / 2A09) is verified on hardware by this project; its frames are unchanged from the
// verified CorsairVoid.cs prototype.
// The per-model table is data: devices\corsair-bragi\*.json model packs (embedded at build time, plus local packs), validated
// by FromPack(). Packs only choose among the family's constants (property IDs, addresses, lighting layouts) below.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    /// <summary>How a model's colour packet is laid out.</summary>
    public enum BragiLighting
    {
        None,
        /// <summary>Resource 0x22 ("alt lighting"), data type 12 00, R,G,B interleaved at each zone offset.</summary>
        AltInterleaved,
        /// <summary>Resource 0x01, no data type, 9 bytes planar: R[0..2] G[3..5] B[6..8], one byte per LED per plane.</summary>
        Planar
    }

    /// <summary>What to do with ANC (prop 0xD1) around a sidetone change.</summary>
    public enum BragiAnc
    {
        None,
        /// <summary>HeadsetControl corsair_void_v2w.hpp: always write ANC = (sidetone off ? 1 : 0) first; 0x05 is ignored.</summary>
        AlwaysWriteOffByte,
        /// <summary>OpenLinkHub virtuosomaxW: ANC must be 0 for sidetone; leave the user's ANC mode alone when sidetone goes off.</summary>
        OffWhenEnabling
    }

    /// <summary>Protocol description of one Corsair Bragi headset model (the data table).</summary>
    public sealed class BragiModel : IHostEqSource
    {
        public SupportedModel Info;
        public int[] ReceiverPids = new int[0];    // dongles dedicated to this model (USB PIDs)
        public int[] CablePids = new int[0];       // the headset itself on USB (USB PIDs)
        public int[] HeadsetIds = new int[0];      // values the headset reports for prop 0x12 (product ID) through a receiver
        public byte[] CableAddrs = { 0x08 };       // address(es) to probe on the cable route, in order
        public bool Sidetone;
        public bool SidetoneOnIsOne;               // prop 0x46: VOID/MAX family 0 = on; Virtuoso XT 1 = on (inverted)
        public BragiAnc Anc;
        public byte MicProp;                       // 0xA6 / 0x8E; 0 = none
        public bool WiredSleepProp37;              // OpenLinkHub *WU: cable route also writes timeout to prop 0x37
        public BragiLighting Lighting;
        public int PacketLength;                   // alt lighting packet length (20 or 8); planar = 9
        public string[] Zones = new string[0];
        public int[] ZoneOffsets = new int[0];     // alt: byte offset of R; planar: LED index 0..2
        public string Quirks = "";
        /// <summary>Windows playback device name for the host EQ (pack key "eq_device"); null = no EQ card.</summary>
        public string EqDevice;
        public string EqDeviceName { get { return EqDevice; } }

        public HeadsetCaps BuildCaps()
        {
            var c = new HeadsetCaps();
            c.Battery = true; c.Charging = true; c.Firmware = true;
            c.Sidetone = Sidetone;
            c.AutoOff = true;
            c.AutoOffChoices = null;
            c.MicState = MicProp != 0;
            c.ChatMix = false;
            c.Lighting = Lighting != BragiLighting.None && Zones.Length > 0;
            c.LightingZones = c.Lighting ? (string[])Zones.Clone() : null;
            c.Eq = !string.IsNullOrEmpty(EqDevice);
            return c;
        }

        public override string ToString() { return Info.ToString(); }
    }

    /// <summary>Result of one discovery pass (CorsairBragiHeadset.Probe()).</summary>
    public sealed class BragiProbeResult
    {
        /// <summary>Headsets that answered (present and awake). The caller owns and must dispose them.</summary>
        public List<IHeadset> Headsets = new List<IHeadset>();
        /// <summary>Receivers that are plugged in but whose headset did not answer (off, asleep or out of range), e.g. "VOID WIRELESS v2 (1B1C:2A08)".</summary>
        public List<string> AsleepReceivers = new List<string>();
        /// <summary>Corsair Bragi devices that answered with a product ID this module does not know (not opened, nothing written).</summary>
        public List<string> Unrecognised = new List<string>();
        public bool AnyReceiverPresent { get { return AsleepReceivers.Count > 0 || Headsets.Any(h => h.Route == "Wireless"); } }
        public bool HeadsetAsleep { get { return Headsets.Count == 0 && AsleepReceivers.Count > 0; } }
        public DateTime TimeUtc = DateTime.UtcNow;
    }

    public sealed class CorsairBragiHeadset : IHeadset, IHeadsetControlMode, IStateSnapshot
    {
        internal const int Vid = 0x1B1C;
        const int BragiUsagePage = 0xFF42, BragiUsage = 0x01;
        internal const byte AddrLocal = 0x08, AddrHeadsetViaReceiver = 0x09;
        internal const byte CmdSet = 0x01, CmdGet = 0x02;
        const int ReplyTimeoutMs = 1500;

        // Property IDs (HeadsetControl corsair_void_v2w.hpp / corsair_virtuoso_xt.hpp, ckb-next bragi_proto.h)
        internal const byte PropBrightness = 0x02, PropMode = 0x03, PropSleepEnabled = 0x0D, PropSleepTimeout = 0x0E,
                   PropBattery = 0x0F, PropChargeState = 0x10, PropPid = 0x12, PropFirmware = 0x13,
                   PropWiredSleepTimeout = 0x37, PropSidetoneMute = 0x46, PropSidetoneLevel = 0x47,
                   PropMicXt = 0x8E, PropMicBoom = 0xA6, PropAnc = 0xD1;
        internal const byte ResLighting = 0x01, ResAltLighting = 0x22;   // bragi_proto.h BRAGI_RES_LIGHTING / BRAGI_RES_ALT_LIGHTING

        // ------------------------------------------------------------------ model table

        /// <summary>Driver / model-pack family id.</summary>
        public const string DriverId = "corsair-bragi";

        /// <summary>Pack keys this family understands (besides PackEntry.CommonKeys).</summary>
        public static readonly string[] PackKeys =
            { "receivers", "cables", "headset_ids", "cable_addrs", "sidetone", "anc", "mic_prop", "wired_sleep_prop37", "lighting", "quirks", "eq_device" };

        /// <summary>Validates a pack "eq_device" value: the Windows playback device name written into the Equalizer APO config.</summary>
        public static string EqDeviceFromPack(PackEntry e) { return ModelPacks.EqDeviceName(e); }

        static readonly BragiModel[] table = BuildTable();   // after PackKeys: static fields initialise in text order

        // The per-model table lives in model packs: devices\corsair-bragi\*.json (embedded) + local packs. Built-in first,
        // verified models first, then by file name. A model whose PIDs / headset IDs collide with an earlier one is rejected.
        static BragiModel[] BuildTable()
        {
            var parsed = ModelPacks.Parse(DriverId, FromPack);
            var ordered = parsed.Select((m, i) => new { m, i })
                                .OrderBy(x => x.m.Info.FromLocalFile ? 1 : 0).ThenBy(x => x.m.Info.VerifiedOnHardware ? 0 : 1).ThenBy(x => x.i)
                                .Select(x => x.m);
            var list = new List<BragiModel>();
            var usb = new Dictionary<int, string>(); var ids = new Dictionary<int, string>();
            foreach (var m in ordered)
            {
                string clash = null;
                foreach (var p in m.ReceiverPids.Concat(m.CablePids)) if (usb.ContainsKey(p)) { clash = string.Format("USB PID 0x{0:X4} is already used by {1}", p, usb[p]); break; }
                if (clash == null) foreach (var p in m.HeadsetIds) if (ids.ContainsKey(p) && ids[p] != m.Info.Name) { clash = string.Format("headset ID 0x{0:X4} is already used by {1}", p, ids[p]); break; }
                if (clash != null) { RejectPack(m, clash); continue; }
                foreach (var p in m.ReceiverPids.Concat(m.CablePids)) usb[p] = m.Info.Name;
                foreach (var p in m.HeadsetIds) ids[p] = m.Info.Name;
                list.Add(m);
            }
            return list.ToArray();
        }

        static void RejectPack(BragiModel m, string why)
        {
            var e = ModelPacks.For(DriverId).FirstOrDefault(x => x.File == m.Info.PackFile && x.Name == m.Info.Name);
            if (e != null) ModelPacks.Reject(e, why);
        }

        static int[] Pids(PackEntry e, string key)
        {
            var v = e.Ints(key) ?? new int[0];
            foreach (var p in v) if (p <= 0 || p > 0xFFFF) throw new PackException("\"" + key + "\": 0x" + p.ToString("X") + " is not a USB product ID");
            return v.Distinct().ToArray();
        }

        /// <summary>Validates one model pack entry against what this protocol can do and turns it into a table row.
        /// Every byte the module sends stays a family constant; a pack only selects among them.</summary>
        public static BragiModel FromPack(PackEntry e)
        {
            e.AllowOnly(PackKeys);
            var info = e.NewModel(DeviceKind.Headset, DriverId);
            if (info.Vid != Vid) throw new PackException("\"vid\" must be 0x1B1C (Corsair) for the corsair-bragi driver");
            if (info.Kind != DeviceKind.Headset) throw new PackException("the corsair-bragi driver only drives headsets");
            var m = new BragiModel();
            m.ReceiverPids = Pids(e, "receivers");
            m.CablePids = Pids(e, "cables");
            m.HeadsetIds = Pids(e, "headset_ids");
            if (m.ReceiverPids.Length == 0 && m.CablePids.Length == 0) throw new PackException("needs at least one of \"receivers\" or \"cables\"");
            if (m.HeadsetIds.Length == 0) m.HeadsetIds = m.CablePids;
            var addrs = e.Ints("cable_addrs") ?? new[] { (int)AddrLocal };
            if (addrs.Length == 0 || addrs.Any(a => a != AddrLocal && a != AddrHeadsetViaReceiver)) throw new PackException("\"cable_addrs\" may only contain 0x08 and 0x09");
            m.CableAddrs = addrs.Select(a => (byte)a).Distinct().ToArray();

            string st = (e.Str("sidetone", false) ?? "none").ToLowerInvariant();
            if (st == "none") m.Sidetone = false;
            else if (st == "on-is-zero") { m.Sidetone = true; m.SidetoneOnIsOne = false; }
            else if (st == "on-is-one") { m.Sidetone = true; m.SidetoneOnIsOne = true; }
            else throw new PackException("\"sidetone\" must be none, on-is-zero or on-is-one");

            string anc = (e.Str("anc", false) ?? "none").ToLowerInvariant();
            if (anc == "none") m.Anc = BragiAnc.None;
            else if (anc == "always-write-off-byte") m.Anc = BragiAnc.AlwaysWriteOffByte;
            else if (anc == "off-when-enabling") m.Anc = BragiAnc.OffWhenEnabling;
            else throw new PackException("\"anc\" must be none, always-write-off-byte or off-when-enabling");
            if (m.Anc != BragiAnc.None && !m.Sidetone) throw new PackException("\"anc\" only matters for models with sidetone");

            int mic = e.Int("mic_prop", 0);
            if (mic != 0 && mic != PropMicBoom && mic != PropMicXt) throw new PackException("\"mic_prop\" must be null, 0xA6 or 0x8E");
            m.MicProp = (byte)mic;
            m.WiredSleepProp37 = e.Bool("wired_sleep_prop37", false);

            var lt = e.Obj("lighting");
            m.Lighting = BragiLighting.None; m.Zones = new string[0]; m.ZoneOffsets = new int[0];
            if (lt != null)
            {
                foreach (var k in lt.Keys) if (k != "layout" && k != "length" && k != "zones") throw new PackException("\"lighting\": unknown key \"" + k + "\"");
                string layout = (Json.Str(Json.Get(lt, "layout")) ?? "none").ToLowerInvariant();
                if (layout == "alt") m.Lighting = BragiLighting.AltInterleaved;
                else if (layout == "planar") m.Lighting = BragiLighting.Planar;
                else if (layout != "none") throw new PackException("\"lighting.layout\" must be none, alt or planar");
                if (m.Lighting != BragiLighting.None)
                {
                    int len = Json.Get(lt, "length") == null ? 0 : Json.Int(Json.Get(lt, "length"));
                    if (m.Lighting == BragiLighting.Planar && len != 9) throw new PackException("planar lighting packets are 9 bytes");
                    if (m.Lighting == BragiLighting.AltInterleaved && (len < 3 || len > 54)) throw new PackException("alt lighting \"length\" must be 3-54");
                    m.PacketLength = len;
                    var zl = Json.Get(lt, "zones") as List<object>;
                    if (zl == null || zl.Count == 0 || zl.Count > 16) throw new PackException("\"lighting.zones\" must list 1-16 zones");
                    var names = new List<string>(); var offs = new List<int>();
                    foreach (var zo in zl)
                    {
                        var z = zo as Dictionary<string, object>;
                        if (z == null) throw new PackException("each lighting zone must be { \"name\": ..., \"offset\": ... }");
                        string zn = Json.Str(Json.Get(z, "name"));
                        if (string.IsNullOrEmpty(zn)) throw new PackException("a lighting zone has no name");
                        int o = Json.Int(Json.Get(z, "offset"));
                        if (m.Lighting == BragiLighting.Planar ? (o < 0 || o > 2) : (o < 0 || o + 2 >= len))
                            throw new PackException("lighting zone \"" + zn + "\": offset " + o + " does not fit the packet");
                        if (offs.Contains(o)) throw new PackException("two lighting zones use offset " + o);
                        names.Add(zn); offs.Add(o);
                    }
                    m.Zones = names.ToArray(); m.ZoneOffsets = offs.ToArray();
                }
            }
            m.Quirks = e.Str("quirks", false) ?? "";
            m.EqDevice = EqDeviceFromPack(e);
            info.Pids = m.ReceiverPids.Concat(m.CablePids).ToArray();
            info.Notes = info.Notes ?? (m.Quirks.Length > 0 ? m.Quirks : null);
            if (string.IsNullOrEmpty(info.Capabilities))
            {
                var c = new List<string> { "battery", "charging", "firmware" };
                if (m.Sidetone) c.Add("sidetone");
                c.Add("auto-off");
                if (m.MicProp == PropMicBoom) c.Add("mic boom"); else if (m.MicProp == PropMicXt) c.Add("mic mute");
                if (m.Lighting != BragiLighting.None) c.Add("lighting (" + m.Zones.Length + " zone" + (m.Zones.Length == 1 ? "" : "s") + ")");
                if (m.EqDevice != null) c.Add("host EQ");
                info.Capabilities = string.Join(", ", c);
            }
            info.Protocol = m;
            m.Info = info;
            return m;
        }

        /// <summary>Generic Corsair headset receivers (OpenLinkHub headsetdongle, devices.go "HEADSET DONGLE"): the paired model
        /// is identified from the headset's prop 0x12 answer. 0A64 (XT) and 0A3E (SE) are also listed here by OpenLinkHub.</summary>
        internal static readonly int[] SharedReceiverPids = { 0x0A64, 0x0A6B, 0x0A44, 0x0A42, 0x0A73, 0x0A3E, 0x0A40 };

        /// <summary>The protocol table (one entry per model).</summary>
        public static IEnumerable<BragiModel> Table { get { return table; } }

        /// <summary>Catalog entries for every model this module can drive. Only VOID WIRELESS v2 is VerifiedOnHardware.</summary>
        public static IEnumerable<SupportedModel> Models { get { return table.Select(t => t.Info); } }

        internal static BragiModel ModelByName(string name) { return table.First(t => t.Info.Name == name); }
        internal static BragiModel VoidV2
        {
            get
            {
                var v = table.FirstOrDefault(t => t.ReceiverPids.Contains(0x2A08));
                if (v == null) throw new DeviceException("The VOID WIRELESS v2 model pack is missing");
                return v;
            }
        }

        static BragiModel ByHeadsetId(int id) { return table.FirstOrDefault(t => t.HeadsetIds.Contains(id)); }

        /// <summary>All USB PIDs this module may open (receivers + cables + shared receivers).</summary>
        public static int[] AllUsbPids
        {
            get { return table.SelectMany(t => t.ReceiverPids.Concat(t.CablePids)).Concat(SharedReceiverPids).Distinct().ToArray(); }
        }

        static bool IsReceiverPid(int pid) { return SharedReceiverPids.Contains(pid) || table.Any(t => t.ReceiverPids.Contains(pid)); }

        // ------------------------------------------------------------------ instance

        readonly object sync = new object();
        readonly HidDevice dev;
        readonly byte addr;
        readonly bool viaReceiver;
        readonly string route;
        readonly BragiModel model;
        readonly HeadsetCaps caps;
        readonly int usbPid;
        bool disposed;

        internal sealed class Reply
        {
            public byte Status;
            public uint Value;                 // bytes 4..7 little-endian
            public byte B0, B1, B2, B3;        // bytes 4..7 individually
        }

        CorsairBragiHeadset(HidDevice d, byte a, bool receiver, BragiModel m, int pid)
        {
            dev = d; addr = a; viaReceiver = receiver; route = receiver ? "Wireless" : "USB cable"; model = m; usbPid = pid;
            caps = m.BuildCaps();
        }

        public SupportedModel Model { get { return model.Info; } }
        public BragiModel Protocol { get { return model; } }
        public HeadsetCaps Caps { get { return caps; } }
        public string Route { get { return route; } }
        /// <summary>USB PID of the opened receiver or cable device.</summary>
        public int UsbPid { get { return usbPid; } }
        public byte Address { get { return addr; } }
        int reportedId;
        /// <summary>Product ID the headset reported for prop 0x12 when it was opened.</summary>
        public int ReportedHeadsetId { get { return reportedId; } }

        // ------------------------------------------------------------------ discovery

        static readonly object probeSync = new object();
        static BragiProbeResult lastProbe = new BragiProbeResult();

        /// <summary>Result of the most recent Probe()/OpenAll() (thread-safe snapshot; Headsets in it may have been disposed by the caller).</summary>
        public static BragiProbeResult LastProbeStatus { get { lock (probeSync) return lastProbe; } }

        internal static int PidFromPath(string path)
        {
            int i = path.IndexOf("pid_", StringComparison.OrdinalIgnoreCase);
            int v;
            if (i < 0 || i + 8 > path.Length) return -1;
            return int.TryParse(path.Substring(i + 4, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out v) ? v : -1;
        }

        static string MiFromPath(string path)
        {
            int i = path.IndexOf("mi_", StringComparison.OrdinalIgnoreCase);
            return i < 0 || i + 5 > path.Length ? "" : path.Substring(i, 5);
        }

        /// <summary>Bragi collections (UsagePage 0xFF42 / Usage 1) of known Corsair headset PIDs. HID enumeration only, no traffic.
        /// Pass a PID filter to restrict it.</summary>
        internal static List<HidInfo> FindBragi(Func<int, bool> pidFilter)
        {
            var known = AllUsbPids;
            return Hid.Find("vid_1b1c").Where(i => i.UsagePage == BragiUsagePage && i.Usage == BragiUsage)
                      .Where(i => { int p = PidFromPath(i.Path); return known.Contains(p) && (pidFilter == null || pidFilter(p)); })
                      .ToList();
        }

        /// <summary>True when any known Corsair headset receiver is plugged in (enumeration only, ~10 ms).</summary>
        public static bool IsAnyReceiverPresent
        {
            get { try { return FindBragi(IsReceiverPid).Count > 0; } catch { return false; } }
        }

        static string Label(BragiModel m, int pid)
        {
            return (m != null ? m.Info.Name : "Corsair headset receiver") + string.Format(" (1B1C:{0:X4})", pid);
        }

        /// <summary>Opens every present and awake Bragi headset (wireless receivers first, then cables).
        /// Blocks ~40 ms per awake headset, up to ~1.5 s per receiver whose headset is asleep. Updates LastProbeStatus.</summary>
        public static List<IHeadset> OpenAll() { return Probe().Headsets; }

        /// <summary>Like OpenAll() but returns the full result (asleep receivers, unrecognised devices).</summary>
        public static BragiProbeResult Probe() { return Probe(null); }

        /// <summary>Probe restricted to the given USB PIDs (null = all known). Read-only traffic: GET 0x12 (product ID), and for
        /// non-VOID-v2 models GET 0x0F (battery) as a liveness check like HeadsetControl corsair_virtuoso_xt.hpp resolveTarget().</summary>
        internal static BragiProbeResult Probe(int[] onlyPids)
        {
            var res = new BragiProbeResult();
            List<HidInfo> infos;
            try { infos = FindBragi(onlyPids == null ? (Func<int, bool>)null : (p => onlyPids.Contains(p))); }
            catch { infos = new List<HidInfo>(); }
            foreach (var g in GroupDevices(infos))
            {
                var hs = OpenGroup(g, res);
                if (hs != null) res.Headsets.Add(hs);
            }
            lock (probeSync) lastProbe = res;
            return res;
        }

        /// <summary>True for a Bragi collection (UsagePage 0xFF42 / Usage 1) of a PID in the table (passive check on HidInfo).</summary>
        internal static bool IsBragiCollection(HidInfo i)
        {
            return i != null && i.UsagePage == BragiUsagePage && i.Usage == BragiUsage && AllUsbPids.Contains(PidFromPath(i.Path));
        }

        /// <summary>One group per USB device (PID + interface); receivers before cables; within that, table order. No I/O.</summary>
        internal static List<List<HidInfo>> GroupDevices(IEnumerable<HidInfo> bragiCollections)
        {
            return bragiCollections.GroupBy(i => PidFromPath(i.Path).ToString("X4") + MiFromPath(i.Path))
                                   .OrderBy(g => IsReceiverPid(PidFromPath(g.First().Path)) ? 0 : 1)
                                   .ThenBy(g => OrderKey(PidFromPath(g.First().Path)))
                                   .Select(g => g.ToList()).ToList();
        }

        /// <summary>The model a group's USB PID decides (dedicated receiver / cable), or null for a shared receiver.</summary>
        internal static BragiModel FixedModelOf(int pid)
        {
            return IsReceiverPid(pid) ? table.FirstOrDefault(t => t.ReceiverPids.Contains(pid)) : table.FirstOrDefault(t => t.CablePids.Contains(pid));
        }

        internal static bool IsReceiver(int pid) { return IsReceiverPid(pid); }

        /// <summary>Opens the headset behind one USB device (group of its Bragi collections), or null. Read-only traffic:
        /// GET 0x12 (product ID), and for non-VOID-v2 models GET 0x0F (battery). A plugged-in receiver whose headset does not
        /// answer is added to res.AsleepReceivers; an unknown product ID to res.Unrecognised (nothing is written).</summary>
        internal static CorsairBragiHeadset OpenGroup(List<HidInfo> g, BragiProbeResult res)
        {
            int pid = PidFromPath(g.First().Path);
            bool receiver = IsReceiverPid(pid);
            BragiModel fixedModel = FixedModelOf(pid);
            byte[] addrs = receiver ? new[] { AddrHeadsetViaReceiver }
                                    : (fixedModel != null ? fixedModel.CableAddrs : new[] { AddrLocal });
            bool unrecognised = false;
            foreach (var info in g)
            {
                if (unrecognised) break;
                foreach (var a in addrs)
                {
                    var d = HidDevice.Open(info);
                    if (d == null) break;
                    var probeModel = fixedModel ?? VoidV2;    // transport only until the model is known
                    var hs = new CorsairBragiHeadset(d, a, receiver, probeModel, pid);
                    Reply probe = null;
                    try { probe = hs.Get(PropPid); } catch { }
                    if (probe == null || probe.Status != 0) { hs.Dispose(); continue; }
                    int reported = (int)(probe.Value & 0xFFFF);
                    // Dedicated receiver / cable: the USB PID decides. A PID that is also a generic (shared) receiver - 0A64 (XT),
                    // 0A3E (SE) - only keeps its fixed model when the headset reports one of that model's IDs; otherwise the
                    // headset's own product ID decides (and an unknown ID means nothing is written).
                    bool shared = SharedReceiverPids.Contains(pid);
                    BragiModel m = fixedModel != null && (!shared || fixedModel.HeadsetIds.Contains(reported)) ? fixedModel : ByHeadsetId(reported);
                    if (m == null)
                    {
                        hs.Dispose();
                        res.Unrecognised.Add(string.Format("Corsair headset 1B1C:{0:X4} via {1:X4} (not in the model table)", reported, pid));
                        unrecognised = true;
                        break;
                    }
                    if (m != probeModel) hs = new CorsairBragiHeadset(d, a, receiver, m, pid);   // same open handle
                    hs.reportedId = reported;
                    if (m != VoidV2)
                    {
                        // A receiver may answer identity properties for itself; require a battery answer too.
                        Reply bat = null;
                        try { bat = hs.Get(PropBattery); } catch { }
                        if (bat == null || bat.Status != 0) { hs.Dispose(); continue; }
                    }
                    return hs;
                }
            }
            if (!unrecognised && receiver) res.AsleepReceivers.Add(Label(fixedModel, pid));
            return null;
        }

        static int OrderKey(int pid)
        {
            for (int i = 0; i < table.Length; i++)
                if (table[i].ReceiverPids.Contains(pid) || table[i].CablePids.Contains(pid)) return i;
            return table.Length;
        }

        // ------------------------------------------------------------------ frames (pure, unit-tested)

        internal static byte[] BuildRequest(byte target, byte[] body)
        {
            if (body.Length > 62) throw new ArgumentException("Bragi frame too long");
            var req = new byte[64];
            req[0] = 0x02; req[1] = target;
            Array.Copy(body, 0, req, 2, body.Length);
            return req;
        }

        internal static byte[] GetBody(byte prop) { return new byte[] { CmdGet, prop, 0x00 }; }

        internal static byte[] SetBody(byte prop, byte[] value)
        {
            var b = new byte[3 + value.Length];
            b[0] = CmdSet; b[1] = prop;
            Array.Copy(value, 0, b, 3, value.Length);
            return b;
        }

        internal static byte[] RawBody(byte cmd, byte[] args)
        {
            var b = new byte[args.Length + 1];
            b[0] = cmd; Array.Copy(args, 0, b, 1, args.Length);
            return b;
        }

        internal static byte[] U16(int v) { return new[] { (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF) }; }
        internal static byte[] U32(long v) { return new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) }; }

        static byte Scale(byte c, int brightness)
        {
            // Convert.ToByte(double) rounds half-to-even, exactly like the prototype's PowerShell [byte] cast.
            return Convert.ToByte(c * brightness / 100.0);
        }

        /// <summary>The model's colour packet from one colour per zone (missing zones = black, alpha ignored), scaled by brightness 0-100.</summary>
        internal static byte[] BuildColorPacket(BragiModel m, Color[] zoneColors, int brightness)
        {
            if (m.Lighting == BragiLighting.None) throw new NotSupportedException(m.Info.Name + " has no lighting control");
            if (brightness < 0) brightness = 0;
            if (brightness > 100) brightness = 100;
            var data = new byte[m.PacketLength];
            for (int z = 0; z < m.Zones.Length; z++)
            {
                Color c = (zoneColors != null && z < zoneColors.Length) ? zoneColors[z] : Colors.Black;
                byte r = Scale(c.R, brightness), g = Scale(c.G, brightness), b = Scale(c.B, brightness);
                int o = m.ZoneOffsets[z];
                if (m.Lighting == BragiLighting.AltInterleaved) { data[o] = r; data[o + 1] = g; data[o + 2] = b; }
                else { data[o] = r; data[3 + o] = g; data[6 + o] = b; }
            }
            return data;
        }

        /// <summary>Raw cmd 0x0D args: open lighting handle 0 on resource 0x22 (alt) or 0x01.</summary>
        internal static byte[] OpenColorEndpointArgs(BragiModel m)
        {
            return new byte[] { 0x00, m.Lighting == BragiLighting.AltInterleaved ? ResAltLighting : ResLighting };
        }

        /// <summary>Raw cmd 0x06 args: [handle 00][len u32][data type 12 00 - alt lighting only][packet].</summary>
        internal static byte[] BuildColorWriteArgs(BragiModel m, byte[] packet)
        {
            var args = new List<byte>();
            args.Add(0x00);
            args.AddRange(U32(packet.Length));
            if (m.Lighting == BragiLighting.AltInterleaved) { args.Add(0x12); args.Add(0x00); }
            args.AddRange(packet);
            return args.ToArray();
        }

        /// <summary>The two 64-byte frames SetLighting sends (open endpoint, write colours), for dry-run checks.</summary>
        internal static byte[][] BuildLightingFrames(BragiModel m, byte target, Color[] zoneColors, int brightness)
        {
            return new[] {
                BuildRequest(target, RawBody(0x0D, OpenColorEndpointArgs(m))),
                BuildRequest(target, RawBody(0x06, BuildColorWriteArgs(m, BuildColorPacket(m, zoneColors, brightness)))) };
        }

        /// <summary>The SET bodies SetSidetone sends, in order (without the software-mode switch).</summary>
        internal static List<byte[]> SidetoneBodies(BragiModel m, int percent)
        {
            var list = new List<byte[]>();
            bool on = percent > 0;
            byte off = (byte)(on ? 0 : 1);
            if (m.Anc == BragiAnc.AlwaysWriteOffByte) list.Add(SetBody(PropAnc, new[] { off }));
            else if (m.Anc == BragiAnc.OffWhenEnabling && on) list.Add(SetBody(PropAnc, new byte[] { 0 }));
            byte sw = m.SidetoneOnIsOne ? (byte)(on ? 1 : 0) : off;
            list.Add(SetBody(PropSidetoneMute, new[] { sw }));
            if (on) list.Add(SetBody(PropSidetoneLevel, U16(percent * 10)));   // device range 0-1000, steps of 10
            return list;
        }

        /// <summary>The SET bodies SetAutoOff sends, in order (without the software-mode switch).</summary>
        internal static List<byte[]> AutoOffBodies(BragiModel m, int minutes, bool cable)
        {
            var list = new List<byte[]>();
            list.Add(SetBody(PropSleepEnabled, new[] { (byte)(minutes == 0 ? 0 : 1) }));
            if (minutes > 0)
            {
                list.Add(SetBody(PropSleepTimeout, U32((long)minutes * 60000)));
                if (cable && m.WiredSleepProp37) list.Add(SetBody(PropWiredSleepTimeout, U32((long)minutes * 60000)));
            }
            return list;
        }

        // ------------------------------------------------------------------ transport

        // Sends one frame and waits for the matching reply. Null on timeout / I/O failure. Caller holds 'sync'.
        Reply Exchange(byte[] body, int target)
        {
            if (disposed) throw new DeviceException("Headset connection is closed");
            byte t = target < 0 ? addr : (byte)target;
            byte cmd = body[0];
            var req = BuildRequest(t, body);
            dev.Flush();                                          // drop stale replies so answers can't shift
            if (!dev.Write(req)) return null;
            var deadline = DateTime.UtcNow.AddMilliseconds(ReplyTimeoutMs);
            for (int tries = 0; tries < 8; tries++)               // skip unrelated traffic (events, other apps)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) return null;
                var buf = dev.Read(left);
                if (buf == null || buf.Length < 8) return null;
                if (buf[0] == 0x01 && buf[2] == cmd && buf[1] == (byte)(t - 8))
                {
                    var r = new Reply();
                    r.Status = buf[3]; r.B0 = buf[4]; r.B1 = buf[5]; r.B2 = buf[6]; r.B3 = buf[7];
                    r.Value = (uint)(buf[4] | (buf[5] << 8) | (buf[6] << 16) | (buf[7] << 24));
                    return r;
                }
            }
            return null;
        }

        Reply Get(byte prop) { return Exchange(GetBody(prop), -1); }
        Reply Set(byte prop, byte[] value) { return Exchange(SetBody(prop, value), -1); }
        Reply Set(byte prop, byte[] value, int target) { return Exchange(SetBody(prop, value), target); }
        Reply Send(byte[] body) { return Exchange(body, -1); }
        Reply Raw(byte cmd, byte[] args) { return Exchange(RawBody(cmd, args), -1); }

        Reply ReadProp(byte prop)
        {
            var r = Get(prop);
            return (r == null || r.Status != 0) ? null : r;
        }

        static void AssertOk(Reply r, string what)
        {
            if (r == null) throw new DeviceException("Headset stopped answering (" + what + ") - is it on and in range?");
            if (r.Status != 0) throw new DeviceException(string.Format("Headset rejected {0} (status 0x{1:X2})", what, r.Status));
        }

        // Writes need software mode. Wireless: receiver first, then headset (HeadsetControl / OpenLinkHub do the same).
        void EnterSoftwareMode()
        {
            var mode = ReadProp(PropMode);
            if (mode != null && mode.Value == 2) return;
            if (viaReceiver) Set(PropMode, new byte[] { 2 }, AddrLocal);
            var r = Set(PropMode, new byte[] { 2 });
            if (r == null) throw new DeviceException("Headset is off or asleep - turn it on");
        }

        // ------------------------------------------------------------------ IHeadset

        /// <summary>Reads battery, charging, firmware, sidetone, auto-off, mic and mode (only what the model has). Read-only.</summary>
        public HeadsetStatus ReadStatus()
        {
            lock (sync)
            {
                var s = new HeadsetStatus();
                s.Route = route;
                Reply bat = null;
                for (int i = 0; i < 3; i++)   // HeadsetControl: implausible battery values (0 or >1000) are re-requested
                {
                    bat = ReadProp(PropBattery);
                    if (bat == null) break;
                    if (bat.Value > 0 && bat.Value <= 1000) break;
                }
                if (bat == null) throw new DeviceException("Headset is off or asleep - turn it on");
                // Still implausible after the retries (the receiver sometimes answers with the paired-headset ID):
                // unknown, never clamped into a fake 0% / 100% (HeadsetControl reports BATTERY_UNAVAILABLE here).
                s.BatteryKnown = bat.Value > 0 && bat.Value <= 1000;
                s.BatteryPercent = s.BatteryKnown ? bat.Value / 10.0 : 0;

                var chg = ReadProp(PropChargeState);
                s.ChargingKnown = chg != null;
                s.Charging = chg != null && chg.Value == 1;

                var fw = ReadProp(PropFirmware);
                s.Firmware = fw == null ? "n/a" : string.Format("{0}.{1}.{2}", fw.B0, fw.B1, fw.B2 | (fw.B3 << 8));

                if (model.Sidetone)
                {
                    var stm = ReadProp(PropSidetoneMute);
                    var stl = ReadProp(PropSidetoneLevel);
                    s.SidetoneKnown = stm != null && stl != null;
                    s.SidetoneOn = stm != null && (model.SidetoneOnIsOne ? stm.Value == 1 : stm.Value == 0);
                    s.SidetonePercent = stl == null ? 0 : (int)Math.Min(100, Math.Round((stl.Value & 0xFFFF) / 10.0));
                }

                var slp = ReadProp(PropSleepEnabled);
                var slt = ReadProp(PropSleepTimeout);
                s.AutoOffKnown = slp != null && slt != null;
                s.AutoOffStoredMinutes = slt == null ? 0 : (int)(slt.Value / 60000);
                s.AutoOffMinutes = (slp != null && slp.Value == 1) ? s.AutoOffStoredMinutes : 0;

                if (model.MicProp != 0)
                {
                    var mic = ReadProp(model.MicProp);
                    s.MicKnown = mic != null;
                    s.MicBoomUp = mic != null && mic.Value == 1;
                }

                var mode = ReadProp(PropMode);
                s.ModeKnown = mode != null;
                s.SoftwareMode = mode != null && mode.Value == 2;
                return s;
            }
        }

        /// <summary>Sidetone (hearing your own mic). 0 = off, 1-100 = on at that level. Switches the headset to software mode.</summary>
        public void SetSidetone(int percent)
        {
            if (!model.Sidetone) throw new NotSupportedException(model.Info.Name + " has no sidetone control");
            if (percent < 0 || percent > 100) throw new ArgumentOutOfRangeException("percent", "Sidetone must be 0-100");
            lock (sync)
            {
                EnterSoftwareMode();
                foreach (var body in SidetoneBodies(model, percent))
                {
                    var r = Send(body);
                    if (body[1] == PropAnc)
                    {
                        // ANC must be off for sidetone on ANC models; headsets without ANC answer 0x05 (unsupported).
                        if (r != null && r.Status != 0 && r.Status != 5) AssertOk(r, "ANC toggle");
                    }
                    else AssertOk(r, body[1] == PropSidetoneMute ? "sidetone on/off" : "sidetone level");
                }
            }
        }

        /// <summary>Auto-off timer in minutes, 0 = never, max 90. Switches the headset to software mode.</summary>
        public void SetAutoOff(int minutes)
        {
            if (minutes < 0 || minutes > 90) throw new ArgumentOutOfRangeException("minutes", "Auto-off must be 0-90 minutes");
            lock (sync)
            {
                EnterSoftwareMode();
                foreach (var body in AutoOffBodies(model, minutes, !viaReceiver))
                {
                    var r = Send(body);
                    if (body[1] == PropWiredSleepTimeout) continue;   // best effort, like OpenLinkHub *WU setSleepTimer
                    AssertOk(r, body[1] == PropSleepEnabled ? "auto-off enable" : "auto-off timeout");
                }
            }
        }

        /// <summary>One colour per Caps.LightingZones entry (alpha ignored), brightness 0-100. Volatile: lasts until power-off.</summary>
        public void SetLighting(Color[] zoneColors, int brightness)
        {
            if (model.Lighting == BragiLighting.None) throw new NotSupportedException(model.Info.Name + " has no lighting control");
            lock (sync)
            {
                EnterSoftwareMode();
                Raw(0x0D, OpenColorEndpointArgs(model));                 // "already open" (non-zero status) is fine
                var r = Raw(0x06, BuildColorWriteArgs(model, BuildColorPacket(model, zoneColors, brightness)));
                AssertOk(r, "colour write");
            }
        }

        /// <summary>Hands control back to the headset (prop 0x03 = 1) so it uses its stored lighting. Only on explicit user request.</summary>
        public void ReleaseLighting()
        {
            lock (sync)
            {
                AssertOk(Set(PropMode, new byte[] { 1 }), "hardware mode");
                if (viaReceiver) Set(PropMode, new byte[] { 1 }, AddrLocal);   // receiver too (OpenLinkHub Stop())
            }
        }

        // ------------------------------------------------------------------ state snapshot (live tests: record -> restore)

        /// <summary>ReadStatus fills ModeKnown / SoftwareMode (prop 0x03).</summary>
        public bool ReportsControlMode { get { return true; } }

        /// <summary>One property as read before a test. Target -1 = the headset (this connection's address), 0x08 = the receiver.</summary>
        internal sealed class SavedProp
        {
            public int Target; public byte Prop; public int Width; public uint Value;
            public override string ToString() { return string.Format("{0} 0x{1:X2}=0x{2:X}", Target < 0 ? "headset" : "receiver", Prop, Value); }
        }

        /// <summary>The properties the setters can change, with the value width they are written with:
        /// 0x46 1 byte, 0x47 u16, 0xD1 1 byte, 0x0D 1 byte, 0x0E u32, 0x37 u32 (cable), 0x03 1 byte (headset, then receiver).</summary>
        internal static List<SavedProp> SnapshotPlan(BragiModel m, bool viaReceiver)
        {
            var l = new List<SavedProp>();
            if (m.Sidetone)
            {
                if (m.Anc != BragiAnc.None) l.Add(new SavedProp { Target = -1, Prop = PropAnc, Width = 1 });
                l.Add(new SavedProp { Target = -1, Prop = PropSidetoneMute, Width = 1 });
                l.Add(new SavedProp { Target = -1, Prop = PropSidetoneLevel, Width = 2 });
            }
            l.Add(new SavedProp { Target = -1, Prop = PropSleepEnabled, Width = 1 });
            l.Add(new SavedProp { Target = -1, Prop = PropSleepTimeout, Width = 4 });
            if (!viaReceiver && m.WiredSleepProp37) l.Add(new SavedProp { Target = -1, Prop = PropWiredSleepTimeout, Width = 4 });
            l.Add(new SavedProp { Target = -1, Prop = PropMode, Width = 1 });
            if (viaReceiver) l.Add(new SavedProp { Target = AddrLocal, Prop = PropMode, Width = 1 });
            return l;
        }

        /// <summary>SET bodies that put recorded values back (pure): every property first, the control mode last - headset, then
        /// receiver, the order ReleaseLighting / OpenLinkHub Stop() use.</summary>
        internal static List<KeyValuePair<int, byte[]>> RestoreBodies(IList<SavedProp> saved)
        {
            var l = new List<KeyValuePair<int, byte[]>>();
            foreach (var p in saved.Where(x => x.Prop != PropMode))
                l.Add(new KeyValuePair<int, byte[]>(p.Target, SetBody(p.Prop, LE(p.Value, p.Width))));
            foreach (var p in saved.Where(x => x.Prop == PropMode).OrderBy(x => x.Target))
                l.Add(new KeyValuePair<int, byte[]>(p.Target, SetBody(p.Prop, LE(p.Value, p.Width))));
            return l;
        }

        static byte[] LE(uint v, int width)
        {
            var b = new byte[width];
            for (int i = 0; i < width; i++) b[i] = (byte)(v >> (8 * i));
            return b;
        }

        /// <summary>Reads every property a setter can change (read-only traffic). Optional properties the headset answers
        /// "unsupported" for (ANC 0xD1, wired 0x37) are left out, since the setters' writes to them fail the same way.</summary>
        public StateSnapshot CaptureState()
        {
            lock (sync)
            {
                var saved = new List<SavedProp>();
                bool complete = true;
                var text = new List<string>();
                foreach (var p in SnapshotPlan(model, viaReceiver))
                {
                    var r = Exchange(GetBody(p.Prop), p.Target);
                    bool optional = p.Prop == PropAnc || p.Prop == PropWiredSleepTimeout;
                    if (r == null || r.Status != 0)
                    {
                        if (optional && r != null) { text.Add(string.Format("0x{0:X2} unsupported", p.Prop)); continue; }
                        complete = false;
                        text.Add(string.Format("0x{0:X2} unreadable", p.Prop));
                        continue;
                    }
                    uint mask = p.Width >= 4 ? 0xFFFFFFFFu : (uint)((1L << (8 * p.Width)) - 1);
                    p.Value = r.Value & mask;
                    saved.Add(p);
                    text.Add(p.ToString());
                }
                return new StateSnapshot { Complete = complete, Data = saved, Text = string.Join(", ", text) };
            }
        }

        /// <summary>Writes a complete snapshot back (software mode first, recorded control mode last). Throws when a write fails.</summary>
        public void RestoreState(StateSnapshot s)
        {
            var saved = s != null ? s.Data as List<SavedProp> : null;
            if (saved == null || !s.Complete) throw new DeviceException("The recorded state is incomplete - nothing was restored");
            lock (sync)
            {
                EnterSoftwareMode();
                foreach (var kv in RestoreBodies(saved))
                {
                    var r = Exchange(kv.Value, kv.Key);
                    AssertOk(r, string.Format("restore 0x{0:X2}", kv.Value[1]));
                }
            }
        }

        public override string ToString() { return model.Info.Name + " (" + route + ")"; }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                dev.Dispose();
            }
        }
    }
}
