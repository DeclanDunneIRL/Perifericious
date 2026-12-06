// HeadsetsHyperX.cs - HyperX headsets (C# 5), ported from Sapd/HeadsetControl @ beab03c6f762da875bc312ff2e5d1e667d1ed56e:
//   lib/devices/hyperx_cloud_alpha_wireless.hpp        Cloud Alpha Wireless   03F0:098D  31-byte 21 BB xx frames
//   lib/devices/hyperx_cloud_alpha_2_wireless.hpp      Cloud Alpha 2 Wireless 03F0:08BE  FF13:FF00 if 2, 64-byte [cmd][sub], replies cmd+1, acks FF 01
//   lib/devices/hyperx_cloud_2_wireless.hpp            Cloud II Wireless      03F0:0696/018B FF90:0303, 52-byte 06 FF BB cmd, 20-byte reply
//   lib/devices/hyperx_cloud_2_wireless_kingston.hpp   Cloud II Wireless (Kingston) 0951:1718 62-byte request, reply report 0x0B
//   lib/devices/hyperx_cloud_flight.hpp                Cloud Flight           0951:16C4/1723 21 FF 05 -> voltage (big-endian)
//   lib/devices/hyperx_cloud_3.hpp                     Cloud III (wired)      03F0:089D/03CC feature 20 86 on
//   tests/test_hyperx_cloud_alpha_2_wireless.cpp       sample replies used in tests/headsets.cs
// Not ported: Cloud Alpha S (needs HidD_GetInputReport, which src/Hid.cs does not expose).
// Deviation: the Kingston variant calls hid_get_input_report(0x06) before each request and ignores its result
// ("may fail, ignore error"); that pre-read is skipped here for the same reason.
using System;
using System.Linq;

namespace Perifericious
{
    public sealed class HyperXHeadset : HcHeadset
    {
        internal HyperXHeadset(HcModel def, int pid, IHcIo io) : base(def, pid, io, null) { }

        // ================================================================== frames
        internal static byte[] Alpha(int cmd, int val = -1)
        {
            return val < 0 ? Hc.Frame(31, 0x21, 0xBB, cmd) : Hc.Frame(31, 0x21, 0xBB, cmd, val);
        }

        internal static byte[][] AlphaSidetoneFrames(int level)
        {
            if (level == 0) return new[] { Alpha(0x10, 0x00) };
            return new[] { Alpha(0x10, 0x01), Alpha(0x11, level & 0xFF) };
        }

        internal static byte[] Cloud2(int cmd, int val = -1)
        {
            return val < 0 ? Hc.Frame(52, 0x06, 0xFF, 0xBB, cmd, 0x00) : Hc.Frame(52, 0x06, 0xFF, 0xBB, cmd, val, 0x00);
        }

        internal static byte[] Kingston(int cmd, int payload = 0)
        {
            return Hc.Frame(62, 0x06, 0x00, 0x02, 0x00, 0x9A, 0x00, 0x00, 0x68, 0x4A, 0x8E, 0x0A, 0x00, 0x00, 0x00, 0xBB, cmd, payload);
        }

        internal static byte[] FlightBattery() { return Hc.Frame(20, 0x21, 0xFF, 0x05); }

        internal static byte[] Cloud3Sidetone(bool on) { return Hc.Frame(62, 0x20, 0x86, on ? 1 : 0); }

        internal static byte[] Alpha2(int cmd, int sub) { return Hc.Frame(64, cmd, sub); }

        internal static byte[] Alpha2WriteBlock(byte[] block)
        {
            var f = Hc.Frame(64, 0x60, 0x01);
            Array.Copy(block, 0, f, 2, 12);
            return f;
        }

        /// <summary>Alpha 2: new 12-byte audio block for a sidetone change (level = HeadsetControl 0-128).</summary>
        internal static byte[] Alpha2SidetoneBlock(byte[] block, int level)
        {
            var b = (byte[])block.Clone();
            b[4] = (byte)(level > 0 ? 1 : 0);
            if (level > 0) b[5] = (byte)Math.Max(1, (int)Hc.MapU8(level, 0, 128, 0, 20));
            return b;
        }

