using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Application.Abstractions.Preview;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Features.WorkRequests.CreateWorkRequest;

public sealed class CreateWorkRequestHandler
{
    private readonly IPlanPreviewService? _previews;
    private readonly Hrm.Application.Features.MultiRepo.RepoTargetResolver? _repoTargets;
    private readonly IWorkRepository _repo;
    private readonly IEventOutbox _outbox;
    private readonly ITenantContext? _tenant;
    private readonly IProjectRepository? _projects;
    private readonly IProjectQuota? _quota;
    private readonly IAuditLog? _audit;
    private readonly Hrm.Application.Abstractions.Issues.IExternalIssueReceipts? _receipts;

    /// <param name="tenant">Context gọi. Null (dựng tay, test cũ) = không đa tenant: request thuộc tenant/project mặc định.</param>
    /// <param name="projects">Tra project đích để lấy repo/nhánh mặc định. Bắt buộc đi kèm <paramref name="tenant"/>.</param>
    /// <param name="quota">Hạn mức theo project/tenant; vượt → <see cref="QuotaExceededException"/>.</param>
    /// <param name="audit">Nhật ký kiểm toán (plan 025): dòng <c>workrequest.create</c> được lưu cùng transaction với request.</param>
    public CreateWorkRequestHandler(
        IWorkRepository repo,
        IEventOutbox outbox,
        ITenantContext? tenant = null,
        IProjectRepository? projects = null,
        IProjectQuota? quota = null,
        IAuditLog? audit = null,
        Hrm.Application.Abstractions.Issues.IExternalIssueReceipts? receipts = null,
        IPlanPreviewService? previews = null,
        Hrm.Application.Features.MultiRepo.RepoTargetResolver? repoTargets = null
    )
    {
        _previews = previews;
        _repoTargets = repoTargets;
        _repo = repo;
        _outbox = outbox;
        _tenant = tenant;
        _projects = projects;
        _quota = quota;
        _audit = audit;
        _receipts = receipts;
    }

    private sealed record CreationTarget(
        Guid TenantId,
        Guid ProjectId,
        string? RepoUrl,
        string? Branch
    );

    /// <summary>Lệnh tạo, đích đã phân giải và khoá idempotency đã chuẩn hoá (null nếu trống).</summary>
    private sealed record Creation(
        CreateWorkRequestCommand Cmd,
        CreationTarget Target,
        string? Key
    );

    public async Task<Guid> HandleAsync(
        CreateWorkRequestCommand cmd,
        string correlationId,
        CancellationToken ct
    )
    {
        var key = string.IsNullOrWhiteSpace(cmd.IdempotencyKey) ? null : cmd.IdempotencyKey;
        if (key is not null && await _repo.GetByIdempotencyKeyAsync(key, ct) is { } existing)
        {
            EnsureSameRequest(existing, cmd);
            return existing.Id;
        }

        var target = await ResolveTargetAsync(cmd, ct);
        IReadOnlyList<Hrm.Domain.Repositories.RepoTarget>? targets = null;
        if (cmd.Repos is not null)
        {
            targets = ResolveRepoSet(cmd, target);
            var primary = targets.Single(r => r.Role == "primary");
            target = target with { RepoUrl = primary.RepoUrl, Branch = primary.BaseBranch };
        }
        else if (cmd.IntegrationCommands?.Count > 0)
            throw new Hrm.Application.Abstractions.MultiRepo.MultiRepoException(
                "Integration commands require repos."
            );
        ValidateIntegrationCommands(cmd.IntegrationCommands);

        var creation = new Creation(cmd, target, key);
        var entity = await BuildEntityAsync(creation, targets, ct);
        EnqueueCreated(creation, entity.Id, correlationId);
        await _repo.AddAsync(entity, ct);

        return entity.Id;
    }

    /// <summary>Khoá idempotency đã dùng: chỉ chấp nhận khi yêu cầu gửi lại trùng project, bộ repo và preview.</summary>
    private void EnsureSameRequest(WorkRequest existing, CreateWorkRequestCommand cmd)
    {
        if (cmd.Repos is not null || existing.ReposJson is not null)
        {
            if (cmd.ProjectId is { } requestedProject && requestedProject != existing.ProjectId)
                throw new Hrm.Application.Abstractions.MultiRepo.MultiRepoException(
                    "Idempotency key belongs to another project.",
                    409
                );
            var expected = cmd.Repos is null
                ? null
                : (
                    _repoTargets
                    ?? throw new InvalidOperationException("Repository resolver required.")
                ).Resolve(
                    existing.TenantId,
                    existing.ProjectId,
                    cmd.Repos,
                    cmd.RepoUrl,
                    cmd.Branch
                );
            if (
                expected is null
                || System.Text.Json.JsonSerializer.Serialize(expected) != existing.ReposJson
                || System.Text.Json.JsonSerializer.Serialize(cmd.IntegrationCommands ?? [])
                    != existing.IntegrationCommandsJson
            )
                throw new Hrm.Application.Abstractions.MultiRepo.MultiRepoException(
                    "Idempotency key belongs to another repository set.",
                    409
                );
        }
        if (
            cmd.PreviewId is { } preview
            && (
                existing.PreviewId != preview
                || existing.Title != cmd.Title
                || existing.Description != cmd.Description
            )
        )
            throw new PreviewException(
                409,
                "Idempotency key belongs to a different preview request."
            );
    }

