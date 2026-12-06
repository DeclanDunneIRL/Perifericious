// Hid.cs - shared Windows HID transport for Perifericious (C# 5, .NET Framework 4.x, no dependencies).
// Every device module builds on this. Do not add device-specific logic here.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace Perifericious
{
    public sealed class HidInfo
    {
        public string Path;          // lower-case device interface path
        public string Product;       // product string reported by the device
        public int UsagePage, Usage;
        public int InputLen, OutputLen, FeatureLen;   // report lengths INCLUDING the report-ID byte
        public override string ToString()
        {
            return string.Format("{0} page=0x{1:X4} usage=0x{2:X2} in={3} out={4} feat={5}", Product, UsagePage, Usage, InputLen, OutputLen, FeatureLen);
        }
    }

    public static class Hid
    {
        [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
        [DllImport("hid.dll")] static extern bool HidD_GetPreparsedData(SafeFileHandle h, out IntPtr p);
        [DllImport("hid.dll")] static extern bool HidD_FreePreparsedData(IntPtr p);
        [DllImport("hid.dll")] static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
        [DllImport("hid.dll", CharSet = CharSet.Unicode)] static extern bool HidD_GetProductString(SafeFileHandle h, byte[] b, int len);
        [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
        [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr info);
        [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        internal static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);

        [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int flags; public IntPtr r; }
        [StructLayout(LayoutKind.Sequential)] struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort a, b, c, d, e, f, g, h, i, j;
        }

        /// <summary>All present HID collections whose path contains every fragment (case-insensitive), e.g. "vid_046d", "pid_c53f".</summary>
        public static List<HidInfo> Find(params string[] fragments)
        {
            var list = new List<HidInfo>();
            foreach (var p in EnumeratePaths(fragments))
            {
                var info = Describe(p);
                if (info != null) list.Add(info);
            }
            return list;
        }

        /// <summary>Lower-case interface paths of every present HID collection containing all fragments. SetupAPI only:
        /// no device is opened (DeviceSnapshot uses this, then describes only the vendor IDs a driver asks for).</summary>
        public static List<string> EnumeratePaths(params string[] fragments)
        {
            var list = new List<string>();
            Guid g; HidD_GetHidGuid(out g);
            IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);   // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
            try
            {
                var data = new SP_DEVICE_INTERFACE_DATA(); data.cbSize = Marshal.SizeOf(data);
                for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
                {
                    int req; SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out req, IntPtr.Zero);
                    IntPtr buf = Marshal.AllocHGlobal(req);
                    try
                    {
                        Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                        if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, req, out req, IntPtr.Zero)) continue;
                        string p = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)).ToLowerInvariant();
                        bool all = true;
                        foreach (var f in fragments) if (!p.Contains(f.ToLowerInvariant())) { all = false; break; }
                        if (!all) continue;
                        list.Add(p);
                    }
                    finally { Marshal.FreeHGlobal(buf); }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return list;
        }

        /// <summary>Product string + report lengths of one collection (zero-access open, no report is sent). Null if it vanished.</summary>
        public static HidInfo Describe(string path)
        {
            using (var h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero))   // zero access: query only
            {
                if (h.IsInvalid) return null;
                var name = new byte[256]; HidD_GetProductString(h, name, 256);
                IntPtr pp; if (!HidD_GetPreparsedData(h, out pp)) return null;
                HIDP_CAPS c; HidP_GetCaps(pp, out c); HidD_FreePreparsedData(pp);
                return new HidInfo
                {
                    Path = path, Product = System.Text.Encoding.Unicode.GetString(name).TrimEnd('\0'),
                    UsagePage = c.UsagePage, Usage = c.Usage,
                    InputLen = c.InputReportByteLength, OutputLen = c.OutputReportByteLength, FeatureLen = c.FeatureReportByteLength
                };
            }
        }
    }

    /// <summary>An open HID collection. Not thread-safe: use one instance per thread, or lock around calls.</summary>
    public sealed class HidDevice : IDisposable
    {
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int w, IntPtr o);
        [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int r, IntPtr o);
        [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr o);
        [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle h);
        [DllImport("hid.dll")] static extern bool HidD_SetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll")] static extern bool HidD_GetFeature(SafeFileHandle h, byte[] b, int len);
        [DllImport("hid.dll")] static extern bool HidD_SetOutputReport(SafeFileHandle h, byte[] b, int len);

        readonly SafeFileHandle h;
        public readonly HidInfo Info;

        HidDevice(SafeFileHandle handle, HidInfo info) { h = handle; Info = info; }

        /// <summary>Opens read/write, shared with other apps. Returns null if it cannot be opened.</summary>
        public static HidDevice Open(HidInfo info)
        {
            var handle = Hid.CreateFile(info.Path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
            if (handle.IsInvalid) { handle.Dispose(); return null; }
            return new HidDevice(handle, info);
        }

        /// <summary>Discards queued input reports (call before a request so replies can't shift).</summary>
        public void Flush() { HidD_FlushQueue(h); }

        /// <summary>Writes an output report. data[0] is the report ID; it is padded to OutputLen.</summary>
        public bool Write(byte[] data)
        {
            var buf = Pad(data, Info.OutputLen);
            int w;
            if (WriteFile(h, buf, buf.Length, out w, IntPtr.Zero)) return true;
            return HidD_SetOutputReport(h, buf, buf.Length);   // fallback for interrupt-OUT-less devices
        }

        /// <summary>Reads one input report (data[0] = report ID). Returns null on timeout; a timed-out read is cancelled so it can't steal the next report.</summary>
        public byte[] Read(int timeoutMs)
        {
            var buf = new byte[Info.InputLen];
            var t = Task.Run(() => { int r; return ReadFile(h, buf, buf.Length, out r, IntPtr.Zero) ? r : -1; });
            if (!t.Wait(timeoutMs))
            {
                CancelIoEx(h, IntPtr.Zero);
                try { t.Wait(500); } catch { }
                return null;
            }
            return t.Result > 0 ? buf : null;
        }

        /// <summary>Sends a feature report. data[0] is the report ID; padded to FeatureLen.</summary>
        public bool SetFeature(byte[] data) { var buf = Pad(data, Info.FeatureLen); return HidD_SetFeature(h, buf, buf.Length); }

        /// <summary>Reads a feature report with the given report ID. Returns the full buffer (index 0 = report ID) or null.</summary>
        public byte[] GetFeature(byte reportId)
        {
            var buf = new byte[Info.FeatureLen]; buf[0] = reportId;
            return HidD_GetFeature(h, buf, buf.Length) ? buf : null;
        }

        static byte[] Pad(byte[] data, int len)
        {
            if (len <= 0 || data.Length >= len) return data;
            var buf = new byte[len]; Array.Copy(data, buf, data.Length); return buf;
        }

        public void Dispose() { h.Dispose(); }
    }
}
