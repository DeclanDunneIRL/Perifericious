// Drivers\DemoDriver.cs - fake in-memory devices for UI work and screenshots without the hardware (C# 5).
// Enabled ONLY by the command line: Perifericious.exe --demo <kind>:<model-name-substring> (repeatable), e.g.
//   --demo headset:"HS80 MAX"  --demo mouse:"G502 X PLUS"  --demo keyboard:"4-zone"  --demo other:bluetooth
// Each spec picks the first catalog model (any driver, packs included) of that kind whose vendor+name contains the text, and
// asks that model's driver (IDemoSource.CreateDemo) for an in-memory device with the same capabilities. A driver without
// IDemoSource gives an empty demo device. Writes only change the fake. Nothing is ever
// sent to hardware. Every demo device has IsDemo = true and Route = "Demo" so the UI can tag it.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Media;

namespace Perifericious
{
    public sealed class DemoDriver : IDeviceDriver
    {
        public const string DriverId = "demo";

        /// <summary>"kind:substring" specs; filled from the command line once (tests may add more).</summary>
        public static readonly List<string> Specs = ParseArgs(Environment.GetCommandLineArgs());

        /// <summary>Specs that matched no catalog model (shown in the Supported devices view).</summary>
        public static readonly List<string> Problems = new List<string>();

        public static List<string> ParseArgs(string[] args)
        {
            var l = new List<string>();
            for (int i = 0; i + 1 < args.Length; i++)
                if (string.Equals(args[i], "--demo", StringComparison.OrdinalIgnoreCase)) l.Add(args[++i]);
            return l;
        }

        public string Id { get { return DriverId; } }
        public string DisplayName { get { return "Demo devices (--demo)"; } }
        public int Priority { get { return 0; } }
        public IEnumerable<SupportedModel> Models { get { return new SupportedModel[0]; } }   // borrows every other driver's models

        static bool KindMatches(string kind, DeviceKind k)
        {
            switch (kind)
            {
                case "headset": return k == DeviceKind.Headset;
                case "mouse": return k == DeviceKind.Mouse;
                case "keyboard": return k == DeviceKind.Keyboard;
                case "other": case "bluetooth": return k == DeviceKind.Other;
                default: return false;
            }
        }

        /// <summary>The catalog model a spec selects, or null.</summary>
        public static SupportedModel Resolve(string spec)
        {
            int c = spec.IndexOf(':');
            if (c <= 0) return null;
            string kind = spec.Substring(0, c).Trim().ToLowerInvariant(), text = spec.Substring(c + 1).Trim().Trim('"');
            return DriverCatalog.Drivers.Where(d => d.Id != DriverId).SelectMany(d => { try { return d.Models.ToList(); } catch { return new List<SupportedModel>(); } })
                .FirstOrDefault(m => KindMatches(kind, m.Kind) && (m.Vendor + " " + m.Name).IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            var res = new List<DeviceCandidate>();
            for (int i = 0; i < Specs.Count; i++)
            {
                var m = Resolve(Specs[i]);
                if (m == null)
                {
                    lock (Problems) if (!Problems.Contains(Specs[i])) Problems.Add(Specs[i]);
                    continue;
                }
                res.Add(new DeviceCandidate { Key = "demo:" + i + ":" + m.Name, Label = "Demo " + m.Vendor + " " + m.Name, Model = m, Kind = m.Kind, Tag = m });
            }
            return res;
        }

        public IDevice Open(DeviceCandidate c) { return Create((SupportedModel)c.Tag, c.Key); }


        /// <summary>Builds the fake device for a model (public for tests and screenshots). The model's own driver builds it
        /// (IDemoSource); there is no per-driver code here.</summary>
        public static IDevice Create(SupportedModel m, string key)
        {
            IDevice d = null;
            var src = m != null ? DriverCatalog.Find(m.Driver) as IDemoSource : null;
            if (src != null) d = src.CreateDemo(m, key);
            return d ?? new DemoDevice(m, key);
        }
    }
}