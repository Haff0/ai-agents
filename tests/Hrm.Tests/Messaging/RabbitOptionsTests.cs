using Hrm.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;

namespace Hrm.Tests.Messaging;

public class RabbitOptionsTests
{
    private static RabbitOptions From(Dictionary<string, string?> values) =>
        RabbitOptions.From(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

    [Fact]
    public void Mac_dinh_khop_voi_topology_cua_plan()
    {
        var o = From(new());
        Assert.Equal("hrm.events", o.Exchange);
        Assert.Equal("hrm.worker", o.Queue);
        Assert.Equal("work.dlq", o.DeadLetterQueue);
        Assert.Equal(
            new[] { TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(10) },
            o.RetrySchedule
        );
        Assert.Equal(4, o.EffectiveMaxAttempts); // lần đầu + 3 lần thử lại
    }

    [Fact]
    public void Gia_tri_rong_quay_ve_mac_dinh()
    {
        var o = From(
            new()
            {
                ["Rabbit:Host"] = "",
                ["Rabbit:Exchange"] = " ",
                ["Rabbit:Port"] = "0",
            }
        );
        Assert.Equal("rabbitmq", o.Host);
        Assert.Equal("hrm.events", o.Exchange);
        Assert.Equal(5672, o.Port);
    }

    [Fact]
    public void Cau_hinh_ghi_de_gia_tri_mac_dinh()
    {
        var o = From(
            new()
            {
                ["Rabbit:Host"] = "mq.internal",
                ["Rabbit:Queue"] = "q1",
                ["Rabbit:RetryDelays"] = "5s, 2m",
                ["Rabbit:MaxDeliveryAttempts"] = "7",
            }
        );
        Assert.Equal("mq.internal", o.Host);
        Assert.Equal("q1.retry.5s", o.RetryQueueName(o.RetrySchedule[0]));
        Assert.Equal("q1.retry.2m", o.RetryQueueName(o.RetrySchedule[1]));
        Assert.Equal(7, o.EffectiveMaxAttempts);
    }

    [Theory]
    [InlineData("10s", 10)]
    [InlineData("1m", 60)]
    [InlineData("10m", 600)]
    [InlineData("2h", 7200)]
    [InlineData("45", 45)]
    public void ParseDelays_doc_don_vi(string text, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), Assert.Single(RabbitOptions.ParseDelays(text)));

    [Theory]
    [InlineData("abc")]
    [InlineData("0s")]
    [InlineData("-5s")]
    [InlineData("1.5m")]
    public void ParseDelays_tu_choi_gia_tri_sai(string text) =>
        Assert.Throws<FormatException>(() => RabbitOptions.ParseDelays(text));

    [Fact]
    public void DelayForRetry_dung_moc_cuoi_khi_vuot_danh_sach()
    {
        var o = From(new());
        Assert.Equal(TimeSpan.FromSeconds(10), o.DelayForRetry(1));
        Assert.Equal(TimeSpan.FromMinutes(1), o.DelayForRetry(2));
        Assert.Equal(TimeSpan.FromMinutes(10), o.DelayForRetry(3));
        Assert.Equal(TimeSpan.FromMinutes(10), o.DelayForRetry(9));
    }

    [Fact]
    public void Retry_queue_het_han_se_quay_ve_queue_lam_viec()
    {
        var o = From(new());
        var args = RabbitTopology.RetryQueueArguments(o, TimeSpan.FromSeconds(10));
        Assert.Equal(10_000, args["x-message-ttl"]);
        Assert.Equal(string.Empty, args["x-dead-letter-exchange"]); // default exchange
        Assert.Equal("hrm.worker", args["x-dead-letter-routing-key"]);
    }
}
