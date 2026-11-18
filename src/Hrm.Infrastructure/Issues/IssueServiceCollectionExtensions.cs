using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Notifications;
using Hrm.Infrastructure.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Hrm.Infrastructure.Issues;

public static class IssueServiceCollectionExtensions
{
    public static IServiceCollection AddIssueIntake(this IServiceCollection services)
    {
        services.AddSingleton(sp =>
        {
            var policy = new IntakePolicy();
            sp.GetRequiredService<IConfiguration>().GetSection(IntakePolicy.SectionName).Bind(policy);
            return new IssueRegistry(policy);
        });
        services.AddHostedService<IssueIntakeStartupCheck>();
        services.AddSingleton<IssueTrackerClient>();
        services.AddHttpClient(IssueTrackerClient.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => OutboundConnectGuard.CreateHandler(
                sp.GetRequiredService<OutboundConnectGuard>(), new NotificationOptions { RequestTimeoutSeconds = 20 }));
        services.AddSingleton<IIssueSource, GitHubIssueSource>();
        services.AddSingleton<IIssueSource, JiraIssueSource>();
        services.AddSingleton<IIssueReporter, GitHubIssueReporter>();
        services.AddSingleton<IIssueReporter, JiraIssueReporter>();
        services.AddScoped<IIssueInbox, EfIssueInbox>();
        services.AddScoped<IExternalIssueReceipts, EfExternalIssueReceipts>();
        services.AddScoped<IIssueReportOutbox, EfIssueReportOutbox>();
        services.AddScoped<IssueIntakeProcessor>();
        return services;
    }
    public static IServiceCollection AddIssueIntakeDispatcher(this IServiceCollection services) => services.AddHostedService<IssueIntakeDispatcher>();
}

internal sealed class IssueIntakeStartupCheck(IssueRegistry registry, INotificationSecretProtector protector) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (registry.Policy.Enabled && (!protector.IsConfigured || registry.Policy.Connections.Count == 0))
            throw new InvalidOperationException("Issue intake requires connections and Notifications:SecretKey for encrypted queue storage.");
        return Task.CompletedTask;
    }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
