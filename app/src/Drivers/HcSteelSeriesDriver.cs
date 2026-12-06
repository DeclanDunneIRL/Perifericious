// Drivers\HcSteelSeriesDriver.cs - SteelSeries Arctis headsets (HeadsetControl port family; models: devices\hc-steelseries\*.json).
// Reference: Sapd/HeadsetControl @ beab03c6 lib/devices/steelseries_*.hpp (frames cited in src\HeadsetsSteelSeries.cs).
// Detect/Open: HeadsetControlBase.cs.
using System.Collections.Generic;

namespace Perifericious
{
    public sealed class HcSteelSeriesDriver : HeadsetControlDriverBase
    {
        public override string Id { get { return "hc-steelseries"; } }
        public override string DisplayName { get { return "SteelSeries Arctis headsets"; } }

        protected override IEnumerable<FrameVector> FamilyVectors()
        {
            return new[]
            {
                FrameVector.Of("Arctis 1 sidetone 128 + save", Src + "steelseries_arctis_1.hpp", 31,
                    () => SteelSeriesHeadset.SidetoneFrames(HcFamily.SsArctis1, 0x12B3, 128), "06 35 01 00 12", "06 09"),
                FrameVector.Of("Arctis 1 SetSidetone(50 %) via device", Src + "steelseries_arctis_1.hpp", 31,
                    () => Record("SteelSeries", "Arctis 1 Wireless", 0x12B3, h => h.SetSidetone(50)), "06 35 01 00 09", "06 09"),
                FrameVector.Of("Arctis 9 sidetone 128", Src + "steelseries_arctis_9.hpp", 31,
                    () => new[] { SteelSeriesHeadset.Arctis9Sidetone(128) }, "06 00 FD"),
                FrameVector.Of("Arctis Nova 7 Gen 2 SetSidetone(34 %) via device", "HeadsetControl tests/test_steelseries_sidetone.cpp", 64,
                    () => Record("SteelSeries", "Arctis Nova 7 Wireless Gen 2", 0x227E, h => h.SetSidetone(34)), "00 39 01", "00 09"),
                // steelseries_arctis_nova_7.hpp: the 00 09 save frame is sent only for the Gen 2 (pack "sidetone_save")
                FrameVector.Of("Arctis Nova 7 SetSidetone(34 %) via device (no save)", Src + "steelseries_arctis_nova_7.hpp", 64,
                    () => Record("SteelSeries", "Arctis Nova 7", 0x2202, h => h.SetSidetone(34)), "00 39 01"),
                FrameVector.Of("Arctis Nova 7 Gen 2 SetAutoOff(15) via device", Src + "steelseries_arctis_nova_7.hpp", 64,
                    () => Record("SteelSeries", "Arctis Nova 7 Wireless Gen 2", 0x227E, h => h.SetAutoOff(15)), "00 A3 0F"),
            };
        }
    }
}
