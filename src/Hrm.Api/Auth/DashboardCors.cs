using Microsoft.AspNetCore.Cors.Infrastructure;

namespace Hrm.Api.Auth;

/// <summary>
/// CORS cho web dashboard (plan 009) khi dashboard ở origin khác API. Mặc định <c>Cors:AllowedOrigins</c> rỗng: không
/// origin nào được phép (dashboard đi qua nginx cùng origin thì không cần CORS). Chỉ nhận origin http(s) tuyệt đối,
/// không path/query; <c>*</c> bị từ chối. Không bật credentials: API xác thực bằng header <c>X-Api-Key</c>, không cookie.
/// </summary>
public static class DashboardCors
{
    public const string PolicyName = "dashboard";
    public const string SectionName = "Cors:AllowedOrigins";

    private static readonly string[] Headers =
    [
        ApiKeyAuthenticationHandler.HeaderName,
        "Authorization",
        Hrm.Api.Tenancy.ProjectScopeResolver.HeaderName,
        "X-Hrm-Contract-Version",
        "Idempotency-Key",
        "Content-Type",
        "Accept",
        "Last-Event-ID",
    ];

    private static readonly string[] Exposed =
    [
        "Retry-After",
        "Deprecation",
        "Sunset",
        "Link",
        Hrm.Api.Tenancy.ProjectScopeResolver.HeaderName,
        Hrm.Api.Tenancy.ProjectScopeResolver.WarningHeaderName,
    ];

    public static IServiceCollection AddDashboardCors(this IServiceCollection services)
    {
        services.AddCors();
        // Đọc cấu hình lazy (như health checks) để mọi nguồn cấu hình thêm sau, kể cả test host, đều có hiệu lực;
        // ValidateOnStart làm origin sai dừng app ngay khi khởi động thay vì ở request đầu tiên.
        services
            .AddOptions<CorsOptions>()
            .Configure<IConfiguration>(
                (options, configuration) =>
                {
                    var origins = Parse(
                        configuration.GetSection(SectionName).Get<string[]>() ?? []
                    );
                    options.AddPolicy(
                        PolicyName,
                        policy =>
                            policy
                                .WithOrigins(origins)
                                .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                                .WithHeaders(Headers)
                                .WithExposedHeaders(Exposed)
                                .SetPreflightMaxAge(TimeSpan.FromMinutes(10))
                    );
                }
            )
            .ValidateOnStart();
        return services;
    }

    /// <summary>Chuẩn hoá thành <c>scheme://host[:port]</c>; ném lỗi với giá trị không phải origin hợp lệ.</summary>
    public static string[] Parse(IEnumerable<string> configured) =>
        configured
            .Where(o => !string.IsNullOrWhiteSpace(o))
            .Select(o =>
            {
                var raw = o.Trim();
                if (
                    !Uri.TryCreate(raw, UriKind.Absolute, out var uri)
                    || uri.Scheme is not ("http" or "https")
                    || uri.AbsolutePath != "/"
                    || uri.Query.Length > 0
                    || uri.Fragment.Length > 0
                    || uri.UserInfo.Length > 0
                )
                    throw new InvalidOperationException(
                        $"{SectionName} contains '{raw}', which is not an http(s) origin (scheme://host[:port])."
                    );
                return uri.GetLeftPart(UriPartial.Authority);
            })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
