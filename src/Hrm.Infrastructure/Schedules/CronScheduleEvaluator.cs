using Cronos;
using Hrm.Application.Abstractions.Schedules;

namespace Hrm.Infrastructure.Schedules;

public sealed class CronScheduleEvaluator : IScheduleEvaluator
{
    public DateTime NextUtc(string expression, string timeZone, DateTime afterUtc)
    {
        if (
            string.IsNullOrWhiteSpace(expression)
            || expression.Length > 128
            || string.IsNullOrWhiteSpace(timeZone)
            || timeZone.Length > 128
            || afterUtc.Kind != DateTimeKind.Utc
        )
            throw new ScheduleException(400, "Cron, time zone and a UTC timestamp are required.");
        try
        {
            var cron = CronExpression.Parse(expression, CronFormat.Standard);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
            return cron.GetNextOccurrence(afterUtc, zone, inclusive: false)
                ?? throw new ScheduleException(400, "Cron has no future occurrence.");
        }
        catch (Exception ex)
            when (ex is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException
            )
        {
            throw new ScheduleException(400, "Invalid five-field cron or time zone.");
        }
    }
}
