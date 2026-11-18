using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Messaging;
using Hrm.Infrastructure.Messaging.DeadLetter;
using Hrm.Infrastructure.Messaging.Inbox;
using Hrm.Infrastructure.Messaging.Outbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Infrastructure.Messaging;

public enum MessagingProvider
{
    RabbitMq,
    InMemory,
}

public static class MessagingServiceCollectionExtensions
{
    public const string ProviderKey = "Messaging:Provider";

    /// <summary>
    /// Chọn nhà cung cấp bus theo cấu hình: <c>Messaging:Provider</c> (<c>RabbitMq</c> | <c>InMemory</c>);
    /// khi không đặt thì có <c>Rabbit:Host</c> → RabbitMQ thật, không có → InMemory (chỉ dev/test).
    /// </summary>
    public static MessagingProvider ResolveProvider(IConfiguration configuration)
    {
        var explicitValue = configuration[ProviderKey];
        if (!string.IsNullOrWhiteSpace(explicitValue))
        {
            return Enum.TryParse<MessagingProvider>(
                explicitValue.Trim(),
                ignoreCase: true,
                out var parsed
            )
                ? parsed
                : throw new InvalidOperationException(
                    $"{ProviderKey}='{explicitValue}' không hợp lệ (RabbitMq hoặc InMemory)."
                );
        }

        return string.IsNullOrWhiteSpace(configuration["Rabbit:Host"])
            ? MessagingProvider.InMemory
            : MessagingProvider.RabbitMq;
    }

    public static IServiceCollection AddMessaging(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services.AddSingleton(RabbitOptions.From(configuration));

        if (ResolveProvider(configuration) == MessagingProvider.RabbitMq)
        {
            services.AddSingleton<RabbitMqEventBus>();
            services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<RabbitMqEventBus>());
            services.AddSingleton<IMessagePublisher>(sp =>
                sp.GetRequiredService<RabbitMqEventBus>()
            );
            services.AddSingleton<IDeadLetterQueue, RabbitDeadLetterQueue>();
        }
        else
        {
            services.AddSingleton<InMemoryEventBus>();
            services.AddSingleton<IEventBus>(sp => sp.GetRequiredService<InMemoryEventBus>());
            services.AddSingleton<IMessagePublisher>(sp =>
                sp.GetRequiredService<InMemoryEventBus>()
            );
            services.AddSingleton<InMemoryDeadLetterQueue>();
            services.AddSingleton<IDeadLetterQueue>(sp =>
                sp.GetRequiredService<InMemoryDeadLetterQueue>()
            );
        }

        // Inbox: consumer bỏ qua message đã xử lý (MessageId + tên consumer).
        services.AddScoped<EfInbox>();
        services.AddScoped<IInbox>(sp => sp.GetRequiredService<EfInbox>());

        // Outbox: handler ghi sự kiện cùng transaction với dữ liệu; dispatcher nền gửi lên broker (API và Worker đều chạy được).
        var outbox = OutboxOptions.From(configuration);
        services.AddSingleton(outbox);
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IEventOutbox, EfEventOutbox>();
        services.AddScoped<OutboxProcessor>();
        if (outbox.Enabled)
            services.AddHostedService<OutboxDispatcher>();

        return services;
    }
}
