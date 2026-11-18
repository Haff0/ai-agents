using Hrm.Domain.Schedules;

namespace Hrm.Application.Abstractions.Schedules;

public interface IScheduleEvaluator
{
    DateTime NextUtc(string expression, string timeZone, DateTime afterUtc);
}

public sealed class ScheduleException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record ScheduleDefinition(
    Guid ProjectId,
    string Name,
    string CronExpression,
    string TimeZone,
    string? RequestTemplate,
    string? RepoUrl,
    string? Branch,
    bool Enabled,
    decimal MaxBudgetPerRun,
    decimal MaxBudgetPerMonth,
    int ConcurrencyLimit = 1,
    string? TemplateId = null
);

public sealed record SchedulePatch(
    long Revision,
    string? Name = null,
    string? CronExpression = null,
    string? TimeZone = null,
    string? RequestTemplate = null,
    string? RepoUrl = null,
    string? Branch = null,
    bool? Enabled = null,
    decimal? MaxBudgetPerRun = null,
    decimal? MaxBudgetPerMonth = null,
    int? ConcurrencyLimit = null
);

public interface IScheduleStore
{
    Task<IReadOnlyList<Schedule>> ListCursorAsync(
        IReadOnlyList<Guid> projects,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException();
    Task<IReadOnlyList<ScheduleRun>> RunsCursorAsync(
        Guid id,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    ) => throw new NotSupportedException();
    Task<IReadOnlyList<Schedule>> ListAsync(
        IReadOnlyList<Guid> projects,
        int skip,
        int take,
        CancellationToken ct
    );
    Task<Schedule?> GetAsync(Guid id, CancellationToken ct);
    Task AddAsync(Schedule schedule, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
    Task<IReadOnlyList<ScheduleRun>> RunsAsync(Guid id, int skip, int take, CancellationToken ct);
    Task<IReadOnlyList<Guid>> DueAsync(DateTime now, int take, CancellationToken ct);
    Task<ScheduleRun?> FireAsync(
        Guid id,
        string? manualKey,
        string correlationId,
        CancellationToken ct
    );
}
