using System.Security.Cryptography;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Notifications;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Features.Notifications;

public sealed record CreateSubscriptionInput(
    NotificationChannelKind Kind,
    string? Url,
    IReadOnlyList<string>? EventTypes,
    Guid? ProjectId,
    string? Name
);

/// <param name="UrlHost">Chỉ host của URL đích; phần còn lại (có thể chứa token Slack/Teams) không bao giờ được trả lại.</param>
public sealed record NotificationSubscriptionDto(
    Guid Id,
    string Kind,
    string UrlHost,
    IReadOnlyList<string> EventTypes,
    Guid? ProjectId,
    string? Name,
    DateTime CreatedUtc,
    string CreatedBy
);

/// <param name="Secret">Secret ký HMAC của kênh Webhook; chỉ xuất hiện trong phản hồi tạo và không bao giờ lấy lại được.</param>
public sealed record CreatedNotificationSubscriptionDto(
    NotificationSubscriptionDto Subscription,
    string? Secret
);

public sealed record NotificationDeliveryDto(
    Guid Id,
    Guid EventId,
    string EventType,
    string Status,
    int Attempts,
    int? LastStatusCode,
    string? LastError,
    DateTime CreatedUtc,
    DateTime NextAttemptUtc,
    DateTime? CompletedUtc,
    Guid? WorkRequestId
);

public sealed record NotificationDeliveryPage(
    IReadOnlyList<NotificationDeliveryDto> Items,
    int Total,
    int Skip,
    int Take
);

public enum SubscriptionOutcome
{
    Ok,
    Created,
    NoContent,
    NotFound,
    Forbidden,
    Invalid,
    LimitExceeded,
    NotConfigured,
    Conflict,
}

public sealed record SubscriptionResult<T>(
    SubscriptionOutcome Outcome,
    T? Value = default,
    string? Error = null,
    IReadOnlyList<string>? Errors = null
)
{
    public bool IsSuccess =>
        Outcome
            is SubscriptionOutcome.Ok
                or SubscriptionOutcome.Created
                or SubscriptionOutcome.NoContent;
}

/// <summary>
/// Quản lý subscription thông báo (plan 020). Scope API key (<c>notification:read|write</c>) là cổng thô; vai trò trong
/// project quyết định chi tiết: đọc cần Read, tạo/xoá cần Run (maintainer trở lên). Subscription cho cả tenant
/// (không chỉ định project) cần quyền Run trên MỌI project của tenant để không rò sự kiện của project người tạo không thấy.
/// </summary>
public sealed class NotificationSubscriptionService
{
    private static readonly NotificationEventType[] DefaultEventTypes =
    {
        NotificationEventType.WorkRequestCompleted,
        NotificationEventType.WorkRequestFailed,
        NotificationEventType.WorkRequestCancelled,
    };

    private readonly INotificationSubscriptionRepository _repo;
    private readonly IProjectAccess _access;
    private readonly IProjectRepository _projects;
    private readonly ITenantContext _tenant;
    private readonly INotificationSecretProtector _protector;
    private readonly OutboundUrlPolicy _policy;
    private readonly NotificationOptions _options;
    private readonly TimeProvider _time;

