using System.Diagnostics;
using System.Text.Json;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Application.Observability;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging;
using Hrm.Worker.Agents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Worker.Consumers;

public enum DeliveryAction
{
    /// <summary>Xong (hoặc là bản trùng đã xử lý): ack.</summary>
    Ack,

    /// <summary>Lỗi tạm thời: phát lên retry queue theo backoff rồi ack bản gốc.</summary>
    Retry,

    /// <summary>Lỗi vĩnh viễn hoặc hết số lần thử: đưa vào DLQ kèm lý do rồi ack bản gốc.</summary>
    DeadLetter,

    /// <summary>Worker đang tắt: trả message về hàng đợi (nack requeue), không tính một lần thử.</summary>
    Requeue,

    /// <summary>
    /// Chưa tới lượt chạy (hạn mức đồng thời của project/tenant, plan 015): đưa xuống cuối hàng đợi sau một khoảng chờ.
    /// Không phải lỗi: không tính lần thử, không bao giờ vào DLQ, không ghi Inbox.
    /// </summary>
    Defer,
}

/// <param name="NextAttempt">Với Retry: số lần đã thử lại sau lần này; với Defer: số lần đã bị hoãn sau lần này.</param>
/// <param name="TenantId">Tenant của message (Guid.Empty = message cũ, xử lý ở chế độ hệ thống).</param>
public sealed record DeliveryDecision(
    DeliveryAction Action,
    string Reason,
    string Kind = "",
    int NextAttempt = 0,
    TimeSpan Delay = default,
    Guid? WorkRequestId = null,
    Guid TenantId = default
);

/// <summary>Một lần giao message từ broker, đã tách khỏi chi tiết AMQP để xử lý/test được.</summary>
public sealed record IncomingMessage(
    string Body,
    string? MessageId,
    IDictionary<string, object?>? Headers
);

/// <summary>Chuỗi planner → manager chạy một WorkRequest (scoped); tách ra để test processor không cần AI/LLM.</summary>
public interface IWorkExecutionPipeline
{
    Task<string> ExecuteAsync(WorkRequest request, CancellationToken ct);
}

public sealed class PlannerManagerPipeline : IWorkExecutionPipeline
{
    private readonly Hrm.Application.Abstractions.MultiRepo.IMultiRepoPipeline? _multiRepo;
    private readonly IPlannerAgent _planner;
    private readonly IManagerAgent _manager;
    private readonly ILogger<PlannerManagerPipeline> _logger;
    private readonly IApprovalService? _approvals;
    private readonly ApprovalOptions? _approvalOptions;
    private readonly IProjectPolicyProvider? _projectPolicies;

    public PlannerManagerPipeline(
        IPlannerAgent planner,
        IManagerAgent manager,
        ILogger<PlannerManagerPipeline> logger,
        IApprovalService? approvals = null,
        IOptions<ApprovalOptions>? approvalOptions = null,
        IProjectPolicyProvider? projectPolicies = null,
        Hrm.Application.Abstractions.MultiRepo.IMultiRepoPipeline? multiRepo = null
    )
    {
        _planner = planner;
        _multiRepo = multiRepo;
        _manager = manager;
        _logger = logger;
        _approvals = approvals;
        _approvalOptions = approvalOptions?.Value;
        _projectPolicies = projectPolicies;
    }

    public async Task<string> ExecuteAsync(WorkRequest request, CancellationToken ct)
    {
        if (request.ReposJson is not null)
            return await (
                _multiRepo
                ?? throw new InvalidOperationException("Multi-repository pipeline unavailable.")
            ).ExecuteAsync(request, ct);
        var settings = _projectPolicies is null
            ? null
            : await _projectPolicies.GetEffectiveAsync(request.ProjectId, ct);
        settings = Hrm.Application.Features.Schedules.ScheduleExecutionPolicy.Apply(
            request,
            settings
        );
        var requiresApproval =
            _approvalOptions?.Enabled == true || settings?.RequireHumanApproval == true;
        if (requiresApproval && _approvals is null)
            throw new InvalidOperationException("Required human approval service is unavailable.");

        if (await ResumeApprovedAsync(request, settings, ct) is { } resumed)
            return resumed;
        var plan = await PlanAsync(request, requiresApproval, ct);
        return await _manager.ExecutePlanAsync(request, plan, ct);
    }

