// Drivers\HcLogitechDriver.cs - Logitech G headsets on their own dongle or cable (HeadsetControl port family;
// models: devices\hc-logitech\*.json). Never touches Logitech receivers or mice (046D:Cxxx is forbidden).
// Reference: Sapd/HeadsetControl @ beab03c6 lib/devices/logitech_*.hpp (frames cited in src\HeadsetsLogitech.cs).
// Detect/Open: HeadsetControlBase.cs.
using System.Collections.Generic;

namespace Perifericious
{
    public sealed class HcLogitechDriver : HeadsetControlDriverBase
    {
        public override string Id { get { return "hc-logitech"; } }
        public override string DisplayName { get { return "Logitech G headsets (own dongle or cable)"; } }

        protected override IEnumerable<FrameVector> FamilyVectors()
        {
            return new[]
            {
                FrameVector.Of("G535 battery request", Src + "logitech_g535.hpp", 20,
                    () => new[] { LogitechHeadset.BatteryRequest(HcFamily.LgG535) }, "11 FF 05 0D"),
                FrameVector.Of("G PRO battery request", Src + "logitech_gpro.hpp", 20,
                    () => new[] { LogitechHeadset.BatteryRequest(HcFamily.LgGPro) }, "11 FF 06 0D"),
                FrameVector.Of("G432 sidetone 64", Src + "logitech_g432.hpp", 20,
                    () => new[] { LogitechHeadset.SidetoneFrame(HcFamily.LgG432, 64) }, "11 FF 05 1E 32"),
                FrameVector.Of("G930 battery request (feature report)", Src + "logitech_g930.hpp", 64,
                    () => new[] { LogitechHeadset.G930BatteryRequest() }, "FF 09 00 FD F4 10 05 B1 BF A0 04"),
            };
        }
    }
}
