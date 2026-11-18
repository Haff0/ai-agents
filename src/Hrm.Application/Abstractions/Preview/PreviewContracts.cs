using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Preview;

namespace Hrm.Application.Abstractions.Preview;

public sealed class PreviewOptions
{
    public const string SectionName = "Preview";
    public int TtlMinutes { get; set; } = 30;
    public int MaxStoredPerProject { get; set; } = 200;
    public string? PlannerConnection { get; set; }
    public int MaxInputChars { get; set; } = 8000;
    public int MaxOutputTokens { get; set; } = 1024;
    public int PlannerTimeoutSeconds { get; set; } = 15;
    public decimal MaxPlanningCostUsd { get; set; } = 0.01m;

    public void Validate()
    {
        if (
            TtlMinutes is < 1 or > 30
            || MaxStoredPerProject is < 1 or > 1000
            || MaxInputChars is < 256 or > 8000
            || MaxOutputTokens is < 64 or > 2048
            || PlannerTimeoutSeconds is < 1 or > 30
            || MaxPlanningCostUsd is <= 0 or > 1
        )
            throw new ArgumentException("Invalid preview limits.");
    }
}

public interface IPreviewRouter
{
    RoutingDecision Preview(RoutingInput input, ModelTier? floor = null);
}

public sealed record PreviewPlanDraft(
    string Text,
    string Source,
    decimal? CostUsd,
    IReadOnlyList<string> Warnings
);

public interface IPreviewPlanner
{
    Task<PreviewPlanDraft> PlanAsync(
        CreateWorkRequestCommand request,
        EffectiveProjectSettings settings,
        CancellationToken ct
    );
}

public interface IPreviewBudgetReader
{
    Task<IReadOnlyList<string>> WarningsAsync(
        Guid projectId,
        decimal estimatedMax,
        int runs,
        CancellationToken ct
    );
}

public interface IPlanPreviewStore
{
    Task<(PlanPreview Preview, bool Created)> BeginAsync(
        PlanPreview candidate,
        DateTime now,
        CancellationToken ct
    );
    Task<PlanPreview?> GetAsync(Guid id, CancellationToken ct);
    Task CompleteAsync(PlanPreview preview, CancellationToken ct);
}

public sealed class PreviewException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public interface IPlanPreviewService
{
    Task<PlanPreviewResult> PreviewAsync(CreateWorkRequestCommand request, CancellationToken ct);
    Task<PlanPreviewResult> GetAsync(Guid projectId, Guid id, CancellationToken ct);
    Task<string> ConfirmAsync(
        CreateWorkRequestCommand request,
        Guid previewId,
        CancellationToken ct
    );
}