    /// <summary>Tiếp tục từ diff đã duyệt (không gọi lại planner/implementer); null nếu chưa có diff được duyệt.</summary>
    private async Task<string?> ResumeApprovedAsync(
        WorkRequest request,
        EffectiveProjectSettings? settings,
        CancellationToken ct
    )
    {
        // Resume the immutable approved diff without invoking planner/implementer again.
        var diff = _approvals is null
            ? null
            : await _approvals.GetApprovedDiffAsync(request.Id, ct);
        if (diff is not null)
            return await _manager.ResumeApprovedDiffAsync(request, diff, ct);
        var approvedDiff = _approvals is null
            ? null
            : await _approvals.GetApprovedDiffSummaryAsync(request.Id, ct);
        if (approvedDiff is null)
            return null;
        if (
            request.ScheduleId != null
            || settings?.OpenPullRequest == true
            || settings?.RequireIndependentReview == true
        )
            throw new InvalidOperationException(
                "Project review/publish requires the retained approved diff payload."
            );
        return approvedDiff;
    }

    /// <summary>Plan đã duyệt, hoặc plan mới từ planner; nếu chính sách yêu cầu duyệt thì tạm dừng chờ duyệt.</summary>
    private async Task<string?> PlanAsync(
        WorkRequest request,
        bool requiresApproval,
        CancellationToken ct
    )
    {
        // Only an approved plan snapshot is executed after the first resume outbox event.
        var approved = _approvals is null
            ? null
            : await _approvals.GetApprovedPlanAsync(request.Id, ct);
        if (approved is not null)
            return approved;

        string? plan = null;
        try
        {
            plan = request.PreviewPlan ?? await _planner.CreatePlanAsync(request, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Planner failed for WorkRequest {Id}; review the fallback plan.",
                request.Id
            );
        }

        // Global or project policy requires approval before invoking the implementer.
        if (requiresApproval && _approvals is not null)
        {
            await _approvals.RequestPlanAsync(
                request,
                plan ?? ("Execute request: " + request.Title),
                ct
            );
            throw new ApprovalPausedException();
        }
        return plan;
    }
}

/// <summary>
/// Quyết định số phận của một message WorkRequestCreated: khử trùng lặp (Inbox), chạy, rồi phân loại lỗi để consumer
/// chọn ack / thử lại theo backoff / DLQ / trả về hàng đợi. Không phụ thuộc AMQP nên test được bằng DI + DB InMemory.
///
/// Lưu ý phạm vi retry: một run AI thất bại (CLI lỗi, contract sai) là kết quả nghiệp vụ → WorkRequest chuyển Failed và
/// message được ack, KHÔNG tự chạy lại (tránh đốt tiền); người dùng retry qua API. Backoff/DLQ dành cho lỗi hạ tầng
/// xảy ra quanh việc chạy (DB, mạng, message hỏng).
/// </summary>
public sealed class WorkMessageProcessor
{
    public const string ConsumerName = "hrm.worker";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IServiceScopeFactory _scopes;
    private readonly RabbitOptions _rabbit;
    private readonly ILogger<WorkMessageProcessor> _logger;

    public WorkMessageProcessor(
        IServiceScopeFactory scopes,
        RabbitOptions rabbit,
        ILogger<WorkMessageProcessor> logger
    )
    {
        _scopes = scopes;
        _rabbit = rabbit;
        _logger = logger;
    }

    /// <summary>Một lần giao đã được đọc: sự kiện, message gốc, id khử trùng, số lần đã thử (từ header) và số thứ tự lần giao này.</summary>
    private sealed record Delivery(
        WorkRequestCreatedEvent Event,
        IncomingMessage Message,
        Guid MessageId,
        int Attempt,
        int Number
    );

    /// <param name="runToken">Huỷ khi hết hạn chờ tắt êm: run đang chạy phải dừng và message trả về hàng đợi.</param>
    public async Task<DeliveryDecision> ProcessAsync(
        IncomingMessage message,
        CancellationToken runToken
    )
    {
        var attempt = RetryPolicy.AttemptOf(message.Headers);
        var deliveryNumber = MessageHeaderCounter.Increment(attempt);

        var (evt, rejected) = ReadEvent(message);
        if (rejected is not null)
            return rejected;

        var messageId =
            evt!.EventId != Guid.Empty ? evt.EventId
            : Guid.TryParse(message.MessageId, out var parsed) ? parsed
            : Guid.Empty;
        var delivery = new Delivery(evt, message, messageId, attempt, deliveryNumber);

        try
        {
            return await HandleAsync(delivery, runToken);
        }
        catch (OperationCanceledException) when (runToken.IsCancellationRequested)
        {
            return new DeliveryDecision(
                DeliveryAction.Requeue,
                "worker shutting down",
                WorkRequestId: evt.WorkRequestId,
                TenantId: evt.TenantId
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Failed to process WorkRequest {Id} (attempt {Attempt}).",
                evt.WorkRequestId,
                deliveryNumber
            );
            return ClassifyFailure(delivery, ex);
        }
    }

