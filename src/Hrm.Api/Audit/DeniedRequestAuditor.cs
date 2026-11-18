using System.Security.Claims;
using Hrm.Api.Auth;
using Hrm.Application.Abstractions.Audit;
using Hrm.Domain.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;

namespace Hrm.Api.Audit;

/// <summary>
/// Ghi <see cref="AuditActions.AuthDenied"/> cho request bị từ chối (plan 025): 401 chưa/sai xác thực, 403 do thiếu scope
/// (cổng chính sách) hoặc do vai trò trong project (controller trả 403). Chỉ ghi ID và tham chiếu: KHÔNG ghi giá trị API key,
/// header, query string hay body; địa chỉ IP chỉ dùng để giới hạn tần suất, không lưu.
/// </summary>
public sealed class DeniedRequestAuditor
{
    public const string ReasonUnauthenticated = "unauthenticated";
    public const string ReasonInsufficientScope = "insufficient_scope";
    public const string ReasonRole = "role";

    private static readonly string[] TargetRouteKeys = { "id", "messageId" };

    private readonly AuditDenialThrottle _throttle;
    private readonly ILogger<DeniedRequestAuditor> _logger;
    private readonly BearerRequestClassifier _bearer;

    public DeniedRequestAuditor(
        AuditDenialThrottle throttle,
        ILogger<DeniedRequestAuditor> logger,
        BearerRequestClassifier bearer
    )
    {
        _throttle = throttle;
        _logger = logger;
        _bearer = bearer;
    }

    /// <summary>Không bao giờ ném: audit không được làm đổi phản hồi 401/403 của request.</summary>
    public async Task RecordAsync(HttpContext http, string reason, int status)
    {
        try
        {
            var audit = http.RequestServices.GetService<IAuditLog>();
            if (audit is null)
                return;

            var user = http.User;
            var authenticated = user.Identity?.IsAuthenticated == true;

            // Bearer 403 cũng dùng IP budget để đổi token không khuếch đại số dòng audit.
            if (
                (!authenticated || _bearer.IsBearerSelected(http))
                && !_throttle.TryAcquire(http.Connection.RemoteIpAddress?.ToString() ?? "unknown")
            )
                return;

            var descriptor = http.GetEndpoint()?.Metadata.GetMetadata<ControllerActionDescriptor>();
            var routeValues = http.Request.RouteValues;

            await audit.RecordAsync(
                new AuditRecord(
                    AuditActions.AuthDenied,
                    TargetTypeOf(descriptor?.ControllerName),
                    TargetIdOf(routeValues),
                    AuditOutcome.Denied,
                    DenialMetadata(http, reason, status),
                    TenantId: authenticated ? TenantOf(user) : Guid.Empty,
                    Actor: authenticated
                        ? new AuditActor(
                            AuditActorTypes.ApiKey,
                            user.FindFirstValue(ClaimTypes.Name) ?? "unknown"
                        )
                        : AuditActor.Anonymous,
                    CorrelationId: http.TraceIdentifier
                ),
                CancellationToken.None
            );
        }
        catch (Exception)
        {
            _logger.LogWarning("Không ghi được audit auth.denied (status {Status}).", status);
        }
    }

    private static Guid TenantOf(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ApiKeyAuthenticationHandler.TenantClaim), out var t)
        && t != Guid.Empty
            ? t
            : Guid.Empty;

    /// <summary>Chỉ ID và tham chiếu route; không ghi header, query string hay body.</summary>
    private static Dictionary<string, object?> DenialMetadata(
        HttpContext http,
        string reason,
        int status
    )
    {
        var endpoint = http.GetEndpoint();
        var descriptor = endpoint?.Metadata.GetMetadata<ControllerActionDescriptor>();
        return new Dictionary<string, object?>
        {
            ["reason"] = reason,
            ["status"] = status,
            ["method"] = http.Request.Method,
            ["route"] = (endpoint as RouteEndpoint)?.RoutePattern.RawText,
            ["attempted"] = descriptor is null
                ? null
                : $"{descriptor.ControllerName}.{descriptor.ActionName}",
            ["requiredScope"] = RequiredScopes(endpoint),
            ["projectId"] = http.Request.RouteValues.TryGetValue("projectId", out var p)
                ? p?.ToString()
                : null,
        };
    }

    private static string? RequiredScopes(Endpoint? endpoint)
    {
        var policies = endpoint
            ?.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Select(a => a.Policy)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct()
            .ToArray();
        return policies is { Length: > 0 } ? string.Join(",", policies) : null;
    }

    private static string TargetTypeOf(string? controller) =>
        controller switch
        {
            "WorkRequests" => AuditTargetTypes.WorkRequest,
            "Projects" => AuditTargetTypes.Project,
            "AdminDlq" => AuditTargetTypes.DlqMessage,
            null => AuditTargetTypes.Endpoint,
            _ => controller.ToLowerInvariant(),
        };

    private static string? TargetIdOf(RouteValueDictionary routeValues)
    {
        foreach (var key in TargetRouteKeys)
            if (routeValues.TryGetValue(key, out var value) && value is not null)
                return value.ToString();
        return null;
    }
}
