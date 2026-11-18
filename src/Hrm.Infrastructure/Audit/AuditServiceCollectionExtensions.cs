using Hrm.Application.Abstractions.Audit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Audit;

public static class AuditServiceCollectionExtensions
{
    /// <summary>Đăng ký nhật ký audit (plan 025), dùng chung cho API và Worker. Cấu hình ở mục <c>Audit</c>.</summary>
    public static IServiceCollection AddAuditLog(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        var options = new AuditOptions();
        configuration.GetSection(AuditOptions.SectionName).Bind(options);

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<AuditContext>();
        services.AddScoped<IAuditLog, EfAuditLog>();
        services.AddSingleton<IAuditRetention, EfAuditRetention>();
        return services;
    }
}