        /// <summary>HyperX Cloud Flight voltage curve (hyperx_cloud_flight.hpp estimateBatteryLevel + roundf).</summary>
        internal static int FlightLevel(int voltage)
        {
            float f;
            if (voltage <= 3648) f = (float)(0.00125f * voltage);
            else if (voltage > 3975) f = 100.0f;
            else
            {
                double v = voltage;
                f = (float)(0.00000002547505 * Math.Pow(v, 4) - 0.0003900299 * Math.Pow(v, 3) + 2.238321 * Math.Pow(v, 2) - 5706.256 * v + 5452299.0);
            }
            return (int)Math.Round(f, MidpointRounding.AwayFromZero);
        }

        /// <summary>Alpha 2 chat-mix byte (0x7B..0x85) -> 0-128, or -1 when out of range.</summary>
        internal static int Alpha2ChatMix(byte raw)
        {
            int step = raw - 0x80;
            if (step < -5 || step > 5) return -1;
            return 64 + step * 64 / 5;
        }

        // ================================================================== Alpha 2 request/reply loop
        /// <summary>hyperx_cloud_alpha_2_wireless.hpp query(): skip other traffic; NACK (FF 02 .. cmd sub at 14/15) fails.</summary>
        internal static byte[] Alpha2Query(IHcIo io, byte[] request, int replyCmd)
        {
            int cmd = request[0], sub = request[1];
            io.Flush();
            Send(io, request);
            var deadline = DateTime.UtcNow.AddMilliseconds(1000);
            while (true)
            {
                int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (left <= 0) throw new DeviceException("Headset base station did not answer");
                var got = io.Read(left, 64);
                if (got == null) throw new DeviceException("Headset base station did not answer");
                var r = new byte[64];                       // the source reads into a zero-filled 64-byte array
                Array.Copy(got, r, Math.Min(64, got.Length));
                bool about = r[0] == 0xFF && r[14] == cmd && r[15] == sub;
                if (about && r[1] == 0x02) throw new DeviceException("Headset base station rejected the request");
                if (replyCmd == 0 ? (about && r[1] == 0x01) : (r[0] == replyCmd && r[1] == sub)) return r;
            }
        }

        static byte[] Alpha2Block(IHcIo io)
        {
            var r = Alpha2Query(io, Alpha2(0x60, 0x02), 0x61);
            var b = new byte[12];
            Array.Copy(r, 4, b, 0, 12);
            if (b[4] > 1 || b[5] > 20 || b[11] < 1 || b[11] > 3) throw new DeviceException("Headset sent unexpected audio settings");
            return b;
        }

        // ================================================================== Cloud II helpers
        byte[] Cloud2Query(int cmd, int val)
        {
            Io.Flush();
            Send(Io, Cloud2(cmd, val));
            Sleep(100);
            var r = Io.Read(1000, 20);
            if (r == null) throw NoAnswer();
            if (r.Length != 20 || r[0] != 0x06 || r[1] != 0xFF || r[2] != 0xBB || r[3] != cmd) throw BadReply();
            if (val >= 0 && r[4] != val) throw BadReply();
            return r;
        }

        byte[] KingstonQuery(int cmd, int payload)
        {
            Io.Flush();
            Send(Io, Kingston(cmd, payload));
            Sleep(100);
            var r = Io.Read(1000, 64);
            if (r == null) throw NoAnswer();
            if (r.Length < 8 || r[0] != 0x0B || r[2] != 0xBB || r[3] != cmd) throw BadReply();
            return r;
        }

