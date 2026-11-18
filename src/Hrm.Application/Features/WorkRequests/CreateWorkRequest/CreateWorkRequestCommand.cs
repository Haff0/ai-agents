namespace Hrm.Application.Features.WorkRequests.CreateWorkRequest;

/// <param name="ProjectId">Project đích; null = project mặc định của tenant (giai đoạn chuyển tiếp).</param>
public sealed record CreateWorkRequestCommand(
    string Title,
    string Description,
    string? RepoUrl = null,
    string? Branch = null,
    string? Mode = null,
    string? IdempotencyKey = null,
    Guid? ProjectId = null,
    bool? UseContext = null,
    Hrm.Domain.Issues.ExternalReference? ExternalRef = null,
    Guid? PreviewId = null,
    IReadOnlyList<Hrm.Domain.Repositories.RepoTarget>? Repos = null,
    IReadOnlyList<string>? IntegrationCommands = null,
    string? TriggerSource = null
);
