// Drivers\CorsairBragiDriver.cs - plug-in for Corsair "Bragi" headsets (protocol: src\CorsairBragi.cs; models:
// devices\corsair-bragi\*.json). References: HeadsetControl lib/devices/corsair_void_v2w.hpp + corsair_virtuoso_xt.hpp,
// OpenLinkHub src/devices/<model>/*.go, ckb-next src/daemon/bragi_proto.h (see CorsairBragi.cs header and docs\Corsair.md).
// Detect : passive - VID 1B1C collections with usage page 0xFF42 / usage 1 whose PID is in the model table, one candidate per
//          USB device (PID + interface). Open: GET 0x12 (+ GET 0x0F for non-VOID models) exactly like CorsairBragiHeadset.Probe.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class CorsairBragiDriver : IDeviceDriver, IFrameVectors, IUsesModelPacks, IDemoSource
    {
        public string Id { get { return CorsairBragiHeadset.DriverId; } }
        public string DisplayName { get { return "Corsair Bragi headsets"; } }
        public int Priority { get { return 100; } }
        public IEnumerable<SupportedModel> Models { get { return CorsairBragiHeadset.Models; } }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            var bragi = present.HidOf(CorsairBragiHeadset.Vid).Where(CorsairBragiHeadset.IsBragiCollection).ToList();
            foreach (var g in CorsairBragiHeadset.GroupDevices(bragi))
            {
                int pid = CorsairBragiHeadset.PidFromPath(g[0].Path);
                // a PID that is also a generic receiver (0A64 XT, 0A3E SE) does not decide the model: the headset's ID does (at Open)
                var m = CorsairBragiHeadset.SharedReceiverPids.Contains(pid) ? null : CorsairBragiHeadset.FixedModelOf(pid);
                bool receiver = CorsairBragiHeadset.IsReceiver(pid);
                yield return new DeviceCandidate
                {
                    Key = string.Format("hid:1b1c:{0:x4}:mi{1}", pid, UsbIds.Interface(g[0].Path)),   // one per USB interface, like Probe
                    Label = (m != null ? m.Info.Name : "Corsair headset") + (receiver ? " receiver" : " (USB cable)") + " (" + UsbIds.Format(CorsairBragiHeadset.Vid, pid) + ")",
                    Model = m != null ? m.Info : null,
                    Kind = DeviceKind.Headset, Vid = CorsairBragiHeadset.Vid, Pid = pid,
                    Interfaces = g, Tag = g
                };
            }
        }

        public IDevice Open(DeviceCandidate c)
        {
            var g = (List<HidInfo>)c.Tag;
            var res = new BragiProbeResult();
            var hs = CorsairBragiHeadset.OpenGroup(g, res);
            if (hs == null)
            {
                if (res.Unrecognised.Count > 0) throw new DeviceException(res.Unrecognised[0]);
                if (res.AsleepReceivers.Count > 0) throw new DeviceException(res.AsleepReceivers[0] + ": headset is off or asleep - turn it on");
                throw new DeviceException(c.Label + " did not answer");
            }
            return new HeadsetDevice(hs, Id, c.Key, 101, true, true, false);
        }

        /// <summary>--demo: the model's own caps over an in-memory headset that reports its control mode, like the real one.</summary>
        public IDevice CreateDemo(SupportedModel model, string key)
        {
            var bragi = model.Protocol as BragiModel;
            if (bragi == null) return null;
            return new HeadsetDevice(new DemoHeadset(model, bragi.BuildCaps(), "Wireless", true), DemoDevice.DemoDriverId, key, 101, true, true, false, true);
        }

        // ------------------------------------------------------------------ dry-run vectors (tests\driverkit.cs)
        // Expected bytes: HeadsetControl lib/devices/corsair_void_v2w.hpp (VOID v2) + corsair_virtuoso_xt.hpp (XT),
        // OpenLinkHub src/devices/hs80maxW, virtuosomaxW, virtuosorgbXTW(U) (hidapi's leading 0x00 removed). Same values as tests\corsair.cs.
        static FrameVector Bodies(string name, string src, byte target, Func<List<byte[]>> bodies, params string[] exp)
        {
            return FrameVector.Of(name, src, 64, () => bodies().Select(b => CorsairBragiHeadset.BuildRequest(target, b)).ToList(), exp);
        }

        public IEnumerable<FrameVector> FrameVectors()
        {
            const string V2 = "HeadsetControl corsair_void_v2w.hpp", XT = "HeadsetControl corsair_virtuoso_xt.hpp / OpenLinkHub virtuosorgbXTW";
            const string HS = "OpenLinkHub src/devices/hs80maxW", VM = "OpenLinkHub src/devices/virtuosomaxW";
            Func<string, BragiModel> m = CorsairBragiHeadset.ModelByName;
            var red = Color.FromRgb(0xFF, 0, 0); var green = Color.FromRgb(0, 0xFF, 0); var blue = Color.FromRgb(0, 0, 0xFF);
            return new[]
            {
                Bodies("VOID WIRELESS v2 sidetone 20 %", V2, 0x09, () => CorsairBragiHeadset.SidetoneBodies(m("VOID WIRELESS v2"), 20),
                       "02 09 01 D1 00 00", "02 09 01 46 00 00", "02 09 01 47 00 C8"),
                Bodies("VOID WIRELESS v2 sidetone off", V2, 0x09, () => CorsairBragiHeadset.SidetoneBodies(m("VOID WIRELESS v2"), 0),
                       "02 09 01 D1 00 01", "02 09 01 46 00 01"),
                Bodies("VOID WIRELESS v2 cable auto-off 30 min", V2, 0x08, () => CorsairBragiHeadset.AutoOffBodies(m("VOID WIRELESS v2"), 30, true),
                       "02 08 01 0D 00 01", "02 08 01 0E 00 40 77 1B 00"),
                Bodies("HS80 MAX sidetone 50 %", HS, 0x09, () => CorsairBragiHeadset.SidetoneBodies(m("HS80 MAX WIRELESS"), 50),
                       "02 09 01 46 00 00", "02 09 01 47 00 F4 01"),
                Bodies("HS80 MAX auto-off never", HS, 0x09, () => CorsairBragiHeadset.AutoOffBodies(m("HS80 MAX WIRELESS"), 0, false),
                       "02 09 01 0D 00 00"),
                Bodies("VIRTUOSO MAX sidetone 100 %", VM, 0x09, () => CorsairBragiHeadset.SidetoneBodies(m("VIRTUOSO MAX WIRELESS"), 100),
                       "02 09 01 D1 00 00", "02 09 01 46 00 00", "02 09 01 47 00 E8 03"),
                Bodies("VIRTUOSO RGB WIRELESS XT sidetone 50 %", XT, 0x09, () => CorsairBragiHeadset.SidetoneBodies(m("VIRTUOSO RGB WIRELESS XT"), 50),
                       "02 09 01 46 00 01", "02 09 01 47 00 F4 01"),
                Bodies("VIRTUOSO RGB WIRELESS XT cable auto-off 30 min", XT, 0x08, () => CorsairBragiHeadset.AutoOffBodies(m("VIRTUOSO RGB WIRELESS XT"), 30, true),
                       "02 08 01 0D 00 01", "02 08 01 0E 00 40 77 1B 00", "02 08 01 37 00 40 77 1B 00"),
                // live-test restore (tests\driverkit.cs --live): recorded values go back with the widths the setters use
                // (corsair_void_v2w.hpp: 0x46 1 byte, 0x47 u16, 0x0D 1 byte, 0x0E u32) and the control mode last, headset then
                // receiver (OpenLinkHub voidV2W Stop(): 0x03 = 1 on the headset, then on the dongle).
                FrameVector.Of("VOID WIRELESS v2 restore recorded state (wireless)", V2 + "; OpenLinkHub voidV2W Stop()", 64, () =>
                {
                    var plan = CorsairBragiHeadset.SnapshotPlan(m("VOID WIRELESS v2"), true);
                    var vals = new Dictionary<byte, uint> { { 0xD1, 1 }, { 0x46, 0 }, { 0x47, 0x00C8 }, { 0x0D, 1 }, { 0x0E, 0x001B7740 }, { 0x03, 1 } };
                    foreach (var p in plan) p.Value = vals[p.Prop];
                    return CorsairBragiHeadset.RestoreBodies(plan).Select(kv => CorsairBragiHeadset.BuildRequest(kv.Key < 0 ? (byte)0x09 : (byte)kv.Key, kv.Value)).ToList();
                }, "02 09 01 D1 00 01", "02 09 01 46 00 00", "02 09 01 47 00 C8 00", "02 09 01 0D 00 01", "02 09 01 0E 00 40 77 1B 00",
                   "02 09 01 03 00 01", "02 08 01 03 00 01"),
                FrameVector.Of("GET 0x12 (probe / heartbeat)", V2, 64, () => new[] { CorsairBragiHeadset.BuildRequest(0x09, CorsairBragiHeadset.GetBody(0x12)) },
                       "02 09 02 12 00"),
                FrameVector.Of("HS80 MAX lighting logo red, mic blue 100 %", HS, 64,
                       () => CorsairBragiHeadset.BuildLightingFrames(m("HS80 MAX WIRELESS"), 0x09, new[] { red, blue }, 100),
                       "02 09 0D 00 22", "02 09 06 00 08 00 00 00 12 00 FF 00 00 00 00 FF"),
                FrameVector.Of("VIRTUOSO MAX lighting 6 zones 50 %", VM, 64,
                       () => CorsairBragiHeadset.BuildLightingFrames(m("VIRTUOSO MAX WIRELESS"), 0x09, new[] { red, green, blue, red, green, Colors.White }, 50),
                       "02 09 0D 00 22", "02 09 06 00 14 00 00 00 12 00 80 00 00 00 80 00 00 00 80 80 00 00 00 80 00 80 80 80"),
                FrameVector.Of("VIRTUOSO RGB WIRELESS XT lighting planar 100 %", XT, 64,
                       () => CorsairBragiHeadset.BuildLightingFrames(m("VIRTUOSO RGB WIRELESS XT"), 0x09, new[] { red, green, blue }, 100),
                       "02 09 0D 00 01", "02 09 06 00 09 00 00 00 FF 00 00 00 00 FF 00 FF"),
            };
        }
    }
}
