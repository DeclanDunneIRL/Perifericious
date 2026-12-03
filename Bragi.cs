using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// Minimal Corsair "Bragi" HID transport for Windows (no dependencies, ~150 lines).
// Frame (64 bytes, Windows HID report 0x02):  [02][addr][cmd][prop][00][value LE ...]
// Reply (report 0x01):                        [01][dev][cmd][status][value LE ...]
//   cmd 0x01 = SET, 0x02 = GET.  status 0x00 = ok, 0x05 = unsupported.
//   addr 0x08 = the device on the USB cable (or the receiver), 0x09 = headset via receiver.
// Protocol references: Sapd/HeadsetControl lib/devices/corsair_void_v2w.hpp,
//   jurkovic-nikola/OpenLinkHub src/devices/voidV2W, ckb-next src/daemon/bragi_proto.h
public sealed class Bragi : IDisposable
{
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("setupapi.dll")] static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hwnd, int flags);
    [DllImport("setupapi.dll")] static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)] static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr detail, int size, out int req, IntPtr info);
    [DllImport("setupapi.dll")] static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int w, IntPtr o);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool ReadFile(SafeFileHandle h, byte[] b, int n, out int r, IntPtr o);
    [DllImport("hid.dll")] static extern bool HidD_FlushQueue(SafeFileHandle h);
    [DllImport("kernel32.dll")] static extern bool CancelIoEx(SafeFileHandle h, IntPtr o);
    [StructLayout(LayoutKind.Sequential)] struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid g; public int flags; public IntPtr r; }

    public const byte GET = 0x02, SET = 0x01;
    readonly SafeFileHandle h;
    public readonly byte Addr;
    public readonly string Route;

    Bragi(SafeFileHandle handle, byte addr, string route) { h = handle; Addr = addr; Route = route; }

    // Lists HID interface paths whose path contains every given fragment (case-insensitive).
    public static List<string> FindPaths(params string[] fragments)
    {
        var list = new List<string>();
        Guid g; HidD_GetHidGuid(out g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        var data = new SP_DEVICE_INTERFACE_DATA(); data.cbSize = Marshal.SizeOf(data);
        for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
        {
            int req; SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out req, IntPtr.Zero);
            IntPtr buf = Marshal.AllocHGlobal(req);
            Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
            if (SetupDiGetDeviceInterfaceDetail(set, ref data, buf, req, out req, IntPtr.Zero))
            {
                string p = Marshal.PtrToStringUni(new IntPtr(buf.ToInt64() + 4)).ToLowerInvariant();
                bool all = true;
                foreach (var f in fragments) if (!p.Contains(f.ToLowerInvariant())) { all = false; break; }
                if (all) list.Add(p);
            }
            Marshal.FreeHGlobal(buf);
        }
        SetupDiDestroyDeviceInfoList(set);
        return list;
    }

    // Opens the first available route: e.g. ("pid_2a08&mi_04&col01", 0x09) then ("pid_2a09&mi_01&col01", 0x08).
    public static Bragi Open(string vid, string[] interfaces, byte[] addrs, string[] names)
    {
        for (int i = 0; i < interfaces.Length; i++)
        {
            foreach (var p in FindPaths(vid, interfaces[i]))
            {
                var handle = CreateFile(p, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (handle.IsInvalid) continue;
                var dev = new Bragi(handle, addrs[i], names[i]);
                int[] probe = dev.Get(0x12);           // product ID: harmless liveness check
                if (probe != null && probe[0] == 0) return dev;
                dev.Dispose();
            }
        }
        return null;
    }

    // Returns {status, value} or null on timeout. 'addr' defaults to the route's device address.
    public int[] Get(byte prop, int addr = -1) { return Send(GET, prop, null, addr); }

    public int[] Set(byte prop, byte[] value, int addr = -1) { return Send(SET, prop, value, addr); }

    // Raw command for endpoint/handle operations: frame is [02][addr][cmd][args...].
    // Used for lighting: open = 0x0D [handle][resource], write = 0x06 [handle][len u32][data...].
    public int[] Raw(byte cmd, byte[] args, int addr = -1)
    {
        var body = new byte[args.Length + 1];
        body[0] = cmd; Array.Copy(args, 0, body, 1, args.Length);
        return Exchange(body, cmd, addr);
    }

    public static byte[] U16(int v) { return new[] { (byte)(v & 0xFF), (byte)((v >> 8) & 0xFF) }; }
    public static byte[] U32(long v) { return new[] { (byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24) }; }

    int[] Send(byte cmd, byte prop, byte[] value, int addr)
    {
        // GET/SET body: [cmd][prop][00][value...]
        var body = new byte[3 + (value == null ? 0 : value.Length)];
        body[0] = cmd; body[1] = prop;
        if (value != null) Array.Copy(value, 0, body, 3, value.Length);
        return Exchange(body, cmd, addr);
    }

    int[] Exchange(byte[] body, byte cmd, int addr)
    {
        if (body.Length > 62) throw new ArgumentException("Bragi frame too long");
        var req = new byte[64];
        byte target = addr < 0 ? Addr : (byte)addr;
        req[0] = 0x02; req[1] = target;
        Array.Copy(body, 0, req, 2, body.Length);
        HidD_FlushQueue(h);                                     // drop stale replies so answers can't shift
        int w;
        if (!WriteFile(h, req, 64, out w, IntPtr.Zero)) return null;
        for (int tries = 0; tries < 6; tries++)                 // skip unrelated traffic (e.g. iCUE, events)
        {
            var buf = new byte[64];
            var t = Task.Run(() => { int r; ReadFile(h, buf, 64, out r, IntPtr.Zero); return r; });
            if (!t.Wait(1500))
            {
                CancelIoEx(h, IntPtr.Zero);                     // a pending read would steal the next reply
                try { t.Wait(500); } catch { }
                return null;
            }
            // reply byte 1 is the device index: 0 for addr 0x08, 1 for addr 0x09
            if (buf[0] == 0x01 && buf[2] == cmd && buf[1] == (byte)(target - 8))
                return new[] { (int)buf[3], buf[4] | (buf[5] << 8) | (buf[6] << 16) | (buf[7] << 24), buf[4], buf[5], buf[6], buf[7] };
        }
        return null;
    }

    public void Dispose() { h.Dispose(); }
}