    public NotificationSubscriptionService(
        INotificationSubscriptionRepository repo,
        IProjectAccess access,
        IProjectRepository projects,
        ITenantContext tenant,
        INotificationSecretProtector protector,
        OutboundUrlPolicy policy,
        NotificationOptions options,
        TimeProvider? time = null
    )
    {
        _repo = repo;
        _access = access;
        _projects = projects;
        _tenant = tenant;
        _protector = protector;
        _policy = policy;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    public async Task<SubscriptionResult<CreatedNotificationSubscriptionDto>> CreateAsync(
        CreateSubscriptionInput input,
        CancellationToken ct
    )
    {
        if (_tenant.TenantId is not { } tenantId || string.IsNullOrWhiteSpace(_tenant.SubjectId))
            return new(
                SubscriptionOutcome.Forbidden,
                Error: "A tenant-scoped API key is required."
            );

        var errors = new List<string>();
        var (uri, eventTypes) = Validate(input, errors);
        if (errors.Count > 0)
            return Invalid<CreatedNotificationSubscriptionDto>(errors);

        // Quyền theo project/tenant (trước khi chạm tới DNS để không dùng API này dò mạng khi chưa đủ quyền).
        var denied = await CheckWriteAccessAsync<CreatedNotificationSubscriptionDto>(
            input.ProjectId,
            ct,
            RequiredPermission(eventTypes)
        );
        if (denied is not null)
            return denied;

        var dnsError = await _policy.CheckResolvedAsync(uri!, ct);
        if (dnsError is not null)
            return Invalid<CreatedNotificationSubscriptionDto>(new[] { dnsError });

        if (!_protector.IsConfigured)
            return new(
                SubscriptionOutcome.NotConfigured,
                Error: $"{NotificationOptions.SectionName}:SecretKey is not configured on the server."
            );

        var subject = _tenant.SubjectId!;
        if (await _repo.CountByCreatorAsync(subject, ct) >= _options.EffectiveMaxSubscriptions)
            return new(
                SubscriptionOutcome.LimitExceeded,
                Error: $"An API key may create at most {_options.EffectiveMaxSubscriptions} notification subscriptions."
            );

        var (subscription, secret) = BuildSubscription(input, uri!, eventTypes);
        await _repo.AddAsync(subscription, ct);
        return new(
            SubscriptionOutcome.Created,
            new CreatedNotificationSubscriptionDto(ToDto(subscription), secret)
        );
    }

    /// <summary>Kiểm tra kind, URL, tên và danh sách sự kiện; mọi lỗi được gom vào <paramref name="errors"/>.</summary>
    private (Uri? Uri, IReadOnlyList<NotificationEventType> EventTypes) Validate(
        CreateSubscriptionInput input,
        List<string> errors
    )
    {
        if (!Enum.IsDefined(input.Kind))
            errors.Add("Kind must be Webhook, Slack or Teams.");

        var (uri, urlError) = _policy.Check(input.Url);
        if (urlError is not null)
            errors.Add(urlError);

        if (input.Name is { } name && name.Trim().Length > NotificationSubscription.MaxNameLength)
            errors.Add(
                $"Name must be at most {NotificationSubscription.MaxNameLength} characters."
            );

        return (uri, ParseEventTypes(input.EventTypes, errors));
    }

    /// <summary>Tạo subscription với URL (và secret nếu là webhook) đã mã hoá; trả kèm secret dạng rõ để hiển thị một lần.</summary>
    private (NotificationSubscription Subscription, string? Secret) BuildSubscription(
        CreateSubscriptionInput input,
        Uri uri,
        IReadOnlyList<NotificationEventType> eventTypes
    )
    {
        string? secret = null;
        string? secretProtected = null;
        if (input.Kind == NotificationChannelKind.Webhook)
        {
            secret = GenerateSecret();
            secretProtected = _protector.Protect(secret, NotificationSecretPurposes.Secret);
        }

        var subscription = NotificationSubscription.Create(
            Guid.NewGuid(),
            _tenant.TenantId!.Value,
            input.ProjectId,
            input.Kind,
            input.Name,
            urlHost: uri.IdnHost,
            urlProtected: _protector.Protect(uri.AbsoluteUri, NotificationSecretPurposes.Url),
            secretProtected,
            eventTypes,
            _tenant.SubjectId!,
            _time.GetUtcNow().UtcDateTime
        );
        return (subscription, secret);
    }

    public async Task<SubscriptionResult<IReadOnlyList<NotificationSubscriptionDto>>> ListAsync(
        Guid? projectId,
        CancellationToken ct
    )
    {
        var readable = await ReadableProjectIdsAsync(ct);
        var all = await _repo.ListAsync(ct);
        IReadOnlyList<NotificationSubscriptionDto> items = all.Where(s =>
                s.ProjectId is null || readable.Contains(s.ProjectId.Value)
            )
            .Where(s => projectId is null || s.ProjectId == projectId)
            .OrderBy(s => s.CreatedUtc)
            .ThenBy(s => s.Id)
            .Select(ToDto)
            .ToList();
        return new(SubscriptionOutcome.Ok, items);
    }

    public async Task<SubscriptionResult<NotificationSubscriptionDto>> GetAsync(
        Guid id,
        CancellationToken ct
    )
    {
        var s = await FindReadableAsync(id, ct);
        return s is null
            ? new(SubscriptionOutcome.NotFound)
            : new(SubscriptionOutcome.Ok, ToDto(s));
    }

    public async Task<SubscriptionResult<object>> DeleteAsync(Guid id, CancellationToken ct)
    {
        var s = await FindReadableAsync(id, ct);
        if (s is null)
            return new(SubscriptionOutcome.NotFound);

        var denied = await CheckWriteAccessAsync<object>(
            s.ProjectId,
            ct,
            RequiredPermission(s.GetEventTypes())
        );
        if (denied is not null)
            return denied;

        await _repo.DeleteAsync(s, ct);
        return new(SubscriptionOutcome.NoContent);
    }

    public async Task<
        SubscriptionResult<IReadOnlyList<NotificationDeliveryDto>>
    > ListDeliveriesCursorAsync(
        Guid id,
        NotificationDeliveryStatus? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    )
    {
        if (await FindReadableAsync(id, ct) is null)
            return new(SubscriptionOutcome.NotFound);
        var rows = await _repo.ListDeliveriesCursorAsync(id, status, position, ct);
        return new(SubscriptionOutcome.Ok, rows.Select(ToDto).ToArray());
    }

    public async Task<SubscriptionResult<NotificationDeliveryPage>> ListDeliveriesAsync(
        Guid subscriptionId,
        NotificationDeliveryStatus? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        if (await FindReadableAsync(subscriptionId, ct) is null)
            return new(SubscriptionOutcome.NotFound);

        skip = Math.Max(0, skip);
        take = Math.Clamp(take, 1, 100);
        var (items, total) = await _repo.ListDeliveriesAsync(
            subscriptionId,
            status,
            skip,
            take,
            ct
        );
        return new(
            SubscriptionOutcome.Ok,
            new NotificationDeliveryPage(items.Select(ToDto).ToList(), total, skip, take)
        );
    }

    /// <summary>Gửi lại một hàng đã vào dead-letter (đưa về Pending, đếm lại số lần thử).</summary>
    public async Task<SubscriptionResult<NotificationDeliveryDto>> RedeliverAsync(
        Guid subscriptionId,
        Guid deliveryId,
        CancellationToken ct
    )
    {
        var s = await FindReadableAsync(subscriptionId, ct);
        if (s is null)
            return new(SubscriptionOutcome.NotFound);

        var denied = await CheckWriteAccessAsync<NotificationDeliveryDto>(
            s.ProjectId,
            ct,
            RequiredPermission(s.GetEventTypes())
        );
        if (denied is not null)
            return denied;

        var delivery = await _repo.GetDeliveryAsync(subscriptionId, deliveryId, ct);
        if (delivery is null)
            return new(SubscriptionOutcome.NotFound);
        if (delivery.Status != NotificationDeliveryStatus.DeadLetter)
            return new(
                SubscriptionOutcome.Conflict,
                Error: $"Only DeadLetter deliveries can be redelivered (current: {delivery.Status})."
            );

        delivery.Redeliver(_time.GetUtcNow().UtcDateTime);
        await _repo.SaveDeliveryAsync(delivery, ct);
        return new(SubscriptionOutcome.Ok, ToDto(delivery));
    }

    private async Task<NotificationSubscription?> FindReadableAsync(Guid id, CancellationToken ct)
    {
        var s = await _repo.GetAsync(id, ct);
        if (s is null)
            return null;
        if (s.ProjectId is null)
            return s;
        var readable = await ReadableProjectIdsAsync(ct);
        return readable.Contains(s.ProjectId.Value) ? s : null; // không có quyền đọc project → như không tồn tại
    }

    private async Task<HashSet<Guid>> ReadableProjectIdsAsync(CancellationToken ct) =>
        (await _access.GetAccessibleProjectIdsAsync(ProjectPermission.Read, ct)).ToHashSet();

    /// <summary>Quyền tạo/xoá: Run trên project đích, hoặc Run trên mọi project của tenant khi subscription cho cả tenant.</summary>
    private async Task<SubscriptionResult<T>?> CheckWriteAccessAsync<T>(
        Guid? projectId,
        CancellationToken ct,
        ProjectPermission permission = ProjectPermission.Run
    )
    {
        if (projectId is { } pid)
        {
            var access = await _access.CheckAsync(pid, permission, ct);
            return access.Outcome switch
            {
                ProjectAccessOutcome.Allowed => null,
                ProjectAccessOutcome.Forbidden => new(
                    SubscriptionOutcome.Forbidden,
                    Error: "Your role on this project does not allow managing notifications."
                ),
                _ => new(SubscriptionOutcome.NotFound),
            };
        }

        var all = await _projects.ListAsync(ct);
        var runnable = (await _access.GetAccessibleProjectIdsAsync(permission, ct)).ToHashSet();
        return all.All(p => runnable.Contains(p.Id))
            ? null
            : new(
                SubscriptionOutcome.Forbidden,
                Error: permission == ProjectPermission.Configure
                    ? "A tenant-wide cost subscription requires the owner role on every project; specify projectId instead."
                    : "A tenant-wide subscription requires the maintainer role on every project; specify projectId instead."
            );
    }

    private static ProjectPermission RequiredPermission(
        IEnumerable<NotificationEventType> eventTypes
    ) =>
        eventTypes.Contains(NotificationEventType.BudgetThresholdCrossed)
            ? ProjectPermission.Configure
            : ProjectPermission.Run;

    private static IReadOnlyList<NotificationEventType> ParseEventTypes(
        IReadOnlyList<string>? raw,
        List<string> errors
    )
    {
        if (raw is null || raw.Count == 0)
            return DefaultEventTypes;

        var result = new List<NotificationEventType>();
        foreach (var value in raw)
        {
            if (
                Enum.TryParse<NotificationEventType>(
                    value?.Trim(),
                    ignoreCase: true,
                    out var parsed
                )
                && Enum.IsDefined(parsed)
                && !int.TryParse(value, out _)
            )
                result.Add(parsed);
            else
                errors.Add(
                    $"Unknown event type '{value}'. Allowed: {string.Join(", ", Enum.GetNames<NotificationEventType>())}."
                );
        }
        return result.Distinct().ToList();
    }

    /// <summary>Secret 32 byte ngẫu nhiên, base64url, tiền tố <c>whsec_</c> để dễ nhận diện khi rò rỉ (gitleaks).</summary>
    private static string GenerateSecret() =>
        "whsec_"
        + Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static SubscriptionResult<T> Invalid<T>(IReadOnlyList<string> errors) =>
        new(SubscriptionOutcome.Invalid, Error: errors.FirstOrDefault(), Errors: errors);

    private static NotificationSubscriptionDto ToDto(NotificationSubscription s) =>
        new(
            s.Id,
            s.Kind.ToString(),
            s.UrlHost,
            s.GetEventTypes().Select(t => t.ToString()).ToList(),
            s.ProjectId,
            s.Name,
            s.CreatedUtc,
            s.CreatedBy
        );

    private static NotificationDeliveryDto ToDto(NotificationDelivery d) =>
        new(
            d.Id,
            d.EventId,
            d.EventType,
            d.Status.ToString(),
            d.Attempts,
            d.LastStatusCode,
            d.LastError,
            d.CreatedUtc,
            d.NextAttemptUtc,
            d.CompletedUtc,
            d.WorkRequestId
        );
}
