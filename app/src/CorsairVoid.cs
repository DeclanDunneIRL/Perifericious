// CorsairVoid.cs - compatibility shim for the current headset UI (C# 5).
// The protocol now lives in CorsairBragi.cs (CorsairBragiHeadset, all Corsair Bragi headsets). This class keeps the
// original CorsairVoidHeadset API compiling and behaving the same for the VOID WIRELESS v2 (identical frames), and
// widens TryOpen() to the first present Bragi headset of any supported model (VOID v2 routes are tried first).
// New code should use CorsairBragiHeadset.Models / OpenAll() / Probe() and the IHeadset interface instead.
// Protocol references: see CorsairBragi.cs header (HeadsetControl corsair_void_v2w.hpp, corsair_virtuoso_xt.hpp;
//   OpenLinkHub src/devices/voidV2W etc.; ckb-next bragi_proto.h).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class CorsairVoidHeadset : IHeadset
    {
        readonly CorsairBragiHeadset inner;

        CorsairVoidHeadset(CorsairBragiHeadset h) { inner = h; }

        /// <summary>The generic implementation behind this shim.</summary>
        public CorsairBragiHeadset Inner { get { return inner; } }
        public SupportedModel Model { get { return inner.Model; } }
        public HeadsetCaps Caps { get { return inner.Caps; } }
        public string Route { get { return inner.Route; } }

        // ------------------------------------------------------------------ discovery

        /// <summary>True when any supported Corsair headset receiver is plugged in (HID enumeration only, no traffic).</summary>
        public static bool IsReceiverPresent { get { return CorsairBragiHeadset.IsAnyReceiverPresent; } }

        /// <summary>Opens the first present and awake Corsair Bragi headset: VOID v2 receiver, VOID v2 cable, then the other
        /// models. Null if none answers. Blocks ~40 ms when on; up to ~1.5 s per receiver whose headset is asleep.</summary>
        public static CorsairVoidHeadset TryOpen()
        {
            var v = CorsairBragiHeadset.VoidV2;
            var res = CorsairBragiHeadset.Probe(v.ReceiverPids.Concat(v.CablePids).ToArray());
            if (res.Headsets.Count == 0)
            {
                var others = CorsairBragiHeadset.AllUsbPids.Where(p => !v.ReceiverPids.Contains(p) && !v.CablePids.Contains(p)).ToArray();
                var more = CorsairBragiHeadset.Probe(others);
                res = more;
            }
            if (res.Headsets.Count == 0) return null;
            for (int i = 1; i < res.Headsets.Count; i++) res.Headsets[i].Dispose();
            return new CorsairVoidHeadset((CorsairBragiHeadset)res.Headsets[0]);
        }

        // ------------------------------------------------------------------ frames (kept for the test harness)

        internal static byte[] BuildRequest(byte target, byte[] body) { return CorsairBragiHeadset.BuildRequest(target, body); }
        internal static byte[] GetBody(byte prop) { return CorsairBragiHeadset.GetBody(prop); }
        internal static byte[] SetBody(byte prop, byte[] value) { return CorsairBragiHeadset.SetBody(prop, value); }
        internal static byte[] RawBody(byte cmd, byte[] args) { return CorsairBragiHeadset.RawBody(cmd, args); }
        internal static byte[] U16(int v) { return CorsairBragiHeadset.U16(v); }
        internal static byte[] U32(long v) { return CorsairBragiHeadset.U32(v); }

        /// <summary>The VOID v2 20-byte colour packet: top R,G,B at 0..2, bottom R,G,B at 3..5, scaled by brightness (0-100).</summary>
        internal static byte[] BuildColorPacket(Color top, Color bottom, int brightness)
        {
            return CorsairBragiHeadset.BuildColorPacket(CorsairBragiHeadset.VoidV2, new[] { top, bottom }, brightness);
        }

        internal static byte[] BuildColorWriteArgs(byte[] packet)
        {
            return CorsairBragiHeadset.BuildColorWriteArgs(CorsairBragiHeadset.VoidV2, packet);
        }

        internal static readonly byte[] OpenColorEndpointArgs = { 0x00, 0x22 };   // raw cmd 0x0D: open handle 0 on resource 0x22

        /// <summary>The two 64-byte frames SetLighting sends on a VOID v2 (open endpoint, write colours), for dry-run printing.</summary>
        internal static byte[][] BuildLightingFrames(byte target, Color top, Color bottom, int brightness)
        {
            return CorsairBragiHeadset.BuildLightingFrames(CorsairBragiHeadset.VoidV2, target, new[] { top, bottom }, brightness);
        }

        // ------------------------------------------------------------------ API (unchanged signatures)

        public HeadsetStatus ReadStatus() { return inner.ReadStatus(); }
        public void SetSidetone(int percent) { inner.SetSidetone(percent); }
        public void SetAutoOff(int minutes) { inner.SetAutoOff(minutes); }

        /// <summary>First two lighting zones (VOID v2: top and bottom). Other zones of a model with more are set to black.</summary>
        public void SetLighting(Color top, Color bottom, int brightness0to100) { inner.SetLighting(new[] { top, bottom }, brightness0to100); }
        public void SetLighting(Color[] zoneColors, int brightness) { inner.SetLighting(zoneColors, brightness); }

        /// <summary>Hands control back to the headset (prop 0x03 = 1). Only on explicit user request.</summary>
        public void ReleaseToHardwareMode() { inner.ReleaseLighting(); }
        public void ReleaseLighting() { inner.ReleaseLighting(); }

        public void Dispose() { inner.Dispose(); }
    }
}
