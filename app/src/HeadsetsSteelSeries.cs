// HeadsetsSteelSeries.cs - SteelSeries Arctis / Arctis Nova headsets (C# 5), ported from Sapd/HeadsetControl
// @ beab03c6f762da875bc312ff2e5d1e667d1ed56e:
//   lib/devices/protocols/steelseries_protocol.hpp   SteelSeriesLegacyDevice (31-byte, save 06 09) / SteelSeriesNovaDevice (64-byte, status 00 b0, settings 00 20)
//   lib/devices/steelseries_arctis_1.hpp             Arctis 1 / 1 Xbox / 7X / 7P      (FF43:0202, interface 3)
//   lib/devices/steelseries_arctis_7.hpp             Arctis 7 / 7 2019 / Pro 2019 / Pro GameDAC (FF43:0202, interface 5)
//   lib/devices/steelseries_arctis_9.hpp             Arctis 9                         (save 90 00)
//   lib/devices/steelseries_arctis_pro_wireless.hpp  Arctis Pro Wireless              (save 90 AA)
//   lib/devices/steelseries_arctis_nova_pro_wireless.hpp  Nova Pro Wireless (+X)      (interface 4)
//   lib/devices/steelseries_arctis_nova_3.hpp        Nova 3 (feature reports, FFC0:0001)
//   lib/devices/steelseries_arctis_nova_7.hpp / _nova_7p.hpp / _7_plus.hpp / _nova_5.hpp / _nova_3p_wireless.hpp / _nova_pro_omni.hpp (FFC0:0001, interface 3)
//   tests/test_steelseries_sidetone.cpp, tests/test_protocols.cpp (sample replies used by tests/headsets.cs)
// Only battery / charging / sidetone / auto-off / chat-mix / lights are ported (no EQ, mic volume, BT settings).
using System;
using System.Linq;

namespace Perifericious
{
    public sealed class SteelSeriesHeadset : HcHeadset
    {
        const int Legacy = 31, Nova = 64;

        internal SteelSeriesHeadset(HcModel def, int pid, IHcIo io) : base(def, pid, io, null) { }

        // ================================================================== frame builders (pure, used by tests)
        internal static byte[] L(params int[] b) { return Hc.Frame(Legacy, b); }
        internal static byte[] N(params int[] b) { return Hc.Frame(Nova, b); }

        /// <summary>Arctis 1/7 family: sidetone frames (level = HeadsetControl 0-128). steelseries_arctis_1.hpp / _7.hpp setSidetone.</summary>
        internal static byte[] Arctis1Sidetone(int level)
        {
            byte mapped = Hc.MapU8(level, 0, 128, 0x00, 0x12);
            return level > 0 ? L(0x06, 0x35, 0x01, 0x00, mapped) : L(0x06, 0x35);
        }

        /// <summary>Arctis 9 sidetone: log2 curve then 0xC0..0xFD. steelseries_arctis_9.hpp setSidetone.</summary>
        internal static byte[] Arctis9Sidetone(int level)
        {
            int num = level;
            if (num > 0)
            {
                double x = Math.Log(num) / Math.Log(2) * 100.0;
                double r = Math.Round(x);
                if (Math.Abs(x - r) < 1e-9) x = r;    // std::log2 is exact for powers of two
                num = Hc.MapU8((int)x, 0, 700, 0, 128);
                num = Hc.MapU8(num, 0, 128, 0xC0, 0xFD);
            }
            else num = 0xC0;
            return L(0x06, 0x00, num, 0x00, 0x00);
        }

        internal static byte[] Arctis9AutoOff(int minutes)
        {
            int time = (minutes & 0xFF) * 60;
            return L(0x04, 0x00, (time >> 8) & 0xFF, time & 0xFF);
        }

        internal static byte NovaProSidetoneLevel(int level)
        {
            if (level == 0) return 0;
            if (level <= 42) return 1;
            if (level <= 85) return 2;
            return 3;
        }

