// HeadsetsLogitech.cs - Logitech G headsets on their own USB dongle / cable (C# 5), ported from Sapd/HeadsetControl
// @ beab03c6f762da875bc312ff2e5d1e667d1ed56e:
//   lib/devices/protocols/hidpp_protocol.hpp      HID++ long frame 11 FF <feature-index> <fn|sw> ..., 20 bytes; reply [2]==FF = offline
//   lib/devices/protocols/logitech_calibrations.hpp  voltage -> percent tables;  lib/utility.cpp spline_battery_level()
//   lib/devices/logitech_g533.hpp                 G533   046D:0A66  battery 07 01, sidetone 04 0E FF 05 01 04 00 <200..255> (FF00:0001), auto-off 07 21
//   lib/devices/logitech_g535.hpp                 G535   046D:0AC4  battery 05 0D, sidetone 04 1D <0..100> (echo [4]), auto-off 05 2D (echo [4])
//   lib/devices/logitech_g633_g933_935.hpp        G633/G635/G733/G933/G935  battery 08 0A, sidetone 07 1A <0..100>, lights 04 3C <zone> <mode>
//   lib/devices/logitech_gpro.hpp                 G PRO / PRO X / PRO X2 (0AFB/0AFC)  battery 06 0D, sidetone 05 1A, auto-off 07 21
//   lib/devices/logitech_g432.hpp                 G431/G432/G433  sidetone 05 1E
//   lib/devices/logitech_g930.hpp                 G930   046D:0A1F  64-byte feature reports on FF00:0001
// These use hard-coded HID++ feature indexes from the source (no feature discovery), exactly as HeadsetControl.
// Safety: Logitech VID 046D is shared with the user's LIGHTSPEED receiver (C53F); models here are matched by these
// 0Axx/0Bxx headset PIDs only and OtherHeadsets.IsForbidden() blocks every 046D:Cxxx device.
// Collection choice on Windows (deviation, documented): when the source gives no usage page (G PRO sidetone, G432),
// HeadsetControl opens "the first" collection; on Windows only the collection that owns HID++ report 0x11
// (FF43:0202) can take these frames, so that one is used.
using System;
using System.Linq;

namespace Perifericious
{
    public sealed class LogitechHeadset : HcHeadset
    {
        internal LogitechHeadset(HcModel def, int pid, IHcIo io, Func<IHcIo> sidetoneOpener) : base(def, pid, io, sidetoneOpener) { }

        internal static readonly int[] G533Pct = { 100, 50, 30, 20, 5, 0 }, G533Mv = { 4200, 3850, 3790, 3750, 3680, 3330 };
        internal static readonly int[] G535Pct = { 100, 50, 30, 20, 5, 0 }, G535Mv = { 4175, 3817, 3766, 3730, 3664, 3310 };
        internal static readonly int[] G633Pct = { 100, 80, 60, 40, 20, 10, 5, 0 }, G633Mv = { 4100, 3950, 3850, 3750, 3650, 3500, 3300, 3150 };
        internal static readonly int[] GProPct = { 100, 50, 30, 20, 5, 0 }, GProMv = { 4150, 3830, 3780, 3740, 3670, 3320 };

        // ================================================================== frames
        /// <summary>HID++ long message: 11 FF + command bytes, 20 bytes.</summary>
        internal static byte[] Hidpp(params int[] cmd)
        {
            var f = new byte[20];
            f[0] = 0x11; f[1] = 0xFF;
            for (int i = 0; i < cmd.Length && i < 18; i++) f[i + 2] = (byte)cmd[i];
            return f;
        }

        internal static byte[] BatteryRequest(HcFamily f)
        {
            switch (f)
            {
                case HcFamily.LgG533: return Hidpp(0x07, 0x01);
                case HcFamily.LgG535: return Hidpp(0x05, 0x0D);
                case HcFamily.LgG633: return Hidpp(0x08, 0x0A);
                case HcFamily.LgGPro: return Hidpp(0x06, 0x0D);
            }
            throw new NotSupportedException();
        }