        // ================================================================== IHeadset
        protected override void ReadInto(HeadsetStatus s)
        {
            switch (Def.Family)
            {
                case HcFamily.HxCloudAlphaWireless:
                    {
                        var c = Request(Io, Alpha(0x03), 31, 2000);
                        if (c == null) throw NoAnswer();
                        if (c.Length > 3 && c[3] == 0x01) throw Offline();
                        var ch = Request(Io, Alpha(0x0C), 31, 2000);
                        if (ch == null) throw NoAnswer();
                        s.Charging = ch.Length > 3 && ch[3] == 0x01; s.ChargingKnown = true;
                        if (s.Charging) break;                  // the source reports no level while charging
                        var b = Request(Io, Alpha(0x0B), 31, 2000);
                        if (b == null || b.Length < 4) throw NoAnswer();
                        SetBattery(s, b[3]);
                        break;
                    }
                case HcFamily.HxCloudAlpha2Wireless:
                    {
                        var con = Alpha2Query(Io, Alpha2(0x52, 0x01), 0x53);
                        if (con.Length < 3 || con[2] == 0x00) throw Offline();
                        var b = Alpha2Query(Io, Alpha2(0x50, 0x02), 0x51);
                        if (b.Length < 4 || b[2] > 100) throw BadReply();
                        SetBattery(s, b[2]);
                        s.Charging = b[3] == 0x01; s.ChargingKnown = true;
                        var block = Alpha2Block(Io);
                        s.SidetoneOn = block[4] != 0; s.SidetonePercent = block[5] * 5; s.SidetoneKnown = true;
                        int cm = Alpha2ChatMix(block[8]);
                        if (cm >= 0) { s.ChatMix = cm; s.ChatMixKnown = true; }
                        break;
                    }
                case HcFamily.HxCloud2Wireless:
                    {
                        var lv = Cloud2Query(0x02, -1);
                        var ch = Cloud2Query(0x03, -1);
                        SetBattery(s, lv[7]);
                        s.Charging = ch[4] == 1; s.ChargingKnown = true;
                        break;
                    }
                case HcFamily.HxCloud2WirelessKingston:
                    {
                        var lv = KingstonQuery(0x02, 0);
                        var ch = KingstonQuery(0x03, 0);
                        SetBattery(s, lv[7]);
                        s.Charging = ch[4] == 1; s.ChargingKnown = true;
                        break;
                    }
                case HcFamily.HxCloudFlight:
                    {
                        var r = Request(Io, FlightBattery(), 20, 2000);
                        if (r == null) throw NoAnswer();
                        if (r.Length != 15 && r.Length != 20) throw BadReply();
                        int voltage = (r[3] << 8) | r[4];
                        if (voltage > 0x100B) { s.Charging = true; s.ChargingKnown = true; break; }
                        SetBattery(s, FlightLevel(voltage));
                        s.Charging = false; s.ChargingKnown = true;
                        break;
                    }
                case HcFamily.HxCloud3:
                    break;  // sidetone setter only
            }
        }

        protected override void DoSidetone(int percent)
        {
            int level = Hc.PercentToLevel(percent);
            switch (Def.Family)
            {
                case HcFamily.HxCloudAlphaWireless:
                    foreach (var f in AlphaSidetoneFrames(level)) Send(Io, f);
                    break;
                case HcFamily.HxCloudAlpha2Wireless:
                    {
                        var block = Alpha2Block(Io);
                        Alpha2Query(Io, Alpha2WriteBlock(Alpha2SidetoneBlock(block, level)), 0);
                        break;
                    }
                case HcFamily.HxCloud2WirelessKingston:
                    Send(Io, Kingston(0x19, level > 0 ? 1 : 0));
                    break;
                case HcFamily.HxCloud3:
                    SendFeature(Io, Cloud3Sidetone(level > 0));
                    break;
                default: throw new NotSupportedException();
            }
        }

        protected override void DoAutoOff(int minutes)
        {
            switch (Def.Family)
            {
                case HcFamily.HxCloudAlphaWireless: Send(Io, Alpha(0x12, minutes)); break;
                case HcFamily.HxCloud2Wireless: Cloud2Query(0x22, minutes); break;
                case HcFamily.HxCloud2WirelessKingston: KingstonQuery(0x18, Math.Min(30, minutes)); break;
                default: throw new NotSupportedException();
            }
        }
    }
}
