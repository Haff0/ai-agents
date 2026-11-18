using Hrm.Infrastructure.Observability;

namespace Hrm.Tests.Observability;

/// <summary>Plan 049, Phase 3: đọc giới hạn cgroup v2 để số trong container khớp <c>docker stats</c>. Chạy được trên mọi hệ điều hành.</summary>
public sealed class CgroupReaderTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cgroup-test-" + Guid.NewGuid().ToString("N")
    );

    public CgroupReaderTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Put(string file, string text) =>
        File.WriteAllText(Path.Combine(_root, file), text);

    [Theory]
    [InlineData("150000 100000\n", 1.5)]
    [InlineData("100000 100000", 1.0)]
    [InlineData("50000 100000", 0.5)]
    public void ParseCpuMax_Quota_ReturnsCores(string text, double expected) =>
        Assert.Equal(expected, CgroupReader.ParseCpuMax(text));

    [Theory]
    [InlineData("max 100000\n")]
    [InlineData("")]
    [InlineData("abc def")]
    [InlineData("0 100000")]
    [InlineData("100000 0")]
    [InlineData("100000")]
    public void ParseCpuMax_NoLimitOrBadText_ReturnsNull(string text) =>
        Assert.Null(CgroupReader.ParseCpuMax(text));

    [Fact]
    public void ParseMemoryMax_HandlesNumberMaxAndGarbage()
    {
        Assert.Equal(268435456L, CgroupReader.ParseMemoryMax("268435456\n"));
        Assert.Null(CgroupReader.ParseMemoryMax("max\n"));
        Assert.Null(CgroupReader.ParseMemoryMax("0"));
        Assert.Null(CgroupReader.ParseMemoryMax("x"));
    }

    [Fact]
    public void ParseStatFiles_PickTheRightLine()
    {
        Assert.Equal(
            49212UL,
            CgroupReader.ParseUsageUsec("usage_usec 49212\nuser_usec 100\nsystem_usec 5\n")
        );
        Assert.Null(CgroupReader.ParseUsageUsec("user_usec 100\n"));
        Assert.Equal(
            4096L,
            CgroupReader.ParseInactiveFile(
                "anon 1\ninactive_anon 9\ninactive_file 4096\nfile 8192\n"
            )
        );
        Assert.Null(CgroupReader.ParseInactiveFile("anon 1\n"));
    }

    [Fact]
    public void ParseMeminfo_UsedIsTotalMinusAvailable()
    {
        var text =
            "MemTotal:       16310856 kB\nMemFree:        13637904 kB\nMemAvailable:   15000000 kB\n";

        var (total, used) = CgroupReader.ParseMeminfo(text)!.Value;

        Assert.Equal(16310856L * 1024, total);
        Assert.Equal((16310856L - 15000000L) * 1024, used);
    }

    [Theory]
    [InlineData("")]
    [InlineData("MemTotal: 100 kB\n")]
    [InlineData("MemAvailable: 100 kB\n")]
    public void ParseMeminfo_MissingFields_ReturnsNull(string text) =>
        Assert.Null(CgroupReader.ParseMeminfo(text));

    [Fact]
    public void Read_NoCgroupFiles_ReturnsNull() => Assert.Null(CgroupReader.Read(_root));

    [Fact]
    public void Read_LimitedContainer_ReportsQuotaLimitAndWorkingSet()
    {
        Put("cpu.max", "150000 100000\n");
        Put("cpu.stat", "usage_usec 777\n");
        Put("memory.max", "268435456\n");
        Put("memory.current", "100000000\n");
        Put("memory.stat", "inactive_file 40000000\n");

        var snap = CgroupReader.Read(_root)!;

        Assert.Equal(1.5, snap.CpuQuotaCores);
        Assert.Equal(777UL, snap.CpuUsageMicros);
        Assert.Equal(268435456L, snap.MemLimitBytes);
        Assert.Equal(60000000L, snap.MemUsedBytes); // như docker stats: current trừ inactive_file
    }

    [Fact]
    public void Read_UnlimitedContainer_HasNoQuotaAndNoMemoryLimit()
    {
        Put("cpu.max", "max 100000\n");
        Put("cpu.stat", "usage_usec 5\n");
        Put("memory.max", "max\n");
        Put("memory.current", "123\n");

        var snap = CgroupReader.Read(_root)!;

        Assert.Null(snap.CpuQuotaCores);
        Assert.Null(snap.MemLimitBytes);
        Assert.Null(snap.MemUsedBytes);
    }

    [Fact]
    public void Read_InactiveFileLargerThanCurrent_ClampsToZero()
    {
        Put("memory.max", "1000\n");
        Put("memory.current", "10\n");
        Put("memory.stat", "inactive_file 50\n");

        Assert.Equal(0L, CgroupReader.Read(_root)!.MemUsedBytes);
    }
}
