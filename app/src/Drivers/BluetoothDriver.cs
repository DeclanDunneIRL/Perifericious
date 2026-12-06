// Drivers\BluetoothDriver.cs - plug-in for paired Bluetooth peripherals (protocol: src\Bluetooth.cs, a pure read of the Windows
// PnP property store: SetupDiGetClassDevs BTHENUM/BTHLE/BTHLEDEVICE/BTHHFENUM + SetupDiGetDevicePropertyW + CM_Get_DevNode_Status;
// battery key {104EA319-6EE2-4701-BD47-8DDBF425BBE5},2 as used by HaonanBian/BatteryTray drivers/bluetooth.py).
// It never opens a device handle, never starts an inquiry, pairing or connection, and claims no HID collection.
// Detect : one candidate per paired device (the enumeration is shared through the snapshot: one pass per scan).
// Open   : wraps the entry; battery and connection state are re-read from the property store on demand.
using System;
using System.Collections.Generic;
using System.Linq;

namespace Perifericious
{
    public sealed class BluetoothDriver : IDeviceDriver, IListsOnBluetoothPage, IDemoSource
    {
        public const string DriverId = "bluetooth";
        public string Id { get { return DriverId; } }
        public string DisplayName { get { return "Bluetooth peripherals (Windows battery / connection state)"; } }
        public int Priority { get { return 10; } }
        public IEnumerable<SupportedModel> Models { get { return BluetoothPeripherals.Models; } }

        internal static List<BtPeripheral> Snapshot(DeviceSnapshot s) { return s.Shared("bluetooth", () => BluetoothPeripherals.Enumerate()); }

        public IEnumerable<DeviceCandidate> Detect(DeviceSnapshot present)
        {
            foreach (var p in Snapshot(present))
            {
                if (string.IsNullOrEmpty(p.Address)) continue;
                yield return new DeviceCandidate
                {
                    Key = KeyOf(p), Label = (p.Name ?? "Bluetooth device") + " (Bluetooth " + p.RedactedAddress + ")",
                    Model = BtDevice.ModelFor(p), Kind = p.Kind ?? DeviceKind.Other, Tag = p
                };
            }
        }

        public IDevice Open(DeviceCandidate c) { return new BtDevice((BtPeripheral)c.Tag); }

        /// <summary>--demo other:bluetooth: a paired device with a Windows battery value.</summary>
        public IDevice CreateDemo(SupportedModel model, string key) { return new DemoDevice(model, key).Add<IBattery>(new DemoBattery(64, null)); }

        /// <summary>Identity without the Bluetooth address (addresses are never logged): the PnP container ID.</summary>
        internal static string KeyOf(BtPeripheral p) { return "bt:" + (p.ContainerId != Guid.Empty ? p.ContainerId.ToString() : p.RedactedAddress); }
    }

    /// <summary>A paired Bluetooth peripheral. IBattery only reports what Windows itself has (often nothing for mice/keyboards).</summary>
    public sealed class BtDevice : IDevice, IBattery
    {
        readonly string address, key;
        BtPeripheral last;
        readonly SupportedModel model;

        public BtDevice(BtPeripheral p) { last = p; address = p.Address; key = BluetoothDriver.KeyOf(p); model = ModelFor(p); }

        internal static SupportedModel ModelFor(BtPeripheral p)
        {
            var g = BluetoothPeripherals.Models.First();
            return new SupportedModel
            {
                Vendor = "Bluetooth", Name = p.Name ?? "Bluetooth device", Kind = p.Kind ?? DeviceKind.Other, Vid = 0, Pids = new int[0],
                Module = g.Module, Driver = BluetoothDriver.DriverId, VerifiedOnHardware = g.VerifiedOnHardware,
                Capabilities = g.Capabilities, Source = g.Source, Notes = p.KindLabel
            };
        }

        public BtPeripheral Peripheral { get { return last; } }
        public SupportedModel Model { get { return model; } }
        public DeviceKind Kind { get { return model.Kind; } }
        public string Route { get { return "Bluetooth"; } }
        public string StateText
        {
            get { var p = last; return p.Connected == true ? "Connected" : p.Connected == false ? "Paired, not connected" : "Paired"; }
        }
        public string Key { get { return key; } }
        public string DriverId { get { return BluetoothDriver.DriverId; } }
        public bool IsDemo { get { return false; } }

        /// <summary>Re-reads the property store (7-8 ms, no radio traffic).</summary>
        public BtPeripheral Refresh()
        {
            var p = BluetoothPeripherals.Enumerate().FirstOrDefault(x => x.Address == address);
            if (p != null) last = p;
            return last;
        }

        public BatteryReading ReadBattery()
        {
            var p = Refresh();
            var r = new BatteryReading();
            if (p.BatteryPercent.HasValue) r.Percent = Reading<double>.Of(p.BatteryPercent.Value);
            else r.Percent = Reading<double>.Unknown(p.Connected == false ? "not connected" : "Windows has no battery value for it");
            r.Charging = Reading<bool>.Unknown("Bluetooth does not report charging");
            return r;
        }

        public override string ToString() { return last.ToString(); }
        public void Dispose() { }
    }
}
