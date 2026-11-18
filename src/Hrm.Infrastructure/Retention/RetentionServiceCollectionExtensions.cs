using Hrm.Application.Abstractions.Retention;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Retention;

/// <summary>Từ chối khởi động khi <c>Retention</c> sai (số âm, lô ngoài khoảng...) thay vì lặng lẽ dọn theo giá trị vô nghĩa.</summary>
public sealed class RetentionOptionsValidator : IValidateOptions<RetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, RetentionOptions options)
    {
        var errors = options.Validate();
        return errors.Count == 0
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail(errors);
    }
}

public static class RetentionServiceCollectionExtensions
{
    /// <summary>
    /// Đăng ký chính sách lưu giữ (mục <c>Retention</c>, kiểm tra khi khởi động) và bộ dọn. Dùng chung cho API và Worker để cả hai
    /// cùng từ chối cấu hình sai; chỉ Worker chạy job nền (<c>RetentionCleanupService</c>).
    /// </summary>
    public static IServiceCollection AddRetention(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<RetentionOptions>()
            .Bind(configuration.GetSection(RetentionOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<
                IValidateOptions<RetentionOptions>,
                RetentionOptionsValidator
            >()
        );
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IRetentionCleaner, RetentionCleaner>();
        return services;
    }
}
