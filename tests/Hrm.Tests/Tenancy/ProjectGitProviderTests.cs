using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure;
using Hrm.Infrastructure.GitHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Tenancy;

public sealed class ProjectGitProviderTests
{
    [Fact]
    public void NormalInfrastructureRegistersProjectReviewerAndPublisherWithoutDispatchCommand()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] =
                        "Host=localhost;Database=hrm;Username=u;Password=p",
                }
            )
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(configuration);
        services.AddScoped<CliWorkRequestExecutor>();
        using var provider = services.BuildServiceProvider(validateScopes: true);
        using var scope = provider.CreateScope();
        Assert.IsType<CliPackageReviewer>(
            scope.ServiceProvider.GetRequiredService<IPackageReviewer>()
        );
        Assert.IsType<ReviewedWorkRequestPublisher>(
            scope.ServiceProvider.GetRequiredService<IWorkRequestPublisher>()
        );
        Assert.IsType<GitHubHost>(
            scope.ServiceProvider.GetRequiredService<IProjectGitHostResolver>().Resolve("github")
        );
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<CliWorkRequestExecutor>());
    }

    private sealed class Host : IGitHost
    {
        public Task<PullRequestInfo> PublishAsync(
            GitPublishRequest request,
            CancellationToken ct
        ) => throw new NotImplementedException();

        public Task<string> GetPullRequestStateAsync(
            string repo,
            int number,
            CancellationToken ct
        ) => throw new NotImplementedException();

        public Task AddCommentAsync(
            string repo,
            int number,
            string comment,
            CancellationToken ct
        ) => throw new NotImplementedException();
    }

    [Fact]
    public void ProviderNameSelectsTheRegisteredAdapterAndNeverSilentlyFallsBack()
    {
        var github = new Host();
        var gitlab = new Host();
        var azure = new Host();
        var resolver = new ProjectGitHostResolver(
            new[]
            {
                new GitHostRegistration("github", github),
                new GitHostRegistration("gitlab", gitlab),
                new GitHostRegistration("azuredevops", azure),
            }
        );
        Assert.Same(github, resolver.Resolve(null));
        Assert.Same(gitlab, resolver.Resolve("GitLab"));
        Assert.Same(azure, resolver.Resolve("azuredevops"));
        Assert.Throws<ProjectConfigurationException>(() => resolver.Resolve("unregistered"));
    }

    [Fact]
    public void DuplicateRegistrationsCannotProduceAmbiguousProviderSelection()
    {
        var resolver = new ProjectGitHostResolver(
            new[]
            {
                new GitHostRegistration("github", new Host()),
                new GitHostRegistration("GitHub", new Host()),
            }
        );
        Assert.Throws<ProjectConfigurationException>(() => resolver.Resolve("github"));
    }
}
