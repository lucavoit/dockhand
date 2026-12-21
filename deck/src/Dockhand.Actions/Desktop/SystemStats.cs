using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Dockhand.Actions.Desktop;

/// <summary>
/// PC resource readings from what Windows already provides: kernel times (CPU), memory status,
/// drive sizes, network byte counters and performance counters (GPU, ACPI temperature). No
/// driver, no admin rights, no extra package. One shared sampler, read at most once a second.
/// </summary>
public static class SystemStats
{
    private static readonly object Gate = new();
    private static readonly TimeSpan MinAge = TimeSpan.FromMilliseconds(900);
    private static long _sampledAt = long.MinValue / 2;
    private static Snapshot _last = new(null, null, null, null, null, null, null);

    // CPU: previous kernel times.
    private static ulong _idle, _total;

    // Network: previous totals.
    private static long _rx = -1, _tx = -1, _netAt;

    private static Pdh? _pdh;

    /// <param name="Cpu">CPU load 0–100.</param>
    /// <param name="Ram">Memory in use 0–100.</param>
    /// <param name="RamUsedGb">Memory in use, GB.</param>
    /// <param name="Gpu">Busiest GPU's 3D engine load 0–100.</param>
    /// <param name="TemperatureC">Hottest ACPI thermal zone, °C (the board's sensor, often not the CPU core).</param>
    /// <param name="DownBytesPerSecond">Network received, all adapters.</param>
    /// <param name="UpBytesPerSecond">Network sent, all adapters.</param>
    public sealed record Snapshot(double? Cpu, double? Ram, double? RamUsedGb, double? Gpu, double? TemperatureC,
        double? DownBytesPerSecond, double? UpBytesPerSecond);

    public static Snapshot Read()
    {
        lock (Gate)
        {
            var now = Environment.TickCount64;
            if (now - _sampledAt < MinAge.TotalMilliseconds)
                return _last;
            _sampledAt = now;
            var (ram, ramGb) = Memory();
            var (down, up) = Network(now);
            var (gpu, temp) = Counters();
            return _last = new Snapshot(Cpu(), ram, ramGb, gpu, temp, down, up);
        }
    }

