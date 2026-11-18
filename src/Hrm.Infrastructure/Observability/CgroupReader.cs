using System.Globalization;

namespace Hrm.Infrastructure.Observability;

/// <summary>Giới hạn và mức dùng của cgroup v2 hiện tại. Mỗi trường null = không có giới hạn hoặc không đọc được.</summary>
public sealed record CgroupSnapshot(
    double? CpuQuotaCores,
    ulong? CpuUsageMicros,
    long? MemLimitBytes,
    long? MemUsedBytes
);

/// <summary>
/// Đọc cgroup v2 (<c>/sys/fs/cgroup</c>) để số CPU/RAM trong container khớp giới hạn của container thay vì của máy chủ
/// (<c>/proc/stat</c> và <c>/proc/meminfo</c> trong container vẫn là số của cả máy). Phần phân tích chuỗi là hàm tĩnh thuần để test
/// không cần Linux. Không hỗ trợ cgroup v1: trả null, sampler quay về số toàn máy.
/// </summary>
public static class CgroupReader
{
    public const string DefaultRoot = "/sys/fs/cgroup";

    public static CgroupSnapshot? Read(string root = DefaultRoot)
    {
        try
        {
            var cpuMax = ReadText(root, "cpu.max");
            var memMax = ReadText(root, "memory.max");
            if (cpuMax is null && memMax is null)
                return null; // không phải cgroup v2

            long? limit = memMax is null ? null : ParseMemoryMax(memMax);
            long? used = null;
            if (limit is not null && ReadText(root, "memory.current") is { } cur)
            {
                // Giống `docker stats`: trừ page cache có thể thu hồi (inactive_file).
                var inactive = ParseInactiveFile(ReadText(root, "memory.stat") ?? "") ?? 0;
                if (long.TryParse(cur.Trim(), CultureInfo.InvariantCulture, out var c))
                    used = Math.Max(0, c - inactive);
            }

            return new CgroupSnapshot(
                cpuMax is null ? null : ParseCpuMax(cpuMax),
                ParseUsageUsec(ReadText(root, "cpu.stat") ?? ""),
                limit,
                used
            );
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>RAM của máy chủ (hoặc VM chứa container) từ <c>/proc/meminfo</c>: tổng và đang dùng (tổng trừ MemAvailable).</summary>
    public static (long Total, long Used)? ReadHostMemory(string path = "/proc/meminfo")
    {
        try
        {
            return File.Exists(path) ? ParseMeminfo(File.ReadAllText(path)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary><c>"150000 100000"</c> → 1,5 lõi. <c>"max 100000"</c> (không giới hạn) hoặc chuỗi sai → null.</summary>
    public static double? ParseCpuMax(string text)
    {
        var parts = text.Split(
            [' ', '\n', '\t'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
        );
        if (
            parts.Length < 2
            || !long.TryParse(parts[0], CultureInfo.InvariantCulture, out var quota)
            || !long.TryParse(parts[1], CultureInfo.InvariantCulture, out var period)
            || quota <= 0
            || period <= 0
        )
            return null;
        return (double)quota / period;
    }

    /// <summary><c>"268435456"</c> → byte. <c>"max"</c> hoặc chuỗi sai → null.</summary>
    public static long? ParseMemoryMax(string text) =>
        long.TryParse(text.Trim(), CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    /// <summary>Dòng <c>usage_usec N</c> của <c>cpu.stat</c>.</summary>
    public static ulong? ParseUsageUsec(string cpuStat) => FindUlong(cpuStat, "usage_usec");

    /// <summary>Dòng <c>inactive_file N</c> của <c>memory.stat</c>.</summary>
    public static long? ParseInactiveFile(string memoryStat) =>
        FindUlong(memoryStat, "inactive_file") is { } v && v <= long.MaxValue ? (long)v : null;

    /// <summary>Đọc <c>MemTotal</c> và <c>MemAvailable</c> (kB) của <c>/proc/meminfo</c>, trả (tổng, đã dùng) tính bằng byte.</summary>
    public static (long Total, long Used)? ParseMeminfo(string text)
    {
        var total = MeminfoKb(text, "MemTotal:");
        var available = MeminfoKb(text, "MemAvailable:");
        if (total is not > 0 || available is null)
            return null;
        var t = total.Value * 1024;
        return (t, Math.Clamp(t - available.Value * 1024, 0, t));
    }

    private static long? MeminfoKb(string text, string key)
    {
        foreach (var line in text.Split('\n'))
        {
            if (!line.StartsWith(key, StringComparison.Ordinal))
                continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (
                parts.Length >= 2
                && long.TryParse(parts[1], CultureInfo.InvariantCulture, out var v)
            )
                return v;
        }
        return null;
    }

    private static ulong? FindUlong(string text, string key)
    {
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (
                parts.Length >= 2
                && parts[0] == key
                && ulong.TryParse(parts[1], CultureInfo.InvariantCulture, out var v)
            )
                return v;
        }
        return null;
    }

    private static string? ReadText(string root, string file)
    {
        var path = Path.Combine(root, file);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }
}
