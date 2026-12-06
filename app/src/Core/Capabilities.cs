// Core\Capabilities.cs - the device model of Perifericious (C# 5): IDevice plus one small interface per feature.
// A device offers a capability only when the hardware has it. Always ask with device.Cap<T>() (see DeviceCaps): it works for
// devices that implement the interface directly and for adapters that hand out capability objects (ICapabilityProvider).
//
// Rules for every capability:
//   - Every call blocks and may do I/O: run it on the device's worker (DeviceRegistry.Run), never on the UI thread.
//   - Reads return Reading<T>: Known = false means "could not be read" (unsupported, write-only, timeout). Never show its Value.
//   - Writes throw DeviceException (short user-facing text), ArgumentOutOfRangeException for bad input,
//     NotSupportedException only for a programming error (the capability object always matches the hardware).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    /// <summary>A value read from a device, with an explicit known/unknown state (the *Known discipline of HeadsetStatus).</summary>
    public struct Reading<T>
    {
        readonly bool known;
        readonly T value;
        readonly string why;

        Reading(bool k, T v, string w) { known = k; value = v; why = w; }

        public static Reading<T> Of(T v) { return new Reading<T>(true, v, null); }
        public static Reading<T> Unknown(string why) { return new Reading<T>(false, default(T), why ?? "unknown"); }

        public bool Known { get { return known; } }
        /// <summary>Only meaningful when Known.</summary>
        public T Value { get { return value; } }
        /// <summary>Why the value is unknown ("write-only", "not answering", ...); null when Known.</summary>
        public string Why { get { return known ? null : (why ?? "unknown"); } }
        public T Or(T fallback) { return known ? value : fallback; }

        public override string ToString()
        {
            if (!known) return "? (" + Why + ")";
            object o = value;
            if (o is Color[]) return string.Join(" ", ((Color[])o).Select(c => string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B)));
            if (o is int[]) return string.Join(",", (int[])o);
            return Convert.ToString(o, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>One connected (or demo) device. Identity and state only; features are capability interfaces.</summary>
    public interface IDevice : IDisposable
    {
        SupportedModel Model { get; }
        DeviceKind Kind { get; }
        /// <summary>"Wireless", "USB cable", "Bluetooth", "LIGHTSPEED receiver", "Demo" ...</summary>
        string Route { get; }
        /// <summary>Short user-facing state: "Connected", "Not connected", "Not answering - is it on?" ...</summary>
        string StateText { get; }
        /// <summary>Stable identity of this physical device for this session (driver id + interface + slot).</summary>
        string Key { get; }
        string DriverId { get; }
        /// <summary>True for DemoDriver devices (fake, in memory). The UI must tag them 'Demo'.</summary>
        bool IsDemo { get; }
    }

    /// <summary>Optional: a device whose capabilities are decided at run time hands them out here (null = not supported).</summary>
    public interface ICapabilityProvider
    {
        object GetCapability(Type capability);
    }

    // ------------------------------------------------------------------ capabilities

    public sealed class BatteryReading
    {
        public Reading<double> Percent = Reading<double>.Unknown("not reported");   // 0.0-100.0
        public Reading<bool> Charging = Reading<bool>.Unknown("not reported");
        public Reading<int> VoltageMv = Reading<int>.Unknown("not reported");
        public override string ToString() { return "battery " + (Percent.Known ? Percent.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "%" : Percent.ToString()) + " charging " + Charging + (VoltageMv.Known ? " " + VoltageMv.Value + " mV" : ""); }
    }

    public interface IBattery { BatteryReading ReadBattery(); }

    /// <summary>Sidetone (hearing your own voice), as a percentage: 0 = off.</summary>
    public interface ISidetone
    {
        /// <summary>Distinct device values including off: 2 = on/off only, 101 = 0-100 %.</summary>
        int SidetoneSteps { get; }
        bool SidetoneReadable { get; }
        Reading<int> ReadSidetone();
        void SetSidetone(int percent);
    }

    /// <summary>Inactivity power-off in minutes, 0 = never.</summary>
    public interface IAutoOff
    {
        int[] AutoOffChoices { get; }
        bool AutoOffReadable { get; }
        Reading<int> ReadAutoOff();
        void SetAutoOff(int minutes);
    }

    /// <summary>Mic boom up / muted state (read-only).</summary>
    public interface IMicState { Reading<bool> ReadMicMuted(); }

    /// <summary>Game/chat balance, HeadsetControl scale: 0 = all game, 64 = balanced, 128 = all chat (read-only).</summary>
    public interface IChatMix { Reading<int> ReadChatMix(); }

    /// <summary>Named lighting zones with one colour each.</summary>
    public interface IZoneLighting
    {
        string[] Zones { get; }
        /// <summary>True when only on/off works (colour is ignored; any non-black colour with brightness > 0 = on).</summary>
        bool OnOffOnly { get; }
        /// <summary>False when the current colours cannot be read back (most devices): ReadZones is then always unknown.</summary>
        bool LightingReadable { get; }
        /// <summary>False until a live record-write-readback-restore test passed on real hardware for this lighting path.</summary>
        bool LightingVerified { get; }
        Reading<Color[]> ReadZones();
        /// <summary>One colour per Zones entry (missing = black), brightness 0-100.</summary>
        void SetZones(Color[] colors, int brightness);
        /// <summary>Hand lighting back to the device's own (hardware/onboard) mode.</summary>
        void ReleaseLighting();
        /// <summary>True when ReleaseLighting really hands control back (the UI only offers the button then).</summary>
        bool CanReleaseLighting { get; }
        /// <summary>Distinct non-zero brightness levels the hardware has (e.g. 2 = low/high); 0 = continuous 1-100.</summary>
        int BrightnessLevels { get; }
    }

    /// <summary>Device-side lighting effects that take zone colours (e.g. Legion 4-zone: static, breathing, wave, smooth).</summary>
    public interface IZoneEffects
    {
        string[] EffectNames { get; }
        int MinSpeed { get; }
        int MaxSpeed { get; }
        int MinLevel { get; }
        int MaxLevel { get; }
        string[] Directions { get; }
        /// <summary>What Perifericious last set in this process (the protocol is write-only); unknown before the first write.</summary>
        Reading<string> LastSet { get; }
        void SetEffect(string effect, int speed, int level, Color[] zones, string direction);
        void LightsOff();
    }

    /// <summary>Per-key keyboard with stored profiles and effects (Legion Spectrum).</summary>
    public interface IPerKeyEffects
    {
        int MinProfile { get; }
        int MaxProfile { get; }
        Reading<int> ReadProfile();
        void SetProfile(int profile);
        string[] EffectNames { get; }
        int MinSpeed { get; }
        int MaxSpeed { get; }
        /// <summary>The profile's effect list exactly as the device returned it (for undo); null when it cannot be read.</summary>
        byte[] ReadProfileRaw(int profile);
        bool CanRestore(byte[] raw);
        void RestoreProfileRaw(byte[] raw);
        string DescribeProfile(int profile);
        /// <summary>Structured view of a stored profile (for the UI to preselect its first effect); throws DeviceException.</summary>
        PerKeyProfileInfo ReadProfileInfo(int profile);
        /// <summary>Same, from bytes returned by ReadProfileRaw; null when they cannot be parsed.</summary>
        PerKeyProfileInfo ParseProfileRaw(byte[] raw);
        /// <summary>One line about the keyboard ("ISO layout, 101 keys"); "" when unknown. Worker thread.</summary>
        string LayoutSummary { get; }
        void SetStaticColor(Color c);
        void SetEffect(string effect, Color? color, int speed);
        Reading<bool> ReadLogo();
        void SetLogo(bool on);
    }

    public interface IBrightness
    {
        int MinBrightness { get; }
        int MaxBrightness { get; }
        Reading<int> ReadBrightness();
        void SetBrightness(int level);
    }

    public interface IDpi
    {
        /// <summary>Every selectable DPI value, ascending (does I/O the first time).</summary>
        int[] ReadDpiChoices();
        Reading<int> ReadDpi();
        /// <summary>Snaps to the nearest choice; returns the value set.</summary>
        int SetDpi(int dpi);
    }

    /// <summary>USB report rate as an interval in microseconds (1000 us = 1000 Hz, 125 us = 8000 Hz).</summary>
    public interface IReportRate
    {
        int[] ReadRateChoicesUs();
        Reading<int> ReadRateUs();
        /// <summary>allowHostMode: switch onboard profiles off first when the device refuses the change in onboard mode.</summary>
        int SetRateUs(int us, bool allowHostMode);
    }

    /// <summary>Onboard (device-stored) profile mode on/off. Never writes profile memory.</summary>
    public interface IOnboardProfiles
    {
        Reading<bool> ReadOnboardMode();
        void SetOnboardMode(bool onboard);
        Reading<int> ReadActiveProfile();
    }

    public interface IFirmwareInfo { Reading<string> ReadFirmware(); }

    /// <summary>The device is a Windows audio endpoint, so the host EQ (Equalizer APO, Eq.cs) applies to it.</summary>
    public interface IHostEq
    {
        /// <summary>The Windows playback device name Equalizer APO matches (from the model pack's "eq_device").</summary>
        string AudioDeviceName { get; }
    }

    /// <summary>Whether Perifericious (software mode) or the device itself (hardware mode) currently controls it (read-only).</summary>
    public interface IControlMode { Reading<bool> ReadAppControl(); }

    /// <summary>Everything a live test may change, captured raw so it can be put back exactly (used by test-driverkit --live).</summary>
    public sealed class StateSnapshot
    {
        /// <summary>Human-readable list of what was captured ("headset 0x47=0x0123 ...").</summary>
        public string Text;
        /// <summary>False when some value could not be read: then nothing may be written.</summary>
        public bool Complete;
        public object Data;
        public override string ToString() { return (Complete ? "" : "(incomplete) ") + Text; }
    }

    public interface IStateSnapshot
    {
        StateSnapshot CaptureState();
        void RestoreState(StateSnapshot s);
    }

    /// <summary>A stored per-key profile in words, plus its first effect for preselecting the UI.</summary>
    public sealed class PerKeyProfileInfo
    {
        public string Description;
        public int Layers;
        /// <summary>One of IPerKeyEffects.EffectNames, or null when the first effect has no matching name.</summary>
        public string FirstEffect;
        public int FirstSpeed;
        /// <summary>null = random colours; Colors.Transparent = no colour information.</summary>
        public Color? FirstColor = Colors.Transparent;
    }

    // ------------------------------------------------------------------ helpers

    public static class DeviceCaps
    {
        /// <summary>Every capability interface, in display order.</summary>
        public static readonly Type[] All =
        {
            typeof(IBattery), typeof(IFirmwareInfo), typeof(ISidetone), typeof(IAutoOff), typeof(IMicState), typeof(IChatMix),
            typeof(IDpi), typeof(IReportRate), typeof(IOnboardProfiles), typeof(IBrightness),
            typeof(IZoneLighting), typeof(IZoneEffects), typeof(IPerKeyEffects), typeof(IHostEq)
        };

        /// <summary>The capability, or null when the device does not have it.</summary>
        public static T Cap<T>(this IDevice d) where T : class { return (T)Get(d, typeof(T)); }

        public static bool Has<T>(this IDevice d) where T : class { return Get(d, typeof(T)) != null; }

        public static object Get(IDevice d, Type t)
        {
            if (d == null) return null;
            var p = d as ICapabilityProvider;
            // A provider decides alone: a capability it does not hand out is absent even when the class implements the interface
            // (e.g. a mouse class implementing IOnboardProfiles for models whose firmware lacks feature 0x8100).
            if (p != null) { var c = p.GetCapability(t); return c != null && t.IsInstanceOfType(c) ? c : null; }
            return t.IsInstanceOfType(d) ? d : null;   // implemented directly by the device class
        }

        public static List<Type> List(IDevice d) { return All.Where(t => Get(d, t) != null).ToList(); }

        /// <summary>"IBattery" -> "battery", "IZoneLighting" -> "zone lighting".</summary>
        public static string Label(Type t)
        {
            switch (t.Name)
            {
                case "IBattery": return "battery"; case "IFirmwareInfo": return "firmware"; case "ISidetone": return "sidetone";
                case "IAutoOff": return "auto-off"; case "IMicState": return "mic state"; case "IChatMix": return "chat-mix";
                case "IDpi": return "DPI"; case "IReportRate": return "report rate"; case "IOnboardProfiles": return "onboard profiles";
                case "IBrightness": return "brightness"; case "IZoneLighting": return "lighting"; case "IZoneEffects": return "lighting effects";
                case "IPerKeyEffects": return "per-key effects"; case "IHostEq": return "host EQ";
                default: return t.Name;
            }
        }
    }
}
