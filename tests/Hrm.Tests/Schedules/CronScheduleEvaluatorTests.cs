using Hrm.Application.Abstractions.Schedules;
using Hrm.Infrastructure.Schedules;

namespace Hrm.Tests.Schedules;

public sealed class CronScheduleEvaluatorTests
{
    [Theory]
    [InlineData("0 9 * * 1", "Asia/Bangkok", "2026-10-18T12:00:00Z", "2026-10-19T02:00:00Z")]
    [InlineData("0 0 * * *", "UTC", "2026-12-31T23:59:59Z", "2027-01-01T00:00:00Z")]
    [InlineData("30 2 * * *", "Europe/Berlin", "2026-03-28T23:00:00Z", "2026-03-29T01:00:00Z")]
    [InlineData("30 2 * * *", "Europe/Berlin", "2026-10-24T23:00:00Z", "2026-10-25T00:30:00Z")]
    [InlineData("30 2 * * *", "Europe/Berlin", "2026-10-25T00:30:00Z", "2026-10-26T01:30:00Z")]
    public void ComputesUtcAcrossTimezoneYearAndDst(
        string cron,
        string zone,
        string after,
        string expected
    ) =>
        Assert.Equal(
            DateTime.Parse(expected, null, System.Globalization.DateTimeStyles.AdjustToUniversal),
            new CronScheduleEvaluator().NextUtc(
                cron,
                zone,
                DateTime.Parse(after, null, System.Globalization.DateTimeStyles.AdjustToUniversal)
            )
        );

    [Theory]
    [InlineData("bad", "UTC")]
    [InlineData("* * * * * *", "UTC")]
    [InlineData("61 * * * *", "UTC")]
    [InlineData("* * * * *", "Missing/Zone")]
    [InlineData("0 0 30 2 *", "UTC")]
    public void InvalidExpressionZoneOrNoFutureOccurrenceFails(string cron, string zone) =>
        Assert.Equal(
            400,
            Assert
                .Throws<ScheduleException>(() =>
                    new CronScheduleEvaluator().NextUtc(cron, zone, DateTime.UtcNow)
                )
                .StatusCode
        );
}
