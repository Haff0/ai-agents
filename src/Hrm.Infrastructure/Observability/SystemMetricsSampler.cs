using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace Hrm.Infrastructure.Observability;

public sealed record DiskSample(string Name, long TotalBytes, long FreeBytes);

/// <summary>
/// Ảnh chụp tài nguyên của MÁY (hoặc container) đang chạy tiến trình: CPU/RAM toàn máy, CPU/RAM của tiến trình, tốc độ mạng
/// (byte/giây, tổng mọi card mạng đang bật, trừ loopback) và dung lượng đĩa. <c>CpuPercent</c> null = nền tảng không hỗ trợ.
/// </summary>
public sealed record SystemSample(
    DateTimeOffset At,
    double? CpuPercent,
    double ProcessCpuPercent,
    long MemUsedBytes,
    long MemTotalBytes,
    long ProcessMemBytes,
    double NetRxBytesPerSec,
    double NetTxBytesPerSec,
    int CpuCount,
    IReadOnlyList<DiskSample> Disks
);

/// <summary>
/// Lấy mẫu tài nguyên không cần thư viện ngoài (Windows: GetSystemTimes; Linux: /proc/stat). Tốc độ tính theo chênh lệch giữa hai
/// lần gọi, nên kết quả được cache <see cref="MinInterval"/> để nhiều người xem cùng lúc không làm méo số liệu.
/// Chỉ trả số đo (không có tên tiến trình, đường dẫn hay tên máy) vì endpoint hiển thị cho phép ẩn danh.
/// </summary>
public sealed class SystemMetricsSampler
{
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(900);

    private readonly object _lock = new();
    private SystemSample? _last;
    private long _prevTicks;
    private (ulong Idle, ulong Total)? _prevCpu;
    private ulong? _prevCgroupUsage;
    private TimeSpan _prevProcCpu;
    private (long Rx, long Tx)? _prevNet;

    public SystemSample Sample()
    {
        lock (_lock)
        {
            var nowTicks = Stopwatch.GetTimestamp();
            if (_last is not null && Stopwatch.GetElapsedTime(_prevTicks, nowTicks) < MinInterval)
                return _last;

            var elapsed = _last is null
                ? 0
                : Stopwatch.GetElapsedTime(_prevTicks, nowTicks).TotalSeconds;

            // Đọc cgroup một lần cho cả lần lấy mẫu; quota CPU (nếu có) là "số lõi" thật của container.
            var cg = OperatingSystem.IsLinux() ? CgroupReader.Read() : null;
            var cpuCapacity = cg?.CpuQuotaCores ?? Environment.ProcessorCount;

            using var proc = Process.GetCurrentProcess();
            var procCpu = proc.TotalProcessorTime;
            var procPct =
                elapsed > 0
                    ? Math.Clamp(
                        (procCpu - _prevProcCpu).TotalSeconds / elapsed / cpuCapacity * 100,
                        0,
                        100
                    )
                    : 0;

            // Trong container có giới hạn CPU, /proc/stat là số của cả máy chủ nên lệch xa mức dùng thật của container:
            // dùng cpu.stat của cgroup chia cho quota. Không có quota thì quay về số toàn máy.
            double? cpu = null;
            if (cg is { CpuQuotaCores: { } cores, CpuUsageMicros: { } usage })
            {
                if (_prevCgroupUsage is { } pu && elapsed > 0 && usage >= pu)
                    cpu = Math.Clamp((usage - pu) / 1e6 / (elapsed * cores) * 100, 0, 100);
                _prevCgroupUsage = usage;
            }
            else if (ReadCpu() is { } c)
            {
                if (_prevCpu is { } p && c.Total > p.Total)
                    cpu = Math.Clamp(
                        (1.0 - (double)(c.Idle - p.Idle) / (c.Total - p.Total)) * 100,
                        0,
                        100
                    );
                _prevCpu = c;
            }

            var (rx, tx) = ReadNetwork();
            double rxRate = 0,
                txRate = 0;
            if (_prevNet is { } pn && elapsed > 0)
            {
                rxRate = Math.Max(0, (rx - pn.Rx) / elapsed);
                txRate = Math.Max(0, (tx - pn.Tx) / elapsed);
            }

            var (total, used) = ReadMemory(cg);

            var sample = new SystemSample(
                DateTimeOffset.UtcNow,
                cpu,
                Math.Round(procPct, 1),
                used,
                total,
                proc.WorkingSet64,
                Math.Round(rxRate),
                Math.Round(txRate),
                Environment.ProcessorCount,
                ReadDisks()
            );

            _prevTicks = nowTicks;
            _prevProcCpu = procCpu;
            _prevNet = (rx, tx);
            _last = sample;
            return sample;
        }
    }

    /// <summary>
    /// RAM: cgroup có giới hạn → (giới hạn, memory.current trừ inactive_file); Linux không giới hạn → /proc/meminfo;
    /// còn lại (Windows) → thông tin GC. <c>MemoryLoadBytes</c> của GC chỉ cập nhật sau mỗi lần GC nên có thể là 0 khi mới chạy.
    /// </summary>
    private static (long Total, long Used) ReadMemory(CgroupSnapshot? cg)
    {
        if (cg is { MemLimitBytes: { } limit, MemUsedBytes: { } cgUsed })
            return (limit, Math.Min(limit, cgUsed));
        if (OperatingSystem.IsLinux() && CgroupReader.ReadHostMemory() is { } host)
            return host;
        var gc = GC.GetGCMemoryInfo();
        return (
            gc.TotalAvailableMemoryBytes,
            Math.Min(gc.TotalAvailableMemoryBytes, gc.MemoryLoadBytes)
        );
    }

    private static (long Rx, long Tx) ReadNetwork()
    {
        long rx = 0,
            tx = 0;
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (
                    nic.OperationalStatus != OperationalStatus.Up
                    || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback
                )
                    continue;
                var s = nic.GetIPv4Statistics();
                rx += s.BytesReceived;
                tx += s.BytesSent;
            }
        }
        catch (Exception) { }
        return (rx, tx);
    }

    private static IReadOnlyList<DiskSample> ReadDisks()
    {
        var list = new List<DiskSample>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (list.Count >= 6)
                    break;
                if (!d.IsReady || d.DriveType != DriveType.Fixed || d.TotalSize <= 0)
                    continue;
                list.Add(
                    new DiskSample(
                        d.Name.TrimEnd('\\', '/') is { Length: > 0 } n ? n : "/",
                        d.TotalSize,
                        d.AvailableFreeSpace
                    )
                );
            }
        }
        catch (Exception) { }
        return list;
    }

    private static (ulong Idle, ulong Total)? ReadCpu()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return GetSystemTimes(out var idle, out var kernel, out var user)
                    ? (idle, kernel + user) // kernel đã gồm thời gian idle
                    : null;
            }

            if (OperatingSystem.IsLinux())
            {
                using var reader = new StreamReader("/proc/stat");
                var parts = reader.ReadLine()?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts is not { Length: > 5 } || parts[0] != "cpu")
                    return null;
                var v = parts.Skip(1).Take(8).Select(ulong.Parse).ToArray();
                var idle = v[3] + v[4]; // idle + iowait
                return (idle, (ulong)v.Sum(x => (decimal)x));
            }
        }
        catch (Exception) { }
        return null;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
}
