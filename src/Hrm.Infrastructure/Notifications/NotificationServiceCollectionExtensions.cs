using Hrm.Application.Abstractions.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Notifications;

public static class NotificationServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký thông báo gửi ra ngoài (plan 020): cấu hình (mục <c>Notifications</c>), mã hoá secret, chính sách chống SSRF,
    /// repository, outbox ghi cùng transaction và sender HTTP. Dùng chung cho API và Worker;
    /// dispatcher nền chỉ chạy ở nơi gọi <see cref="AddNotificationDispatcher"/> (Worker).
    /// </summary>
    public static IServiceCollection AddNotifications(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        // Đọc cấu hình lúc phân giải (không phải lúc đăng ký) để nguồn cấu hình thêm sau (host test, user-secrets) vẫn có hiệu lực.
        services.AddSingleton(sp =>
        {
            var options = new NotificationOptions();
            sp.GetRequiredService<IConfiguration>()
                .GetSection(NotificationOptions.SectionName)
                .Bind(options);
            return options;
        });
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<IHostResolver, SystemHostResolver>();
        services.AddSingleton<INotificationSecretProtector, AesGcmNotificationSecretProtector>();
        services.AddSingleton(sp => new OutboundUrlPolicy(
            sp.GetRequiredService<NotificationOptions>(),
            sp.GetRequiredService<IHostResolver>()
        ));
        services.AddSingleton(sp => new OutboundConnectGuard(
            sp.GetRequiredService<IHostResolver>()
        ));

        // Client riêng cho thông báo: kết nối qua OutboundConnectGuard (chặn IP không công khai), không redirect, không proxy.
        services
            .AddHttpClient(
                HttpNotificationSender.HttpClientName,
                c => c.Timeout = Timeout.InfiniteTimeSpan
            )
            .ConfigurePrimaryHttpMessageHandler(sp =>
                OutboundConnectGuard.CreateHandler(
                    sp.GetRequiredService<OutboundConnectGuard>(),
                    sp.GetRequiredService<NotificationOptions>()
                )
            );

        services.AddScoped<
            INotificationSubscriptionRepository,
            NotificationSubscriptionRepository
        >();
        services.AddScoped<INotificationOutbox, EfNotificationOutbox>();
        services.AddScoped<INotificationSender, HttpNotificationSender>();
        services.AddScoped<NotificationProcessor>();
        return services;
    }

    /// <summary>Chạy dispatcher gửi thông báo trong tiến trình này (gọi từ Worker). Tắt được bằng <c>Notifications:DispatcherEnabled=false</c>.</summary>
    public static IServiceCollection AddNotificationDispatcher(this IServiceCollection services) =>
        services.AddHostedService<NotificationDispatcher>();
}
