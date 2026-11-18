using System.Text;
using Hrm.Worker;

namespace Hrm.Tests.Messaging;

public class MessageCounterSafetyTests
{
    [Theory]
    [InlineData("-12", 0)]
    [InlineData("0", 0)]
    [InlineData("2", 2)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("2147483648", int.MaxValue)]
    [InlineData("99999999999999999999999999999999999999", int.MaxValue)]
    [InlineData("not-a-number", 0)]
    public void Retry_header_chuoi_duoc_chuan_hoa_va_gioi_han(string raw, int expected)
    {
        var headers = new Dictionary<string, object?>
        {
            [RetryPolicy.RetryHeader] = Encoding.UTF8.GetBytes(raw),
        };
        Assert.Equal(expected, RetryPolicy.AttemptOf(headers));
        Assert.Equal(
            expected,
            DeferPolicy.CountOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = raw })
        );
    }

    [Fact]
    public void So_nguyen_am_va_long_qua_lon_khong_lam_tran_counter()
    {
        Assert.Equal(
            0,
            RetryPolicy.AttemptOf(
                new Dictionary<string, object?> { [RetryPolicy.RetryHeader] = long.MinValue }
            )
        );
        Assert.Equal(
            int.MaxValue,
            RetryPolicy.AttemptOf(
                new Dictionary<string, object?> { [RetryPolicy.RetryHeader] = long.MaxValue }
            )
        );
        Assert.Equal(
            int.MaxValue,
            DeferPolicy.CountOf(
                new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = ulong.MaxValue }
            )
        );
        Assert.Equal(
            0,
            DeferPolicy.CountOf(new Dictionary<string, object?> { [DeferPolicy.DeferHeader] = -10 })
        );
    }

    [Theory]
    [InlineData(0, 4, true)]
    [InlineData(2, 4, true)]
    [InlineData(3, 4, false)]
    [InlineData(int.MaxValue, 4, false)]
    [InlineData(-1, 4, false)]
    [InlineData(0, 1, false)]
    [InlineData(0, int.MaxValue, true)]
    [InlineData(int.MaxValue, int.MaxValue, false)]
    public void Retry_khong_bi_tran_so_khi_kiem_tra_gioi_han(int attempt, int max, bool expected) =>
        Assert.Equal(expected, RetryPolicy.ShouldRetry(attempt, max));

    [Fact]
    public void Defer_delay_luon_bi_gioi_han_o_moc_cau_hinh_cho_counter_lon()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), DeferPolicy.DelayFor(int.MaxValue));
    }
}