        internal static byte NovaProAutoOffLevel(int minutes)
        {
            if (minutes >= 45) return 6;
            if (minutes >= 23) return 5;
            if (minutes >= 13) return 4;
            if (minutes >= 8) return 3;
            if (minutes >= 3) return 2;
            if (minutes > 0) return 1;
            return 0;
        }

        /// <summary>Nova 3 / Arctis 7+ thresholds (&lt;26, &lt;51, &lt;76 on the 0-128 scale, as in the source).</summary>
        internal static byte Thresh4(int level)
        {
            if (level < 26) return 0;
            if (level < 51) return 1;
            if (level < 76) return 2;
            return 3;
        }

        internal static int Nova3PAutoOff(int minutes)
        {
            int[] steps = { 90, 75, 60, 45, 30, 15, 10, 5, 1 };
            foreach (var s in steps) if (minutes >= s) return s;
            return 0;
        }

        /// <summary>All frames a sidetone change sends, in order (level = HeadsetControl 0-128).</summary>
        internal static byte[][] SidetoneFrames(HcFamily f, int pid, int level)
        {
            // tests / vectors name a catalog PID: the row's "sidetone_save" decides (Nova 7 Gen 2)
            var row = OtherHeadsets.Catalog.FirstOrDefault(m => m.Family == f && m.Info.Pids.Contains(pid));
            return SidetoneFrames(f, row != null && row.SidetoneSave, level);
        }

        /// <summary>save: the model pack's "sidetone_save" (Nova 7 family only: HeadsetControl steelseries_arctis_nova_7.hpp sends
        /// the 00 09 save frame only for the Gen 2, PID 0x227e).</summary>
        internal static byte[][] SidetoneFrames(HcFamily f, bool save, int level)
        {
            switch (f)
            {
                case HcFamily.SsArctis1:
                case HcFamily.SsArctis7: return new[] { Arctis1Sidetone(level), L(0x06, 0x09) };
                case HcFamily.SsArctis9: return new[] { Arctis9Sidetone(level), L(0x90, 0x00) };
                case HcFamily.SsArctisProWireless: return new[] { L(0x39, 0xAA, Hc.MapU8(level, 0, 128, 0x00, 0x09)), L(0x90, 0xAA) };
                case HcFamily.SsNovaProWireless: return new[] { L(0x06, 0x39, NovaProSidetoneLevel(level)), L(0x06, 0x09) };
                case HcFamily.SsNova3: return new[] { N(0x06, 0x39, Thresh4(level)), N(0x06, 0x09) };   // feature reports
                case HcFamily.SsNova7:
                    return save ? new[] { N(0x00, 0x39, Hc.Discrete(4, level)), N(0x00, 0x09) }
                                         : new[] { N(0x00, 0x39, Hc.Discrete(4, level)) };
                case HcFamily.SsArctis7Plus: return new[] { N(0x00, 0x39, Thresh4(level)), N(0x00, 0x09) };
                case HcFamily.SsNova5: return new[] { N(0x00, 0x39, Hc.Discrete(11, level)), N(0x00, 0x09), N(0x00, 0x35, 0x01) };
                case HcFamily.SsNova3P: return new[] { N(0x00, 0x39, Hc.MapU8(level, 0, 128, 0, 0x0A)), N(0x00, 0x09) };
                case HcFamily.SsNovaProOmni:
                    {
                        int mapped = Math.Min(10, Hc.Map(level, 0, 128, 0, 10));
                        return new[] { N(0x01, 0x38, mapped > 0 ? 1 : 0, mapped) };
                    }
            }
            throw new NotSupportedException();
        }

