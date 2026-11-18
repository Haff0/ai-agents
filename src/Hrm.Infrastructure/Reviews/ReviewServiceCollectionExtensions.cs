using ConnectAI.Abstractions;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Reviews;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Reviews;

public static class ReviewServiceCollectionExtensions
{
    public static IServiceCollection AddReviewFollowUp(
        this IServiceCollection services,
        IConfiguration configuration
    )
    {
        services
            .AddOptions<FollowUpPolicy>()
            .Bind(configuration.GetSection(FollowUpPolicy.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IValidateOptions<FollowUpPolicy>, ReviewPolicyValidator>()
        );
        services.TryAddScoped<ReviewRoundStore>();
        services.TryAddScoped<IReviewRoundService>(sp => sp.GetRequiredService<ReviewRoundStore>());
        services.TryAddScoped<IReviewRoundBudgetReader>(sp =>
            sp.GetRequiredService<ReviewRoundStore>()
        );
        services.TryAddScoped<IReviewFeedbackCollector, ReviewFeedbackCollector>();
        services.TryAddScoped<IReviewCommentClassifier, ReviewCommentClassifier>();
        services.TryAddScoped<IReviewCommentModel, ReviewCommentModel>();
        services.TryAddScoped<IPackageExecutor, PackageExecutor>();
        services.TryAddScoped<ReviewDiffWorkspace>();
        services.TryAddScoped<ReviewFixProcessor>();
        services.AddScoped<IRetentionTarget, ReviewRetentionTarget>();
        return services;
    }

    public static IServiceCollection AddReviewFollowUpWorker(this IServiceCollection services) =>
        services.AddHostedService<ReviewFollowUpHostedService>();
}

public sealed class ReviewPolicyValidator(
    IOptions<CostOptions> costs,
    IOptions<AiConnectionsOptions> connections
) : IValidateOptions<FollowUpPolicy>
{
    public ValidateOptionsResult Validate(string? name, FollowUpPolicy options)
    {
        try
        {
            options.Validate();
            if (options.Enabled && !costs.Value.Enabled)
                return ValidateOptionsResult.Fail("Review follow-up requires Cost:Enabled=true.");
            if (
                options.Enabled
                && options.ModelClassification
                && (
                    options.ClassifierConnection is not { } key
                    || !connections.Value.Connections.TryGetValue(key, out var connection)
                    || connection.Kind != AiConnectionKind.Http
                )
            )
                return ValidateOptionsResult.Fail(
                    "Review follow-up classifier must reference a named HTTP connection."
                );
            return ValidateOptionsResult.Success;
        }
        catch (ArgumentException)
        {
            return ValidateOptionsResult.Fail(
                "Invalid bounded ReviewFollowUp policy/repository bindings."
            );
        }
    }
}
