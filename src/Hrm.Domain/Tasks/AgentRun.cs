using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Tasks;

public sealed class AgentRun : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; } = DefaultIds.TenantId;
    public Guid WorkRequestId { get; private set; }
    public string? PackageId { get; private set; }
    public string? RepoAlias { get; private set; }

    public void RecordRepository(string alias)
    {
        if (
            RepoAlias is not null
            || alias.Length is < 1 or > 32
            || Status != AgentRunStatus.Running
        )
            throw new InvalidOperationException("Invalid repository lineage.");
        RepoAlias = alias;
    }

    public Guid? CandidateRunId { get; private set; }
    public Guid? ReviewRoundId { get; private set; }
    public string? RunKind { get; private set; }

    /// <summary>Null với lịch sử trước plan 058, unknown khi invocation mới thiếu provenance.</summary>
    public string? TriggerSource { get; private set; }

    public void RecordReviewRound(Guid id, string kind)
    {
        if (
            id == Guid.Empty
            || ReviewRoundId is not null
            || Status != AgentRunStatus.Running
            || kind is not ("ReviewFix" or "CiFailure")
        )
            throw new InvalidOperationException("Invalid review association.");
        ReviewRoundId = id;
        RunKind = kind;
    }

    public void RecordCandidate(Guid id)
    {
        if (id == Guid.Empty || CandidateRunId is not null || Status != AgentRunStatus.Running)
            throw new InvalidOperationException("Invalid candidate association.");
        CandidateRunId = id;
    }

    public string Cli { get; private set; } = string.Empty;
    public string Model { get; private set; } = string.Empty;
    public string Tier { get; private set; } = string.Empty;
    public AgentRunStatus Status { get; private set; }
    public DateTime StartedUtc { get; private set; }
    public DateTime? EndedUtc { get; private set; }
    public string? ResultJson { get; private set; }
    public string? ErrorMessage { get; private set; }

    /// <summary>Guardrail metadata only (rule/path/detail); contains no source code or patch.</summary>
    public string? PolicyViolationsJson { get; private set; }
    public string? RoutingSource { get; private set; }
    public string? RepairSummaryJson { get; private set; }
    public string? FailureKind { get; private set; }
    public DateTime? RetryAfterUtc { get; private set; }
    public string? PromptTemplateId { get; private set; }
    public int? PromptTemplateVersion { get; private set; }

    /// <summary>
    /// Plan/lần điều phối chứa run (plan 003 điền). null = request đơn lẻ: báo cáo chi phí gom theo WorkRequestId.
    /// </summary>
    public string? PlanId { get; private set; }

    /// <summary>Token đầu vào (gồm cache) mà CLI báo hoặc ước tính. null = không biết (xem <see cref="CostNote"/>).</summary>
    public long? InputTokens { get; private set; }

    public long? OutputTokens { get; private set; }

    /// <summary>Chi phí USD (plan 007). null = không tính được hoặc không tính theo token; lý do nằm ở <see cref="CostNote"/>.</summary>
    public decimal? CostUsd { get; private set; }

    /// <summary>Nguồn số liệu usage: <c>cli</c> (CLI tự báo), <c>result</c> (result.json của agent), <c>estimated</c> (ước tính theo độ dài), <c>none</c>.</summary>
    public string? UsageSource { get; private set; }

    /// <summary>Lý do <see cref="CostUsd"/> là null hoặc chỉ là ước tính (model lạ, gói thuê bao, CLI không báo...). Đã che secret.</summary>
    public string? CostNote { get; private set; }

    public const int MaxCostNoteLength = 500;

    /// <summary>
    /// Thời điểm dọn nội dung theo chính sách lưu giữ dữ liệu (plan 018). null = nội dung còn nguyên.
    /// Chỉ <see cref="ResultJson"/> và <see cref="ErrorMessage"/> bị xoá; metadata (cli, model, tier, thời gian, trạng thái,
    /// và các trường chi phí về sau) được giữ để báo cáo chi phí không mất số liệu.
    /// </summary>
    public DateTime? PurgedAt { get; private set; }

    private AgentRun() { }

    public static AgentRun Start(
        Guid workRequestId,
        string cli,
        string model,
        string tier,
        string? packageId = null,
        string? routingSource = null,
        Guid? id = null,
        Guid? tenantId = null,
        string? planId = null,
        string? triggerSource = null
    )
    {
        var source = triggerSource ?? RunTriggerSources.Unknown;
        if (!RunTriggerSources.IsValid(source))
            throw new ArgumentException("Invalid run trigger source.", nameof(triggerSource));

        return new()
        {
            Id = id ?? Guid.NewGuid(),
            TenantId = tenantId ?? DefaultIds.TenantId,
            WorkRequestId = workRequestId,
            PackageId = packageId,
            Cli = cli,
            Model = model,
            Tier = tier,
            RoutingSource = routingSource,
            PlanId = planId,
            TriggerSource = source,
            Status = AgentRunStatus.Running,
            StartedUtc = DateTime.UtcNow,
        };
    }

    /// <summary>Set once, before invocation; retained when run content is purged. Legacy runs may have no version.</summary>
    public void RecordPromptTemplate(string? id, int? version)
    {
        if (id is null && version is null)
            return;
        if (string.IsNullOrWhiteSpace(id) || id.Length > 129 || version is null or < 1)
            throw new ArgumentException(
                "A prompt requires an id (up to 129 characters) and a positive version."
            );
        if (Status != AgentRunStatus.Running || PromptTemplateId is not null)
            throw new InvalidOperationException(
                "Prompt provenance is immutable once recorded or the run has ended."
            );
        PromptTemplateId = id;
        PromptTemplateVersion = version;
    }

    public void RecordRepairSummary(string json)
    {
        if (json.Length > 4000)
            throw new ArgumentException("Repair summary metadata is too large.");
        using var document = System.Text.Json.JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            throw new ArgumentException("Repair summary must be an object.");
        RepairSummaryJson = json;
    }

    public void RecordProviderFailure(string kind, DateTime? retryAfterUtc)
    {
        if (Status != AgentRunStatus.Running)
            throw new InvalidOperationException(
                "Provider failure must be recorded on a running attempt."
            );
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32)
            throw new ArgumentException("Invalid provider failure kind.", nameof(kind));
        FailureKind = kind;
        RetryAfterUtc = retryAfterUtc;
    }

    /// <summary>A failed physical attempt can remain visible while the orchestrator waits for its next attempt.</summary>
    public void WaitForProvider(DateTime retryAfterUtc)
    {
        if (Status != AgentRunStatus.Failed || FailureKind is null)
            throw new InvalidOperationException("Only a provider-failed attempt can wait.");
        Status = AgentRunStatus.WaitingForProvider;
        RetryAfterUtc = retryAfterUtc;
        EndedUtc = null;
    }

    public void EndProviderWait()
    {
        if (Status != AgentRunStatus.WaitingForProvider)
            return;
        Status = AgentRunStatus.Failed;
        EndedUtc = DateTime.UtcNow;
    }

    public void Complete(string resultJson)
    {
        EnsureRunning(AgentRunStatus.Completed);
        Status = AgentRunStatus.Completed;
        ResultJson = resultJson;
        EndedUtc = DateTime.UtcNow;
    }

    public void RecordPolicyViolations(string json)
    {
        if (PurgedAt is not null)
            throw new InvalidOperationException("Cannot attach policy details to a purged run.");
        if (json.Length > 262144)
            throw new ArgumentException("Policy violation metadata is too large.", nameof(json));
        using var document = System.Text.Json.JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            throw new ArgumentException("Policy violations must be an array.", nameof(json));
        PolicyViolationsJson = json;
    }

    public void RejectByPolicy(string json)
    {
        RecordPolicyViolations(json);
        Status = AgentRunStatus.Failed;
        ErrorMessage = "PolicyViolation";
        EndedUtc ??= DateTime.UtcNow;
    }

    public void Fail(string error, string? resultJson = null)
    {
        EnsureRunning(AgentRunStatus.Failed);
        Status = AgentRunStatus.Failed;
        ErrorMessage = error;
        if (resultJson is not null)
            ResultJson = resultJson;
        EndedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Ghi nhận usage/chi phí của run (plan 007). Gọi được ở mọi trạng thái (thường ngay trước <see cref="Complete"/>/<see cref="Fail"/>);
    /// gọi lại thì ghi đè. <paramref name="note"/> giải thích khi <paramref name="costUsd"/> là null hoặc chỉ là ước tính.
    /// </summary>
    public void RecordUsage(
        long? inputTokens,
        long? outputTokens,
        decimal? costUsd,
        string source,
        string? note = null
    )
    {
        if (inputTokens is < 0)
            throw new ArgumentOutOfRangeException(nameof(inputTokens));
        if (outputTokens is < 0)
            throw new ArgumentOutOfRangeException(nameof(outputTokens));
        if (costUsd is < 0)
            throw new ArgumentOutOfRangeException(nameof(costUsd));
        if (string.IsNullOrWhiteSpace(source))
            throw new ArgumentException("Usage source is required.", nameof(source));

        InputTokens = inputTokens;
        OutputTokens = outputTokens;
        CostUsd = costUsd;
        UsageSource = source;
        CostNote = note is { Length: > MaxCostNoteLength } ? note[..MaxCostNoteLength] : note;
    }

    /// <summary>
    /// Xoá nội dung (kết quả, thông báo lỗi) nhưng giữ metadata. Không dọn run đang chạy. Gọi lại là no-op (giữ <see cref="PurgedAt"/> đầu tiên).
    /// </summary>
    /// <returns>true nếu lần gọi này thực sự đánh dấu dọn.</returns>
    public bool PurgeContent(DateTime nowUtc)
    {
        if (Status is AgentRunStatus.Running or AgentRunStatus.WaitingForProvider)
            throw new InvalidOperationException("Cannot purge the content of a running AgentRun.");
        if (PurgedAt is not null)
            return false;

        ResultJson = null;
        ErrorMessage = null;
        PolicyViolationsJson = null;
        PurgedAt = nowUtc;
        return true;
    }

    private void EnsureRunning(AgentRunStatus target)
    {
        if (Status is not (AgentRunStatus.Running or AgentRunStatus.WaitingForProvider))
            throw new InvalidOperationException(
                $"Cannot transition AgentRun from {Status} to {target}."
            );
    }
}
