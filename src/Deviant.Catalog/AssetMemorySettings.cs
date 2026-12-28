using System.Runtime.InteropServices;

namespace Deviant.Catalog;

public readonly record struct SystemRamSnapshot(long TotalBytes, long AvailableBytes)
{
    public static SystemRamSnapshot Capture()
    {
        if (!OperatingSystem.IsWindows()) return default;
        var state = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref state) && state.TotalPhysical <= long.MaxValue && state.AvailablePhysical <= long.MaxValue
            ? new((long)state.TotalPhysical, (long)state.AvailablePhysical) : default;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhysical, AvailablePhysical, TotalPageFile, AvailablePageFile, TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus state);
}

public static class AssetMemorySettings
{
    public const int MinimumMiB = 512, MaximumMiB = 2048;
    private const long MiB = 1048576;
    public static int Resolve(int? savedMiB, SystemRamSnapshot ram) => savedMiB is null ? Estimate(ram)
        : savedMiB is >= MinimumMiB and <= MaximumMiB ? savedMiB.Value : MinimumMiB;

    public static int Estimate(SystemRamSnapshot ram)
    {
        if (!Valid(ram)) return MinimumMiB;
        long ceiling = Math.Min(ram.TotalBytes / 8, ram.AvailableBytes / 4) / MiB;
        return (int)Math.Clamp(ceiling / 256 * 256, MinimumMiB, MaximumMiB);
    }

    // A failed admission is a requirement, not evidence that more system RAM is available.
    public static int? SuggestIncrease(int currentMiB, long used, long requested, SystemRamSnapshot ram)
    {
        if (!Valid(ram) || currentMiB is < MinimumMiB or >= MaximumMiB || used < 0 || requested <= 0 ||
            used > (long)MaximumMiB * MiB || requested > (long)MaximumMiB * MiB - used ||
            used + requested <= currentMiB * MiB) return null;
        long needed = (used + requested + MiB - 1) / MiB;
        long suggested = Math.Max((currentMiB / 256L + 1) * 256L, (needed + 255) / 256 * 256);
        long available = Math.Min(ram.TotalBytes / 4, ram.AvailableBytes / 2) / MiB;
        return suggested <= Math.Min(MaximumMiB, available) ? (int)suggested : null;
    }
    private static bool Valid(SystemRamSnapshot ram) => ram.TotalBytes > 0 && ram.AvailableBytes > 0 && ram.AvailableBytes <= ram.TotalBytes;
}