        /// <summary>All frames an auto-off change sends, in order.</summary>
        internal static byte[][] AutoOffFrames(HcFamily f, int minutes)
        {
            switch (f)
            {
                case HcFamily.SsArctis1: return new[] { L(0x06, 0x53, Math.Min(90, minutes)), L(0x06, 0x09) };
                case HcFamily.SsArctis7: return new[] { L(0x06, 0x51, Math.Min(90, minutes)), L(0x06, 0x09) };
                case HcFamily.SsArctis9: return new[] { Arctis9AutoOff(minutes), L(0x90, 0x00) };
                case HcFamily.SsArctisProWireless: return new[] { L(0x3C, 0xAA, minutes / 10), L(0x90, 0xAA) };
                case HcFamily.SsNovaProWireless: return new[] { L(0x06, 0xC1, NovaProAutoOffLevel(minutes)), L(0x06, 0x09) };
                case HcFamily.SsNova7: return new[] { N(0x00, 0xA3, minutes) };
                case HcFamily.SsArctis7Plus: return new[] { N(0x00, 0xA3, Math.Min(90, minutes)), N(0x00, 0x09) };
                case HcFamily.SsNova5: return new[] { N(0x00, 0xA3, minutes) };
                case HcFamily.SsNova3P: return new[] { N(0x00, 0xA3, Nova3PAutoOff(minutes)), N(0x00, 0x09) };
            }
            throw new NotSupportedException();
        }

        internal static byte[][] LightsFrames(HcFamily f, bool on)
        {
            switch (f)
            {
                case HcFamily.SsArctis7: return new[] { L(0x06, 0x55, 0x01, on ? 0x02 : 0x00, 0, 0, 0, 0), L(0x06, 0x09) };
                case HcFamily.SsNovaProWireless: return new[] { L(0x06, 0xBF, Hc.MapU8(on ? 1 : 0, 0, 1, 1, 10)), L(0x06, 0x09) };
            }
            throw new NotSupportedException();
        }

        // ================================================================== reply decoders (pure, used by tests)
        /// <summary>Nova 7 family battery (status reply 0xB0, hidapi-normalised). Returns false when the headset is offline.</summary>
        internal static bool DecodeNova7Battery(byte[] d, int pid, HeadsetStatus s)
        {
            // tests name a catalog PID: the row's "battery_steps_pids" decides
            var row = OtherHeadsets.Catalog.FirstOrDefault(m => (m.Family == HcFamily.SsNova7 || m.Family == HcFamily.SsNova7P) && m.Info.Pids.Contains(pid));
            return DecodeNova7Battery(d, row != null && row.BatteryStepsPids.Contains(pid), s);
        }

        /// <summary>steps: the PID reports battery as 0-4 steps (pack key "battery_steps_pids", from HeadsetControl
        /// steelseries_arctis_nova_7.hpp / nova_7p.hpp), else as percent.</summary>
        internal static bool DecodeNova7Battery(byte[] d, bool steps, HeadsetStatus s)
        {
            if (d.Length < 4) throw BadReplyS();
            if (d[3] == 0x00) return false;
            int level = steps ? Hc.Map(d[2], 0, 4, 0, 100) : d[2];
            SetBatteryS(s, Math.Min(100, level));
            s.Charging = d[3] == 0x01 || d[3] == 0x02; s.ChargingKnown = true;
            return true;
        }

        internal static int ChatMixFrom(int gameRaw, int chatRaw, int max)
        {
            int game = Hc.Map(gameRaw, 0, max, 0, 64);
            int chat = Hc.Map(chatRaw, 0, max, 0, -64);
            return 64 - (chat + game);
        }

        internal static int Arctis7ChatMix(int game, int chat)
        {
            if (game == 0 && chat == 0) return 64;
            if (game == 0) return 64 - (255 - chat);
            return 64 + (255 - game);
        }

        static DeviceException BadReplyS() { return new DeviceException("Headset sent an unexpected reply"); }
        static void SetBatteryS(HeadsetStatus s, int p) { s.BatteryPercent = Math.Max(0, Math.Min(100, p)); s.BatteryKnown = true; }

        // ================================================================== IHeadset
        void SendAll(byte[][] frames)
        {
            foreach (var f in frames)
            {
                if (Def.Family == HcFamily.SsNova3) SendFeature(Io, f); else Send(Io, f);
            }
        }