    /// <summary>Percentage of the drive in use, e.g. "C:".</summary>
    public static double? DiskUsed(string drive)
    {
        try
        {
            var info = new DriveInfo(drive);
            return info.IsReady && info.TotalSize > 0 ? 100.0 * (info.TotalSize - info.TotalFreeSpace) / info.TotalSize : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static double? DiskFreeGb(string drive)
    {
        try
        {
            var info = new DriveInfo(drive);
            return info.IsReady ? info.TotalFreeSpace / 1e9 : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? Cpu()
    {
        if (!OperatingSystem.IsWindows() || !GetSystemTimes(out var idle, out var kernel, out var user))
            return null;
        var total = kernel + user; // kernel time includes idle time
        var (dIdle, dTotal) = (idle - _idle, total - _total);
        var first = _total == 0;
        (_idle, _total) = (idle, total);
        return first || dTotal == 0 ? null : Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
    }

    private static (double?, double?) Memory()
    {
        if (!OperatingSystem.IsWindows())
            return LinuxMemory();
        var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref status))
            return (null, null);
        return (status.MemoryLoad, (status.TotalPhys - status.AvailPhys) / 1e9);
    }

    private static (double?, double?) LinuxMemory()
    {
        try
        {
            var kb = File.ReadLines("/proc/meminfo")
                .Select(l => l.Split(':', 2))
                .Where(p => p.Length == 2)
                .ToDictionary(p => p[0], p => double.Parse(p[1].Trim().Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture));
            var used = kb["MemTotal"] - kb["MemAvailable"];
            return (100 * used / kb["MemTotal"], used * 1024 / 1e9);
        }
        catch (Exception ex) when (ex is IOException or KeyNotFoundException or FormatException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    private static (double?, double?) Network(long now)
    {
        long rx = 0, tx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;
                var stats = nic.GetIPStatistics();
                rx += stats.BytesReceived;
                tx += stats.BytesSent;
            }
        }
        catch (NetworkInformationException)
        {
            return (null, null);
        }
        var seconds = (now - _netAt) / 1000.0;
        (double?, double?) result = _rx < 0 || seconds <= 0 ? (null, null)
            : (Math.Max(0, rx - _rx) / seconds, Math.Max(0, tx - _tx) / seconds);
        (_rx, _tx, _netAt) = (rx, tx, now);
        return result;
    }

    private static (double?, double?) Counters()
    {
        if (!OperatingSystem.IsWindows())
            return (null, null);
        _pdh ??= Pdh.TryOpen();
        if (_pdh is null)
            return (null, null);
        _pdh.Collect();
        // GPU: sum the 3D engine load per adapter ("luid_..._phys_N"), then take the busiest.
        var gpu = _pdh.Values(_pdh.Gpu)
            .GroupBy(v => AdapterOf(v.Name))
            .Select(g => g.Sum(v => v.Value))
            .DefaultIfEmpty(double.NaN)
            .Max();
        var kelvin = _pdh.Values(_pdh.Thermal).Select(v => v.Value).Where(k => k > 200).DefaultIfEmpty(double.NaN).Max();
        return (double.IsNaN(gpu) ? null : Math.Clamp(gpu, 0, 100), double.IsNaN(kelvin) ? null : kelvin - 273.15);
    }

    private static string AdapterOf(string instance)
    {
        var i = instance.IndexOf("_phys_", StringComparison.Ordinal);
        return i < 0 ? instance : instance[..(i + 7)];
    }

    /// <summary>Formats bytes per second as "1.2 MB/s".</summary>
    public static string Rate(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1e9 => $"{bytesPerSecond / 1e9:0.0} GB/s",
        >= 1e6 => $"{bytesPerSecond / 1e6:0.0} MB/s",
        >= 1e3 => $"{bytesPerSecond / 1e3:0} KB/s",
        _ => $"{bytesPerSecond:0} B/s",
    };

    // ---- Windows performance counters (pdh.dll) ----

    private sealed class Pdh
    {
        private const uint FormatDouble = 0x200, MoreData = 0x800007D2;
        private readonly IntPtr _query;

        private Pdh(IntPtr query, IntPtr gpu, IntPtr thermal)
        {
            _query = query;
            Gpu = gpu;
            Thermal = thermal;
        }

        public IntPtr Gpu { get; }
        public IntPtr Thermal { get; }

        public static Pdh? TryOpen()
        {
            try
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0)
                    return null;
                PdhAddEnglishCounterW(query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out var gpu);
                PdhAddEnglishCounterW(query, @"\Thermal Zone Information(*)\Temperature", IntPtr.Zero, out var thermal);
                PdhCollectQueryData(query); // rate counters need a first sample
                return new Pdh(query, gpu, thermal);
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                return null;
            }
        }

        public void Collect() => PdhCollectQueryData(_query);

        public List<(string Name, double Value)> Values(IntPtr counter)
        {
            var result = new List<(string, double)>();
            if (counter == IntPtr.Zero)
                return result;
            uint size = 0;
            if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out _, IntPtr.Zero) != MoreData || size == 0)
                return result;
            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArrayW(counter, FormatDouble, ref size, out var count, buffer) != 0)
                    return result;
                // PDH_FMT_COUNTERVALUE_ITEM_W: name pointer, then { CStatus, padding, double }.
                var stride = IntPtr.Size + 16;
                for (var i = 0; i < count; i++)
                {
                    var item = buffer + i * stride;
                    var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item)) ?? "";
                    var status = (uint)Marshal.ReadInt32(item + IntPtr.Size);
                    if (status is 0 or 1) // PDH_CSTATUS_VALID_DATA / NEW_DATA
                        result.Add((name, BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item + IntPtr.Size + 8))));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
            return result;
        }
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr buffer);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}