    private async Task<CreationTarget> ResolveTargetAsync(
        CreateWorkRequestCommand cmd,
        CancellationToken ct
    )
    {
        var target = new CreationTarget(
            DefaultIds.TenantId,
            cmd.ProjectId ?? DefaultIds.ProjectId,
            cmd.RepoUrl,
            cmd.Branch
        );
        if (_tenant is null || _projects is null)
            return target;

        var project =
            (
                cmd.ProjectId is { } pid
                    ? await _projects.GetAsync(pid, ct)
                    : await _projects.GetDefaultAsync(ct)
            ) ?? throw new ProjectNotFoundException(cmd.ProjectId);

        if (_quota is not null)
            await _quota.EnsureCanCreateAsync(project, ct);

        // Giá trị mặc định của project chỉ điền chỗ trống; request nêu rõ thì giữ nguyên.
        return new CreationTarget(
            project.TenantId,
            project.Id,
            target.RepoUrl ?? project.RepoUrl,
            target.Branch ?? project.DefaultBranch
        );
    }

    private IReadOnlyList<Hrm.Domain.Repositories.RepoTarget> ResolveRepoSet(
        CreateWorkRequestCommand cmd,
        CreationTarget target
    )
    {
        if (cmd.PreviewId is not null || cmd.ExternalRef is not null)
            throw new Hrm.Application.Abstractions.MultiRepo.MultiRepoException(
                "Multi-repo previews/issue intake are not supported."
            );
        return (
            _repoTargets ?? throw new InvalidOperationException("Repository resolver is required.")
        ).Resolve(target.TenantId, target.ProjectId, cmd.Repos!, cmd.RepoUrl, cmd.Branch);
    }

    private static void ValidateIntegrationCommands(IReadOnlyList<string>? integrationCommands)
    {
        if (
            integrationCommands is { } commands
            && (
                commands.Count > 10
                || commands.Any(c =>
                    string.IsNullOrWhiteSpace(c)
                    || c.Length > 1000
                    || c.Contains('\n')
                    || c.Contains('\r')
                )
            )
        )
            throw new Hrm.Application.Abstractions.MultiRepo.MultiRepoException(
                "Invalid bounded integration commands."
            );
        if (integrationCommands is { Count: > 0 })
            Hrm.Application.Abstractions.MultiRepo.RepoVerificationContext.ValidateCommands(
                integrationCommands
            );
    }

    private async Task<WorkRequest> BuildEntityAsync(
        Creation creation,
        IReadOnlyList<Hrm.Domain.Repositories.RepoTarget>? targets,
        CancellationToken ct
    )
    {
        var (cmd, target, key) = creation;
        var entity = new WorkRequest(
            Guid.NewGuid(),
            target.TenantId,
            target.ProjectId,
            cmd.Title,
            cmd.Description,
            target.RepoUrl,
            target.Branch,
            cmd.Mode,
            key
        );
        if (targets is not null)
            entity.SetRepositories(
                System.Text.Json.JsonSerializer.Serialize(targets),
                System.Text.Json.JsonSerializer.Serialize(cmd.IntegrationCommands ?? [])
            );
        entity.SetCodeContext(cmd.UseContext);
        if (cmd.PreviewId is not null)
            await AttachPreviewAsync(entity, cmd, target, ct);
        if (cmd.ExternalRef is { } reference)
        {
            if (_receipts is null)
                throw new InvalidOperationException(
                    "External issue receipt persistence is required."
                );
            entity.SetExternalReference(reference);
            _receipts.Stage(entity);
        }
        return entity;
    }

    private async Task AttachPreviewAsync(
        WorkRequest entity,
        CreateWorkRequestCommand cmd,
        CreationTarget target,
        CancellationToken ct
    )
    {
        var previewId = cmd.PreviewId!.Value;
        if (_previews == null)
            throw new InvalidOperationException("Preview validation service is required.");
        var snapshot = await _previews.ConfirmAsync(
            cmd with
            {
                ProjectId = target.ProjectId,
                RepoUrl = target.RepoUrl,
                Branch = target.Branch,
            },
            previewId,
            ct
        );
        entity.AttachPreview(previewId, snapshot);
    }

    /// <summary>
    /// Outbox: sự kiện được lưu cùng transaction với WorkRequest, rồi OutboxDispatcher mới gửi lên broker.
    /// Request đã ghi DB thì chắc chắn có sự kiện; sự kiện chưa gửi được (broker sập) vẫn được gửi lại sau.
    /// </summary>
    private void EnqueueCreated(Creation creation, Guid id, string correlationId)
    {
        var (cmd, target, key) = creation;
        var evt = new WorkRequestCreatedEvent(
            EventId: Guid.NewGuid(),
            OccurredUtc: DateTime.UtcNow,
            CorrelationId: correlationId,
            WorkRequestId: id,
            Title: cmd.Title,
            TenantId: target.TenantId,
            ProjectId: target.ProjectId
        )
        {
            TriggerSource = RunTriggerSourceContext.NormalizeOrigin(cmd.TriggerSource),
        };
        _outbox.Enqueue(evt);
        _audit?.Append(
            new AuditRecord(
                AuditActions.WorkRequestCreate,
                AuditTargetTypes.WorkRequest,
                id.ToString("D"),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = target.ProjectId,
                    ["mode"] = cmd.Mode,
                    ["hasRepoUrl"] = !string.IsNullOrWhiteSpace(target.RepoUrl),
                    ["idempotent"] = key is not null,
                },
                TenantId: target.TenantId,
                CorrelationId: correlationId
            )
        );
    }
}
