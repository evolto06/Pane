using System.Runtime.InteropServices;

namespace SearchWin.Tabs;

/// <summary>
/// Whether the machine as a whole is short of memory (GlobalMemoryStatusEx).
/// </summary>
public static class MemoryPressure
{
    /// <summary>Memory load at or above this percentage counts as short.</summary>
    public const uint LowAtLoadPercent = 90;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public static bool SystemIsLow()
    {
        try
        {
            var status = new MemoryStatusEx { dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref status) && status.dwMemoryLoad >= LowAtLoadPercent;
        }
        catch
        {
            return false;
        }
    }
}
