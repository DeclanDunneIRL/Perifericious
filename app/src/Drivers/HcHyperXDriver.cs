// Drivers\HcHyperXDriver.cs - HyperX Cloud headsets (HeadsetControl port family; models: devices\hc-hyperx\*.json).
// Reference: Sapd/HeadsetControl @ beab03c6 lib/devices/hyperx_*.hpp (frames cited in src\HeadsetsHyperX.cs).
// Detect/Open: HeadsetControlBase.cs.
using System.Collections.Generic;

namespace Perifericious
{
    public sealed class HcHyperXDriver : HeadsetControlDriverBase
    {
        public override string Id { get { return "hc-hyperx"; } }
        public override string DisplayName { get { return "HyperX Cloud headsets"; } }

        protected override IEnumerable<FrameVector> FamilyVectors()
        {
            return new[]
            {
                FrameVector.Of("Cloud Alpha Wireless sidetone 64", Src + "hyperx_cloud_alpha_wireless.hpp", 31,
                    () => HyperXHeadset.AlphaSidetoneFrames(64), "21 BB 10 01", "21 BB 11 40"),
                FrameVector.Of("Cloud Alpha Wireless SetAutoOff(20) via device", Src + "hyperx_cloud_alpha_wireless.hpp", 31,
                    () => Record("HyperX", "Cloud Alpha Wireless", 0x098D, h => h.SetAutoOff(20)), "21 BB 12 14"),
                FrameVector.Of("Cloud Flight battery request", Src + "hyperx_cloud_flight.hpp", 20,
                    () => new[] { HyperXHeadset.FlightBattery() }, "21 FF 05"),
            };
        }
    }
}