        /// <summary>Sidetone frame. level = HeadsetControl 0-128 except G633 family, whose source takes 0-100 directly.</summary>
        internal static byte[] SidetoneFrame(HcFamily f, int level)
        {
            switch (f)
            {
                case HcFamily.LgG533: return Hidpp(0x04, 0x0E, 0xFF, 0x05, 0x01, 0x04, 0x00, Hc.MapU8(level, 0, 128, 200, 255));
                case HcFamily.LgG535: return Hidpp(0x04, 0x1D, Hc.MapU8(level, 0, 128, 0, 100));
                case HcFamily.LgG633: return Hidpp(0x07, 0x1A, Math.Min(level, 100));
                case HcFamily.LgGPro: return Hidpp(0x05, 0x1A, Hc.MapU8(level, 0, 128, 0, 100));
                case HcFamily.LgG432: return Hidpp(0x05, 0x1E, Hc.MapU8(level, 0, 128, 0, 100));
                case HcFamily.LgG930: return Hc.Frame(64, 0xFF, 0x0A, 0x00, 0xFF, 0xF4, 0x10, 0x05, 0xDA, 0x8F, 0xF2, 0x01, level & 0xFF);
            }
            throw new NotSupportedException();
        }

        internal static int G535AutoOff(int minutes)
        {
            if (minutes == 0) return 0;
            if (minutes <= 1) return 1;
            if (minutes <= 2) return 2;
            if (minutes <= 5) return 5;
            if (minutes <= 10) return 10;
            if (minutes <= 15) return 15;
            return 30;
        }

        internal static byte[] AutoOffFrame(HcFamily f, int minutes)
        {
            if (f == HcFamily.LgG535) return Hidpp(0x05, 0x2D, G535AutoOff(minutes));
            if (f == HcFamily.LgG533 || f == HcFamily.LgGPro) return Hidpp(0x07, 0x21, minutes);
            throw new NotSupportedException();
        }

        /// <summary>G633 family lights: side strips (zone 1) then logo (zone 0); mode 2 = breathing, 0 = off.</summary>
        internal static byte[][] LightsFrames(bool on)
        {
            int mode = on ? 0x02 : 0x00;
            return new[]
            {
                Hidpp(0x04, 0x3C, 0x01, mode, 0x00, 0xB6, 0xFF, 0x0F, 0xA0, 0x00, 0x64, 0x00, 0x00, 0x00),
                Hidpp(0x04, 0x3C, 0x00, mode, 0x00, 0xB6, 0xFF, 0x0F, 0xA0, 0x00, 0x64, 0x00, 0x00, 0x00)
            };
        }

        internal static byte[] G930BatteryRequest() { return Hc.Frame(64, 0xFF, 0x09, 0x00, 0xFD, 0xF4, 0x10, 0x05, 0xB1, 0xBF, 0xA0, 0x04); }

        /// <summary>hidpp_protocol.hpp requestBatteryHIDPP on a 7-byte reply. Returns false when offline ([2] == FF).</summary>
        internal static bool DecodeBattery(byte[] r, int[] pct, int[] mv, HeadsetStatus s)
        {
            if (r.Length > 2 && r[2] == 0xFF) return false;
            if (r.Length < 7) throw new DeviceException("Headset sent an unexpected reply");
            s.Charging = r[6] == 0x03; s.ChargingKnown = true;
            int voltage = (r[4] << 8) | r[5];
            if (voltage < mv[mv.Length - 1]) return true;     // below the table: battery unavailable (BatteryKnown stays false)
            s.BatteryPercent = Math.Max(0, Math.Min(100, Hc.Spline(pct, mv, voltage))); s.BatteryKnown = true;
            return true;
        }

        // ================================================================== IHeadset
        byte[] HidppRequest(IHcIo io, byte[] frame, int len)
        {
            var r = Request(io, frame, len, Timeout);
            if (r == null) throw NoAnswer();
            if (r.Length > 2 && r[2] == 0xFF) throw Offline();
            return r;
        }

        protected override void ReadInto(HeadsetStatus s)
        {
            int[] pct = null, mv = null;
            switch (Def.Family)
            {
                case HcFamily.LgG533: pct = G533Pct; mv = G533Mv; break;
                case HcFamily.LgG535: pct = G535Pct; mv = G535Mv; break;
                case HcFamily.LgG633: pct = G633Pct; mv = G633Mv; break;
                case HcFamily.LgGPro: pct = GProPct; mv = GProMv; break;
                case HcFamily.LgG930:
                    {
                        var buf = G930BatteryRequest();
                        SendFeature(Io, buf);
                        byte[] got = null;
                        for (int i = 0; i < 3; i++)
                        {
                            got = Io.GetFeature(0xFF);
                            if (got == null) throw NoAnswer();
                            if (i < 2) Sleep(100);
                        }
                        if (got.Length < 14) throw BadReply();
                        SetBattery(s, Hc.Map(got[13], 44, 91, 0, 100));
                        return;
                    }
                default: return;   // G432: nothing readable
            }
            var r = Request(Io, BatteryRequest(Def.Family), 7, Timeout);
            if (r == null) throw NoAnswer();
            if (!DecodeBattery(r, pct, mv, s)) throw Offline();
        }

