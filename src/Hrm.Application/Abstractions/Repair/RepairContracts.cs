using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Routing;

namespace Hrm.Application.Abstractions.Repair;

public sealed class RepairPolicy
{
    public const string SectionName = "Repair";
    public bool Enabled { get; set; } = true;

    /// <summary>Additional physical repair invocations, excluding the original implementation.</summary>
    public int MaxAttempts { get; set; } = 3;
    public int TotalTimeoutSeconds { get; set; } = 900;
    public long MaxTokens { get; set; } = 60000;
    public long ReserveTokensPerAttempt { get; set; } = 16000;
    public decimal MaxCostUsd { get; set; } = 3;
    public int MaxSummaryChars { get; set; } = 4000;
    public int MaxPromptChars { get; set; } = 20000;
    public bool EscalateLastAttempt { get; set; } = true;

    public void Validate()
    {
        if (
            MaxAttempts is < 1 or > 10
            || TotalTimeoutSeconds is < 1 or > 7200
            || MaxTokens < 1
            || ReserveTokensPerAttempt < 1
            || ReserveTokensPerAttempt > MaxTokens
            || MaxCostUsd <= 0
            || MaxSummaryChars is < 256 or > 16000
            || MaxPromptChars is < 4096 or > 64000
        )
            throw new ArgumentException(
                "Invalid repair limits; attempts/time/tokens/cost/prompt must be bounded and positive."
            );
    }
}

public sealed record RepairVerification(
    bool Passed,
    string Output,
    int? TotalTests = null,
    bool EnvironmentFailure = false,
    int? ExecutedTests = null
);

public sealed record ValidationFailureSummary(
    string Signature,
    string Summary,
    bool Repairable,
    string Kind
);

public interface IValidationFailureSummarizer
{
    ValidationFailureSummary Summarize(RepairVerification verification, int maxChars);
}

public interface IRepairValidator
{
    Task<RepairVerification> VerifyAsync(
        string workspacePath,
        TimeSpan timeout,
        bool? allowNetwork,
        CancellationToken ct
    );
}

public sealed record RepairInspection(
    string Patch,
    string ProtectedFingerprint,
    PolicyVerdict Verdict
);

public interface IRepairWorkspaceInspector
{
    Task<RepairInspection> InspectAsync(RepairRequest request, CancellationToken ct);
}

public sealed record RepairRequest(
    Guid WorkRequestId,
    Guid? ParentRunId,
    Guid TenantId,
    Guid ProjectId,
    string? PlanId,
    string PackageId,
    string WorkspacePath,
    string BaseCommit,
    IReadOnlyList<string> FilesScope,
    string OriginalTask,
    RoutingDecision Decision,
    ProjectChangePolicy? ProjectPolicy = null,
    bool? AllowNetwork = null,
    Func<bool>? AdmitInvocation = null,
    int? MaxAttempts = null,
    bool AllowEscalation = true
);

public sealed record RepairUsage(Guid? InvocationRunId, long? Tokens, decimal? CostUsd);

public sealed record RepairSummary(
    bool Passed,
    string Outcome,
    int Attempts,
    long ChargedTokens,
    decimal ChargedCostUsd
)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RoutingDecision? Decision { get; init; }
}

public sealed record RepairAttemptCompletion(
    Guid Id,
    Guid? InvocationRunId,
    string Outcome,
    long? Tokens,
    decimal? CostUsd,
    string FailureSignature,
    string Summary
);

public interface IRepairHistory
{
    Task<Guid> StartAsync(
        RepairRequest request,
        int index,
        RoutingDecision decision,
        ValidationFailureSummary failure,
        CancellationToken ct
    );
    Task<RepairUsage> UsageAsync(
        RepairRequest request,
        Guid? invocationRunId,
        CancellationToken ct
    );
    Task CompleteAsync(
        RepairRequest request,
        RepairAttemptCompletion completion,
        CancellationToken ct
    );
    Task SummarizeAsync(RepairRequest request, RepairSummary summary, CancellationToken ct);
}

public interface IRepairLoop
{
    bool Enabled { get; }
    Task<RepairSummary> RunAsync(RepairRequest request, CancellationToken ct);
}
