using Hrm.Infrastructure.Observability;

namespace Hrm.Tests.Observability;

/// <summary>Plan 049, Phase 2: <see cref="SystemMetricsSampler"/> trả số đo hợp lệ và cache theo <c>MinInterval</c>.</summary>
public sealed class SystemMetricsSamplerTests
{
    [Fact]
    public void Sample_ReturnsValuesInValidRanges()
    {
        var s = new SystemMetricsSampler().Sample();

        Assert.True(s.CpuCount > 0);
        Assert.True(s.MemTotalBytes > 0);
        Assert.InRange(s.MemUsedBytes, 0, s.MemTotalBytes);
        Assert.True(s.ProcessMemBytes > 0);
        Assert.InRange(s.ProcessCpuPercent, 0, 100);
        Assert.True(s.NetRxBytesPerSec >= 0);
        Assert.True(s.NetTxBytesPerSec >= 0);
        Assert.NotNull(s.Disks);
        Assert.All(
            s.Disks,
            d =>
            {
                Assert.True(d.TotalBytes >= 0);
                Assert.InRange(d.FreeBytes, 0, d.TotalBytes);
            }
        );
    }

    [Fact]
    public void Sample_FirstCall_MachineCpuIsNullOrInRange()
    {
        // Lần đầu chưa có mẫu trước để tính chênh lệch nên CpuPercent là null; null cũng là giá trị cho nền tảng không hỗ trợ.
        var cpu = new SystemMetricsSampler().Sample().CpuPercent;

        if (cpu is { } v)
            Assert.InRange(v, 0, 100);
    }

    [Fact]
    public void Sample_TwoCallsWithinMinInterval_ReturnTheSameCachedSample()
    {
        var sampler = new SystemMetricsSampler();

        var first = sampler.Sample();
        var second = sampler.Sample();

        Assert.Same(first, second);
    }

    [Fact]
    public async Task Sample_AfterMinInterval_TakesFreshSample()
    {
        var sampler = new SystemMetricsSampler();
        var first = sampler.Sample();

        await Task.Delay(1100);
        var second = sampler.Sample();

        Assert.NotSame(first, second);
        Assert.True(second.At > first.At);
        if (second.CpuPercent is { } v)
            Assert.InRange(v, 0, 100);
    }

    [Fact]
    public async Task Sample_ConcurrentCallers_AllGetTheSameValidSample()
    {
        var sampler = new SystemMetricsSampler();

        var samples = await Task.WhenAll(
            Enumerable.Range(0, 16).Select(_ => Task.Run(sampler.Sample))
        );

        Assert.All(samples, s => Assert.True(s.MemTotalBytes > 0));
        Assert.Single(samples.Distinct());
    }
}