        protected override void DoSidetone(int percent) { SendAll(SidetoneFrames(Def.Family, Def.SidetoneSave, Hc.PercentToLevel(percent))); }
        protected override void DoAutoOff(int minutes) { SendAll(AutoOffFrames(Def.Family, minutes)); }
        protected override void DoLights(bool on) { SendAll(LightsFrames(Def.Family, on)); }

        protected override void ReadInto(HeadsetStatus s)
        {
            switch (Def.Family)
            {
                case HcFamily.SsArctis1:
                    {
                        var r = Request(Io, new byte[] { 0x06, 0x12 }, 8, Timeout);
                        if (r == null) throw NoAnswer();
                        if (r.Length > 2 && r[2] == 0x01) throw Offline();
                        if (r.Length > 3) SetBattery(s, Hc.Map(r[3], 0, 100, 0, 100));
                        break;
                    }
                case HcFamily.SsArctis7:
                    {
                        var r = Request(Io, new byte[] { 0x06, 0x18 }, 8, Timeout);
                        if (r == null) throw NoAnswer();
                        if (r.Length > 2) SetBattery(s, Hc.Map(r[2], 0, 100, 0, 100));
                        var c = Request(Io, new byte[] { 0x06, 0x24 }, 8, Timeout);
                        if (c != null && c.Length > 3) { s.ChatMix = Arctis7ChatMix(c[2], c[3]); s.ChatMixKnown = true; }
                        break;
                    }
                case HcFamily.SsArctis9:
                    {
                        var r = Request(Io, new byte[] { 0x00, 0x20 }, 12, Timeout);
                        if (r == null) throw NoAnswer();
                        if (r.Length < 11) throw BadReply();
                        if (r[4] == 0xFF) throw Offline();
                        SetBattery(s, Hc.Map(r[3], 0x64, 0x9A, 0, 100));
                        s.Charging = r[4] == 0x01; s.ChargingKnown = true;
                        s.ChatMix = 64 - (Hc.Map(r[10], 0, 19, 0, -64) + Hc.Map(r[9], 0, 19, 0, 64)); s.ChatMixKnown = true;
                        break;
                    }
                case HcFamily.SsArctisProWireless:
                    {
                        var st = Request(Io, L(0x41, 0xAA), 2, Timeout);
                        if (st == null) throw NoAnswer();
                        if (st.Length > 0 && st[0] == 0x02) throw Offline();
                        var b = Request(Io, L(0x40, 0xAA), 1, Timeout);
                        if (b == null || b.Length < 1) throw NoAnswer();
                        SetBattery(s, Hc.Map(b[0], 0x00, 0x04, 0, 100));
                        break;
                    }
                case HcFamily.SsNovaProWireless:
                    {
                        var r = Request(Io, L(0x06, 0xB0), 128, Timeout);
                        if (r == null) throw NoAnswer();
                        if (r.Length < 16) throw BadReply();
                        if (r[15] == 0x01) throw Offline();
                        SetBattery(s, Hc.Map(r[6], 0, 8, 0, 100));
                        s.Charging = r[15] == 0x02; s.ChargingKnown = true;
                        break;
                    }
                case HcFamily.SsNova3:
                    break;   // nothing readable (sidetone/EQ/mic setters only)
                case HcFamily.SsNova7:
                case HcFamily.SsNova7P:
                    {
                        var d = Request(Io, new byte[] { 0x00, 0xB0 }, 128, Timeout);
                        if (d == null) throw NoAnswer();
                        if (!DecodeNova7Battery(d, Def.BatteryStepsPids.Contains(Pid), s)) throw Offline();
                        if (Def.Family == HcFamily.SsNova7 && d.Length >= 6) { s.ChatMix = ChatMixFrom(d[4], d[5], 100); s.ChatMixKnown = true; }
                        if (Def.SidetoneReadable)   // pack "sidetone_readable" (Gen 2 only: HeadsetControl getSidetone)
                        {
                            var a = ReadAudioSettings(Io);
                            if (a != null && a.Length >= 4 && a[2] < 4)
                            {
                                int[] levels = { 0, 43, 85, 128 };
                                s.SidetoneOn = a[2] != 0; s.SidetonePercent = Hc.LevelToPercent(levels[a[2]]); s.SidetoneKnown = true;
                            }
                        }
                        break;
                    }
                case HcFamily.SsArctis7Plus:
                    {
                        var d = Request(Io, new byte[] { 0x00, 0xB0 }, 128, Timeout);
                        if (d == null) throw NoAnswer();
                        if (d.Length < 6) throw BadReply();
                        if (d[1] == 0x01) throw Offline();
                        SetBattery(s, Math.Min(100, Hc.Map(d[2], 0, 4, 0, 100)));
                        s.Charging = d[3] == 0x01; s.ChargingKnown = true;
                        s.ChatMix = ChatMixFrom(d[4], d[5], 0x64); s.ChatMixKnown = true;
                        break;
                    }
                case HcFamily.SsNova5:
                    {
                        var d = Request(Io, new byte[] { 0x00, 0xB0 }, 128, Timeout);
                        if (d == null) throw NoAnswer();
                        if (d.Length < 16) throw BadReply();
                        if (d[1] == 0x02) throw Offline();
                        SetBattery(s, d[3]);
                        s.Charging = d[4] == 0x01; s.ChargingKnown = true;
                        s.ChatMix = ChatMixFrom(d[5], d[6], 100); s.ChatMixKnown = true;
                        var a = ReadAudioSettings(Io);
                        if (a != null && a.Length >= 63 && a[62] < 11)
                        {
                            int[] levels = { 0, 16, 27, 38, 49, 60, 71, 82, 93, 104, 128 };
                            s.SidetoneOn = a[62] != 0; s.SidetonePercent = Hc.LevelToPercent(levels[a[62]]); s.SidetoneKnown = true;
                        }
                        break;
                    }
                case HcFamily.SsNova3P:
                    {
                        var d = Request(Io, new byte[] { 0x00, 0xB0 }, 128, Timeout);
                        if (d == null) throw NoAnswer();
                        if (d.Length < 5) throw BadReply();
                        if (d[1] == 0x02) throw Offline();
                        SetBattery(s, d[3]);
                        s.Charging = d[4] == 0x01; s.ChargingKnown = true;
                        break;
                    }
                case HcFamily.SsNovaProOmni:
                    {
                        Io.Flush();
                        Send(Io, N(0x01, 0xB0));
                        var deadline = DateTime.UtcNow.AddMilliseconds(Timeout);
                        byte[] r = null;
                        while (true)
                        {
                            int left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                            var x = Io.Read(Math.Max(1, left), 128);
                            if (x == null) throw NoAnswer();
                            if (x.Length >= 2 && x[0] == 0x01 && x[1] == 0xB0) { r = x; break; }
                            if (left <= 0) throw NoAnswer();   // unsolicited 07 xx reports only
                        }
                        if (r.Length < 16) throw BadReply();
                        if (r[15] == 0x01) throw Offline();
                        if (r[6] > 100) throw BadReply();
                        SetBattery(s, r[6]);
                        s.Charging = r[15] == 0x02; s.ChargingKnown = true;
                        break;
                    }
            }
        }

        /// <summary>SteelSeriesNovaDevice::readAudioSettings: 00 20, skip up to 8 async 0xB0 reports. Null if unavailable.</summary>
        internal static byte[] ReadAudioSettings(IHcIo io)
        {
            io.Flush();
            if (!io.Write(N(0x00, 0x20))) return null;
            for (int i = 0; i < 8; i++)
            {
                var r = io.Read(Timeout, Nova);
                if (r == null || r.Length == 0) return null;
                if (r[0] == 0xB0) continue;
                return r[0] == 0x20 ? r : null;
            }
            return null;
        }
    }
}
