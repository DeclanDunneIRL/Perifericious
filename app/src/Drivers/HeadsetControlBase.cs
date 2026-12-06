// Drivers\HeadsetControlBase.cs - shared Detect/Open for the HeadsetControl port families (abstract: never registered itself).
// Protocol code: src\HeadsetsCommon.cs + Headsets<Vendor>.cs (Sapd/HeadsetControl @ beab03c6 lib/devices/*.hpp).
// Detect : passive - exact VID:PID of a catalog row of this family + HeadsetControl's get_hid_path() collection rule.
//          Only the family's own vendor IDs (OtherHeadsets.DriverVids) are looked at, and forbidden IDs (Corsair 1B1C,
//          Legion 048D, Logitech 046D:Cxxx receivers and mice) can never become candidates.
// Open   : handle open only; nothing is sent until a capability is used.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Perifericious
{
    public abstract class HeadsetControlDriverBase : IDeviceDriver, IFrameVectors, IUsesModelPacks, IDemoSource
    {
        public abstract string Id { get; }
        public abstract string DisplayName { get; }
        public virtual int Priority { get { return 50; } }   // multi-vendor ports: below the vendor-specific drivers

        public IEnumerable<SupportedModel> Models { get { return Rows.Select(m => m.Info); } }

        IEnumerable<HcModel> Rows { get { return OtherHeadsets.Catalog.Where(m => OtherHeadsets.DriverIdOf(m.Family) == Id); } }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            var res = new List<DeviceCandidate>();
            int[] vids;
            if (!OtherHeadsets.DriverVids.TryGetValue(Id, out vids)) return res;
            foreach (var m in Rows.Where(r => vids.Contains(r.Info.Vid)))   // packs are VID-checked too; this keeps Detect honest
                foreach (var pid in m.Info.Pids)
                {
                    if (OtherHeadsets.IsForbidden(m.Info.Vid, pid)) continue;
                    var cols = present.HidOf(m.Info.Vid, pid);      // exact PID: other devices of the vendor are never described
                    if (cols.Count == 0) continue;
                    var info = OtherHeadsets.SelectCollection(cols, m.Main);
                    if (info == null) continue;
                    var claims = new List<HidInfo> { info };
                    if (m.SidetoneSel != null) { var s = OtherHeadsets.SelectCollection(cols, m.SidetoneSel); if (s != null && s != info) claims.Add(s); }
                    res.Add(new DeviceCandidate
                    {
                        Key = info.Path, Label = m.Info.Vendor + " " + m.Info.Name + " (" + UsbIds.Format(m.Info.Vid, pid) + ")", Model = m.Info,
                        Kind = DeviceKind.Headset, Vid = m.Info.Vid, Pid = pid, Interfaces = claims, Tag = new KeyValuePair<HcModel, HidInfo>(m, info)
                    });
                }
            return res;
        }

        public IDevice Open(DeviceCandidate c)
        {
            var kv = (KeyValuePair<HcModel, HidInfo>)c.Tag;
            var h = OtherHeadsets.Open(kv.Key, kv.Value);
            if (h == null) throw new DeviceException("Headset could not be opened (in use by another app?)");
            return new HeadsetDevice(h, Id, c.Key, kv.Key.SidetoneSteps, kv.Key.SidetoneReadable, false, true);
        }
        // ------------------------------------------------------------------ dry-run vectors (tests\driverkit.cs)
        /// <summary>Frame vectors of this family (each family driver lists its own). Expected bytes come from
        /// Sapd/HeadsetControl @ beab03c6 lib/devices/*.hpp and its own unit tests (same values as tests\headsets.cs).
        /// Device-level vectors run the real HcHeadset code against a recording I/O seam (Record).</summary>
        public IEnumerable<FrameVector> FrameVectors() { return FamilyVectors(); }

        protected const string Src = "Sapd/HeadsetControl @ beab03c6 lib/devices/";
        protected abstract IEnumerable<FrameVector> FamilyVectors();

        // ------------------------------------------------------------------ --demo (IDemoSource)
        public IDevice CreateDemo(SupportedModel model, string key)
        {
            var hc = model.Protocol as HcModel;
            if (hc == null) return null;
            return new HeadsetDevice(new DemoHeadset(model, hc.Caps, hc.Route, false), DemoDevice.DemoDriverId, key,
                hc.SidetoneSteps, hc.SidetoneReadable, false, true, true);
        }
        /// <summary>Runs one call of a catalog model against a recording I/O seam and returns what it would have sent.</summary>
        protected static IList<byte[]> Record(string vendor, string name, int pid, Action<HcHeadset> call)
        {
            var m = OtherHeadsets.Catalog.FirstOrDefault(x => x.Info.Vendor == vendor && x.Info.Name == name);
            if (m == null) throw new InvalidOperationException("catalog entry missing: " + vendor + " " + name);
            var io = new RecordingIo();
            using (var h = OtherHeadsets.CreateForTest(m, pid, io, null)) call(h);
            return io.Sent;
        }

        /// <summary>IHcIo that records writes / feature writes and answers nothing (dry run: never touches a device).</summary>
        sealed class RecordingIo : IHcIo
        {
            public readonly List<byte[]> Sent = new List<byte[]>();
            public int OutputLength { get { return 64; } }
            public void Flush() { }
            public bool Write(byte[] f) { Sent.Add((byte[])f.Clone()); return true; }
            public byte[] Read(int timeoutMs, int maxLen) { return null; }
            public bool SetFeature(byte[] f) { Sent.Add((byte[])f.Clone()); return true; }
            public byte[] GetFeature(byte id) { return null; }
            public void Dispose() { }
        }
    }
}
