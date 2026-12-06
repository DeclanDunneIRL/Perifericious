// Drivers\HcRoccatDriver.cs - ROCCAT Elo headsets (HeadsetControl port family; models: devices\hc-roccat\*.json).
// Reference: Sapd/HeadsetControl @ beab03c6 lib/devices/roccat_elo_7_1_air.hpp, roccat_elo_7_1_usb.hpp
// (frames cited in src\HeadsetsLogitech.cs, RoccatHeadset). Detect/Open: HeadsetControlBase.cs.
using System.Collections.Generic;

namespace Perifericious
{
    public sealed class HcRoccatDriver : HeadsetControlDriverBase
    {
        public override string Id { get { return "hc-roccat"; } }
        public override string DisplayName { get { return "ROCCAT Elo headsets"; } }

        protected override IEnumerable<FrameVector> FamilyVectors()
        {
            return new[]
            {
                FrameVector.Of("Elo 7.1 Air lights on", Src + "roccat_elo_7_1_air.hpp", 64,
                    () => RoccatHeadset.AirLights(true), "FF 02", "FF 03 00 01 00 01", "FF 04 00 00 FF FF FF", "FF 01"),
                FrameVector.Of("Elo 7.1 Air auto-off 10 min", Src + "roccat_elo_7_1_air.hpp", 64,
                    () => new[] { RoccatHeadset.AirAutoOff(10) }, "A1 04 06 54 02 58"),
                FrameVector.Of("Elo 7.1 USB lights on", Src + "roccat_elo_7_1_usb.hpp", 16,
                    () => RoccatHeadset.UsbLights(true), "FF 02", "FF 03 00 01", "FF 04 00 00 F4", "FF 01"),
            };
        }
    }
}
