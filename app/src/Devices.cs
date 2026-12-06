// Devices.cs - shared device contracts for Perifericious (C# 5). Every device module builds on these types;
// the UI only talks to devices through them. Keep this file free of protocol code.
using System;
using System.Collections.Generic;
using System.Windows.Media;

namespace Perifericious
{
    public enum DeviceKind { Headset, Keyboard, Mouse, Other }   // Other: e.g. a Bluetooth peripheral of no known class

    /// <summary>One supported product (catalog entry). Modules publish these through a static Models property.</summary>
    public sealed class SupportedModel
    {
        public string Vendor;            // "Corsair"
        public string Name;              // "HS80 RGB Wireless"
        public DeviceKind Kind;
        public int Vid;                  // USB vendor ID (0 for Bluetooth-only entries)
        public int[] Pids;               // USB product IDs that identify it (receiver and/or cable); empty for Bluetooth
        public string Module;            // "corsair-bragi", "logitech-hidpp", "legion-spectrum", "legion-4zone", "headsetcontrol", "bluetooth"
        public bool VerifiedOnHardware;  // true ONLY for devices actually tested by this project on real hardware
        public string Capabilities;      // short human summary, e.g. "battery, sidetone, auto-off, lighting (2 zones)"
        public string Source;            // protocol reference (project + file)
        // ---- driver framework (src\Core): filled by ModelPacks / the drivers
        public string Driver;            // IDeviceDriver.Id that drives it ("corsair-bragi", "hc-steelseries", ...)
        public int[] Wpids;              // Logitech wireless product IDs (what a receiver reports); null elsewhere. Pids keeps USB IDs + wpids for compatibility
        public string Notes;             // quirks / caveats for docs and tooltips
        public string PackFile;          // model pack it came from ("devices/corsair-bragi/void-wireless-v2.json" or a full local path)
        public bool FromLocalFile;       // loaded from a 'devices' folder outside the exe: always Untested
        public object Protocol;          // driver-specific parsed parameters (e.g. BragiModel); never shown
        /// <summary>"Verified", "Untested" or "Untested (from local device file)".</summary>
        public string Status { get { return VerifiedOnHardware ? "Verified" : FromLocalFile ? "Untested (from local device file)" : "Untested"; } }
        public override string ToString() { return Vendor + " " + Name; }
    }

    /// <summary>Which headset controls a model actually has. The UI shows only these.</summary>
    public sealed class HeadsetCaps
    {
        public bool Battery, Charging, Firmware;
        public bool Sidetone;            // 0-100 %, 0 = off
        public bool AutoOff;             // inactivity power-off
        public int[] AutoOffChoices;     // minutes the device accepts (0 = never); null = 0,5,10,15,30,60,90
        public bool MicState;            // mic boom up/down or mute state is readable
        public bool ChatMix;             // game/chat balance is readable
        public bool Lighting;
        public string[] LightingZones;   // e.g. {"Top","Bottom"} or {"Logo"}; null/empty when no lighting
        public bool Eq;                  // host EQ via Equalizer APO applies (any headset that is a Windows audio device)
    }

    /// <summary>Snapshot of a headset's state. A field whose *Known flag is false could not be read (timeout / refused /
    /// unsupported): its value is a meaningless default and must not be shown as real.</summary>
    public sealed class HeadsetStatus
    {
        public double BatteryPercent;    // 0.0 - 100.0; only valid when BatteryKnown
        public bool BatteryKnown;
        public bool Charging;
        public bool ChargingKnown;
        public string Firmware;          // e.g. "0.17.319", or "n/a"
        public bool SidetoneOn;
        public int SidetonePercent;      // stored sidetone level 0-100 (kept even while sidetone is off)
        public bool SidetoneKnown;
        public int AutoOffMinutes;       // 0 = never (auto-off disabled)
        public int AutoOffStoredMinutes; // stored timeout in minutes, even while auto-off is disabled
        public bool AutoOffKnown;
        public bool MicBoomUp;           // true = boom up / mic muted
        public bool MicKnown;
        public int ChatMix;              // 0 = all game, 64 = balanced, 128 = all chat (HeadsetControl convention)
        public bool ChatMixKnown;
        public bool SoftwareMode;        // Corsair: true = host-controlled (prop 0x03 == 2)
        public bool ModeKnown;
        public string Route;             // "Wireless", "USB cable", "Bluetooth"

        static string Kn(bool known, string v) { return known ? v : "?"; }

        public override string ToString()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            return string.Format(ci,
                "Route={0} Battery={1}% Charging={2} Firmware={3} Sidetone={4} ({5}%) AutoOff={6} min (stored {7}) MicBoomUp={8} ChatMix={9} SoftwareMode={10}",
                Route, Kn(BatteryKnown, BatteryPercent.ToString("0.0", ci)), Kn(ChargingKnown, Charging.ToString()), Firmware,
                Kn(SidetoneKnown, SidetoneOn ? "on" : "off"), Kn(SidetoneKnown, SidetonePercent.ToString(ci)),
                Kn(AutoOffKnown, AutoOffMinutes.ToString(ci)), Kn(AutoOffKnown, AutoOffStoredMinutes.ToString(ci)),
                Kn(MicKnown, MicBoomUp.ToString()), Kn(ChatMixKnown, ChatMix.ToString(ci)), Kn(ModeKnown, SoftwareMode.ToString()));
        }
    }

    /// <summary>Any controllable headset. Methods block and may throw DeviceException with a short, user-facing message.
    /// Setters for a capability the model lacks throw NotSupportedException.</summary>
    public interface IHeadset : IDisposable
    {
        SupportedModel Model { get; }
        HeadsetCaps Caps { get; }
        string Route { get; }
        HeadsetStatus ReadStatus();
        void SetSidetone(int percent);                       // 0 = off
        void SetAutoOff(int minutes);                        // 0 = never
        void SetLighting(Color[] zoneColors, int brightness); // one colour per Caps.LightingZones entry; brightness 0-100
        void ReleaseLighting();                              // hand lighting back to the device (hardware mode)
    }
}