    /// <summary>Đọc sự kiện từ thân message; message hỏng thì trả sẵn quyết định dead-letter.</summary>
    private static (WorkRequestCreatedEvent? Event, DeliveryDecision? Rejected) ReadEvent(
        IncomingMessage message
    )
    {
        WorkRequestCreatedEvent? evt;
        try
        {
            evt = JsonSerializer.Deserialize<WorkRequestCreatedEvent>(message.Body, JsonOptions);
        }
        catch (JsonException ex)
        {
            return (
                null,
                new DeliveryDecision(
                    DeliveryAction.DeadLetter,
                    $"Unreadable message: {ex.Message}",
                    "Unreadable"
                )
            );
        }

        if (evt is null || evt.WorkRequestId == Guid.Empty)
            return (
                null,
                new DeliveryDecision(
                    DeliveryAction.DeadLetter,
                    "Message is not a WorkRequestCreatedEvent.",
                    "Unreadable"
                )
            );
        return (evt, null);
    }

    /// <summary>Xử lý một lần giao: khử trùng (Inbox), chạy WorkRequest, rồi ack / hoãn khi chưa tới lượt.</summary>
    private async Task<DeliveryDecision> HandleAsync(Delivery d, CancellationToken runToken)
    {
        var evt = d.Event;
        if (d.MessageId != Guid.Empty && await WasProcessedAsync(d.MessageId, runToken))
        {
            _logger.LogInformation(
                "Bỏ qua message trùng {MessageId} (WorkRequest {Id}): Inbox đã ghi nhận.",
                d.MessageId,
                evt.WorkRequestId
            );
            return new DeliveryDecision(
                DeliveryAction.Ack,
                "duplicate",
                WorkRequestId: evt.WorkRequestId,
                TenantId: evt.TenantId
            );
        }

        var traceParent =
            d.Message.Headers is { } headers && headers.TryGetValue("traceparent", out var header)
                ? header is byte[] bytes
                    ? System.Text.Encoding.UTF8.GetString(bytes)
                    : header?.ToString()
                : evt.TraceParent;
        using var activity = HrmTelemetry.StartConsumer(traceParent);
        activity?.SetTag("messaging.system", "rabbitmq");
        using var loggingScope = _logger.BeginScope(
            new Dictionary<string, object?>
            {
                ["CorrelationId"] = evt.CorrelationId,
                ["TraceId"] = activity?.TraceId.ToString(),
                ["WorkRequestId"] = evt.WorkRequestId,
            }
        );
        _logger.LogInformation(
            "Received WorkRequestCreatedEvent. WorkRequestId={Id} CorrelationId={CorrelationId} attempt={Attempt}",
            evt.WorkRequestId,
            evt.CorrelationId,
            d.Number
        );

        var finalStatus = await RunInScopeAsync(evt, runToken);
        if (finalStatus == WorkRequestStatus.Queued)
            return DeferDecision(d);

        if (finalStatus is null)
            _logger.LogWarning("WorkRequest {Id} not found in database.", evt.WorkRequestId);
        else
            _logger.LogInformation(
                "Finished WorkRequest {Id} status={Status}",
                evt.WorkRequestId,
                finalStatus
            );

        if (d.MessageId != Guid.Empty)
            await MarkProcessedAsync(d.MessageId, evt.WorkRequestId);
        return new DeliveryDecision(
            DeliveryAction.Ack,
            finalStatus?.ToString() ?? "not-found",
            WorkRequestId: evt.WorkRequestId,
            TenantId: evt.TenantId
        );
    }

