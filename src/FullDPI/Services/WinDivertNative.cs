using System.ComponentModel;
using System.Runtime.InteropServices;

namespace FullDPI.Services;

internal static unsafe class WinDivertNative
{
    // 2.2 x64 ABI: bitfields at offset 8, 64-byte union at offset 16.
    [StructLayout(LayoutKind.Explicit, Size = 80)]
    internal struct Address
    {
        [FieldOffset(0)] public long Timestamp;
        [FieldOffset(8)] public uint Flags;
        [FieldOffset(12)] public uint Reserved;
        [FieldOffset(16)] public uint IfIdx;
        [FieldOffset(20)] public uint SubIfIdx;
    }

    static WinDivertNative()
    {
        // Absolute trusted application directory; never resolve a DLL from CWD or PATH.
        var path = Path.Combine(AppContext.BaseDirectory, "engine", "WinDivert.dll");
        NativeLibrary.SetDllImportResolver(typeof(WinDivertNative).Assembly, (name, _, _) =>
            name == "FullDPI.WinDivert" ? NativeLibrary.Load(path) : IntPtr.Zero);
    }

    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertOpen", CharSet = CharSet.Ansi, SetLastError = true)]
    internal static extern IntPtr Open(string filter, int layer, short priority, ulong flags);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertHelperEvalFilter", CharSet = CharSet.Ansi, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool EvalFilter(string filter, byte* packet, uint length, ref Address address);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertSetParam", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool SetParam(IntPtr handle, int parameter, ulong value);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertRecv", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Recv(IntPtr handle, byte* packet, uint capacity, out uint length, out Address address);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertSend", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Send(IntPtr handle, byte* packet, uint length, out uint sent, ref Address address);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertHelperCalcChecksums", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Checksums(byte* packet, uint length, ref Address address, ulong flags);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertShutdown", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Shutdown(IntPtr handle, int how);
    [DllImport("FullDPI.WinDivert", EntryPoint = "WinDivertClose", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] internal static extern bool Close(IntPtr handle);
    internal static Win32Exception Error(string operation) => new(Marshal.GetLastWin32Error(), operation);
}