        protected override void DoSidetone(int percent)
        {
            var f = Def.Family;
            int level = f == HcFamily.LgG633 ? percent : Hc.PercentToLevel(percent);
            var frame = SidetoneFrame(f, level);
            if (f == HcFamily.LgG930) { SendFeature(Io, frame); return; }
            if (f == HcFamily.LgG535)
            {
                var r = HidppRequest(Io, frame, 20);
                if (r.Length < 5 || r[4] != frame[4]) throw new DeviceException("Headset did not confirm the sidetone change");
                return;
            }
            Send(f == HcFamily.LgG533 ? SideIo : Io, frame);
        }

        protected override void DoAutoOff(int minutes)
        {
            var frame = AutoOffFrame(Def.Family, minutes);
            if (Def.Family == HcFamily.LgG535)
            {
                var r = HidppRequest(Io, frame, 20);
                if (r.Length < 5 || r[4] != frame[4]) throw new DeviceException("Headset did not confirm the auto-off change");
                return;
            }
            HidppRequest(Io, frame, 7);   // setInactiveTimeHIDPP reads a 7-byte reply and checks for offline
        }

        protected override void DoLights(bool on)
        {
            var frames = LightsFrames(on);
            Send(Io, frames[0]);
            Sleep(1);
            Send(Io, frames[1]);
        }
    }

    // ROCCAT ----------------------------------------------------------------------------------------------------------
    // Ported from Sapd/HeadsetControl @ beab03c6: lib/devices/roccat_elo_7_1_air.hpp (1E7D:3A37, 64-byte, 75 ms gaps)
    // and lib/devices/roccat_elo_7_1_usb.hpp (1E7D:3A34, 16-byte, 40 ms gaps). The source itself notes the exact
    // meaning of the LED frames is unknown; they are replayed byte-for-byte.
    public sealed class RoccatHeadset : HcHeadset
    {
        internal RoccatHeadset(HcModel def, int pid, IHcIo io) : base(def, pid, io, null) { }

        internal static byte[][] AirLights(bool on)
        {
            int c = on ? 0xFF : 0x00;
            return new[]
            {
                Hc.Frame(64, 0xFF, 0x02),
                Hc.Frame(64, 0xFF, 0x03, 0x00, 0x01, 0x00, 0x01),
                Hc.Frame(64, 0xFF, 0x04, 0x00, 0x00, c, c, c),
                Hc.Frame(64, 0xFF, 0x01)
            };
        }

        internal static byte[][] UsbLights(bool on)
        {
            return new[]
            {
                Hc.Frame(16, 0xFF, 0x02),
                Hc.Frame(16, 0xFF, 0x03, 0x00, 0x01),
                on ? Hc.Frame(16, 0xFF, 0x04, 0x00, 0x00, 0xF4) : Hc.Frame(16, 0xFF, 0x04),
                Hc.Frame(16, 0xFF, 0x01)
            };
        }

        internal static byte[] AirAutoOff(int minutes)
        {
            int seconds = minutes * 60;
            return Hc.Frame(64, 0xA1, 0x04, 0x06, 0x54, (seconds >> 8) & 0xFF, seconds & 0xFF);
        }

        protected override void ReadInto(HeadsetStatus s) { }   // nothing readable on these models

        protected override void DoLights(bool on)
        {
            bool air = Def.Family == HcFamily.RcEloAir;
            foreach (var f in air ? AirLights(on) : UsbLights(on))
            {
                Send(Io, f);
                Sleep(air ? 75 : 40);   // "device hates quick packets"
            }
        }

        protected override void DoAutoOff(int minutes)
        {
            if (Def.Family != HcFamily.RcEloAir) throw new NotSupportedException();
            if (minutes > 60) throw new ArgumentOutOfRangeException("minutes", "ROCCAT Elo 7.1 Air supports up to 60 minutes");
            var r = Request(Io, AirAutoOff(minutes), 64, Timeout);
            if (r == null) throw NoAnswer();
            Sleep(75);
        }
    }
}
