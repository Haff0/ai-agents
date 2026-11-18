using Hrm.Application.Abstractions.Audit;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Hrm.Api.Audit;

public static class AuditApiExtensions
{
    /// <summary>
    /// Nối audit vào API (plan 025): ghi 401/403 (cổng chính sách và vai trò trong project) và gán mã tương quan cho mỗi request.
    /// Dòng audit của hành động ghi do tầng Application tự tạo (cùng transaction), không phải filter ở đây.
    /// </summary>
    public static IServiceCollection AddAuditApi(this IServiceCollection services)
    {
        services.AddSingleton<AuditDenialThrottle>();
        services.AddSingleton<DeniedRequestAuditor>();
        services.AddSingleton<
            IAuthorizationMiddlewareResultHandler,
            AuditAuthorizationResultHandler
        >();
        services.Configure<MvcOptions>(o => o.Filters.Add<AuditForbiddenResultFilter>());
        return services;
    }

    /// <summary>Đặt sau <c>UseAuthentication</c>; gán <c>TraceIdentifier</c> làm mã tương quan của mọi dòng audit trong request.</summary>
    public static IApplicationBuilder UseAuditCorrelation(this IApplicationBuilder app) =>
        app.Use(
            (http, next) =>
            {
                if (http.RequestServices.GetService<AuditContext>() is { } audit)
                    audit.CorrelationId = http.TraceIdentifier;
                return next(http);
            }
        );
}