    private async Task<WorkRequestStatus?> RunInScopeAsync(
        WorkRequestCreatedEvent evt,
        CancellationToken runToken
    )
    {
        using var scope = _scopes.CreateScope();
        // Dựng context tenant từ message TRƯỚC mọi truy vấn (plan 015): repository/handler chỉ thấy dữ liệu của tenant này.
        scope.ServiceProvider.GetService<ITenantContextAccessor>()?.UseMessageTenant(evt.TenantId);
        // Mã tương quan của sự kiện (plan 025): các dòng audit của run nối được với request API đã tạo ra nó.
        if (scope.ServiceProvider.GetService<AuditContext>() is { } audit)
            audit.CorrelationId = evt.CorrelationId;
        var runner = scope.ServiceProvider.GetRequiredService<RunWorkRequestHandler>();
        var pipeline = scope.ServiceProvider.GetRequiredService<IWorkExecutionPipeline>();
        return await runner.HandleAsync(
            evt.WorkRequestId,
            async (request, token) =>
            {
                using var trigger = RunTriggerSourceContext.Enter(
                    request.Id,
                    request.TenantId,
                    evt.TriggerSource
                );
                return await pipeline.ExecuteAsync(request, token);
            },
            runToken
        );
    }

    /// <summary>Handler không nhận việc vì chưa tới lượt (hạn mức đồng thời): hoãn, không ghi Inbox, không tính lần thử.</summary>
    private DeliveryDecision DeferDecision(Delivery d)
    {
        var deferred = MessageHeaderCounter.Increment(DeferPolicy.CountOf(d.Message.Headers));
        var delay = _rabbit.PickRetryTier(
            DeferPolicy.DelayFor(deferred, _rabbit.DeferDelaySeconds, _rabbit.DeferMaxDelaySeconds)
        );
        return new DeliveryDecision(
            DeliveryAction.Defer,
            "waiting for a concurrency slot",
            "Deferred",
            NextAttempt: deferred,
            Delay: delay,
            WorkRequestId: d.Event.WorkRequestId,
            TenantId: d.Event.TenantId
        );
    }

    /// <summary>Lỗi vĩnh viễn vào DLQ; lỗi tạm thời thử lại theo backoff cho tới khi hết số lần.</summary>
    private DeliveryDecision ClassifyFailure(Delivery d, Exception ex)
    {
        var evt = d.Event;
        if (FailureClassifier.Classify(ex) == FailureKind.Permanent)
            return new DeliveryDecision(
                DeliveryAction.DeadLetter,
                $"Permanent failure: {ex.GetType().Name}: {ex.Message}",
                "Permanent",
                WorkRequestId: evt.WorkRequestId,
                TenantId: evt.TenantId
            );

        if (RetryPolicy.ShouldRetry(d.Attempt, _rabbit.EffectiveMaxAttempts))
            return new DeliveryDecision(
                DeliveryAction.Retry,
                $"Transient failure: {ex.GetType().Name}",
                "Transient",
                NextAttempt: d.Number,
                Delay: _rabbit.DelayForRetry(d.Number),
                WorkRequestId: evt.WorkRequestId,
                TenantId: evt.TenantId
            );

        return new DeliveryDecision(
            DeliveryAction.DeadLetter,
            $"Gave up after {d.Number} attempt(s): {ex.GetType().Name}",
            "Exhausted",
            WorkRequestId: evt.WorkRequestId,
            TenantId: evt.TenantId
        );
    }

    /// <summary>Gọi sau khi message đã nằm an toàn trong DLQ: đánh dấu WorkRequest Failed kèm lý do (người dùng thấy ngay).</summary>
    public async Task OnDeadLetteredAsync(DeliveryDecision decision)
    {
        if (decision.WorkRequestId is not { } id)
            return;
        try
        {
            using var scope = _scopes.CreateScope();
            scope
                .ServiceProvider.GetService<ITenantContextAccessor>()
                ?.UseMessageTenant(decision.TenantId);
            await scope
                .ServiceProvider.GetRequiredService<RunWorkRequestHandler>()
                .FailAsync(id, $"Dead-lettered: {decision.Reason}");
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Could not mark WorkRequest {Id} as Failed after dead-lettering.",
                id
            );
        }
    }

    private async Task<bool> WasProcessedAsync(Guid messageId, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        return await scope
            .ServiceProvider.GetRequiredService<IInbox>()
            .HasProcessedAsync(messageId, ConsumerName, ct);
    }

    private async Task MarkProcessedAsync(Guid messageId, Guid workRequestId)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            await scope
                .ServiceProvider.GetRequiredService<IInbox>()
                .TryMarkProcessedAsync(messageId, ConsumerName, CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Việc đã xong; không biến thành lỗi. Bản giao lại (nếu có) vẫn bị chặn bởi trạng thái WorkRequest.
            _logger.LogWarning(
                ex,
                "Không ghi được Inbox cho message {MessageId} (WorkRequest {Id}).",
                messageId,
                workRequestId
            );
        }
    }
}
