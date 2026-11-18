using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Reviews;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Candidates;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Reviews;

internal sealed class ReviewTestRig : IDisposable
{
    public const string Url = "https://github.com/owner/repo";
    public const string Branch = "ai/review/pr";
    public TempDir Temp { get; } = new();
    public CandidateTestRig Pipeline { get; } = new();
    public ReviewHost Host { get; }
    public ServiceProvider Services { get; }
    public Guid RequestId { get; } = Guid.NewGuid();
    public string Repository { get; }
    public string Head { get; }

    public ReviewTestRig(
        bool approval = true,
        Dictionary<string, string?>? config = null,
        Action<IServiceCollection>? configure = null
    )
    {
        Repository = Temp.Sub("remote");
        Head = GitTestHelper.CreateRepo(Repository);
        GitTestHelper.Git(Repository, "branch", Branch);
        Host = new ReviewHost(Repository, Head);
        Host.Items.Add(
            new("inline:1", 1, "inline", "alice", "Please rename the helper", "src/a.cs", 1)
        );
        var values = new Dictionary<string, string?>
        {
            ["ReviewFollowUp:Enabled"] = "true",
            ["ReviewFollowUp:BotLogin"] = "hrm-bot",
            ["ReviewFollowUp:ModelClassification"] = "false",
            ["ReviewFollowUp:Repositories:0:TenantId"] = DefaultIds.TenantId.ToString(),
            ["ReviewFollowUp:Repositories:0:ProjectId"] = DefaultIds.ProjectId.ToString(),
            ["ReviewFollowUp:Repositories:0:RepositoryUrl"] = Url,
            ["Approval:Enabled"] = approval.ToString(),
            ["Approval:RequireDifferentApprover"] = "false",
        };
        foreach (var pair in config ?? [])
            values[pair.Key] = pair.Value;
        Services = Pipeline.Services(
            Temp.Sub("workspaces"),
            values,
            s =>
            {
                s.AddSingleton<IProjectGitHostResolver>(new HostResolver(Host));
                s.AddSingleton<IProjectPolicyProvider>(new Policies(approval));
                s.AddSingleton<IWorkspaceProvisioner>(sp => new MappedProvisioner(
                    ActivatorUtilities.CreateInstance<GitWorkspaceProvisioner>(sp),
                    Repository
                ));
                configure?.Invoke(s);
            }
        );
        Pipeline.Cli.Behavior = (request, _) =>
        {
            File.WriteAllText(Path.Combine(request.WorkDir, "src/a.cs"), "class Renamed {}\n");
            return Task.CompletedTask;
        };
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = new WorkRequest(
            RequestId,
            DefaultIds.TenantId,
            DefaultIds.ProjectId,
            "Review",
            "Existing completed request",
            Url,
            "main",
            null
        );
        work.MarkRunning();
        work.MarkCompleted("Original PR completed");
        work.SetPullRequest(Url + "/pull/12", 12, "open");
        db.WorkRequests.Add(work);
        db.SaveChanges();
    }

    public IServiceScope Scope(Guid? tenant = null)
    {
        var scope = Services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider, tenant);
        return scope;
    }

    public async Task ProcessAsync()
    {
        using var scope = Scope();
        await scope
            .ServiceProvider.GetRequiredService<ReviewFixProcessor>()
            .ProcessAsync(RequestId, default);
    }

    public async Task<ReviewRound> RoundAsync()
    {
        using var scope = Scope();
        return await scope
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .ReviewRounds.SingleAsync();
    }

    public async Task ApproveAsync()
    {
        var round = await RoundAsync();
        using var scope = Scope();
        var decision = await scope
            .ServiceProvider.GetRequiredService<IReviewRoundService>()
            .DecideAsync(
                RequestId,
                round.Id,
                round.SnapshotHash!,
                "maintainer",
                true,
                "test",
                default
            );
        Assert.Equal("Ok", decision.Outcome);
    }

    public void Dispose()
    {
        Services.Dispose();
        Temp.Dispose();
    }

    internal sealed class Policies(bool approval, bool network = false) : IProjectPolicyProvider
    {
        public Task<EffectiveProjectSettings> GetEffectiveAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(
                new EffectiveProjectSettings(
                    null,
                    null,
                    Hrm.Application.Abstractions.Routing.ModelTier.T4,
                    null,
                    null,
                    null,
                    null,
                    network,
                    approval,
                    true,
                    "github",
                    true
                )
            );
    }

    private sealed class MappedProvisioner(IWorkspaceProvisioner inner, string repo)
        : IWorkspaceProvisioner
    {
        public Task<Hrm.Application.Abstractions.Workspace.Workspace> ProvisionAsync(
            WorkspaceRequest request,
            CancellationToken ct
        ) => inner.ProvisionAsync(request with { RepoUrl = GitTestHelper.FileUrl(repo) }, ct);

        public Task CleanupAsync(
            Hrm.Application.Abstractions.Workspace.Workspace workspace,
            CancellationToken ct
        ) => inner.CleanupAsync(workspace, ct);
    }

    private sealed class HostResolver(IGitHost host) : IProjectGitHostResolver
    {
        public IGitHost Resolve(string? provider) => host;
    }
}

internal sealed class ReviewHost(string? repo, string head) : IGitHost
{
    public List<ReviewFeedback> Items { get; } = [];
    public HashSet<string> Denied { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ReviewBranchUpdate> Pushes { get; } = [];
    public Dictionary<string, string> Replies { get; } = [];
    public List<string> Reviewers { get; } = [];
    public bool ThrowAfterPush { get; set; }
    public string State { get; set; } = "open";
    public string Author { get; set; } = "hrm-bot";
    public bool Generated { get; set; } = true;
    public string SourceBranch { get; set; } = ReviewTestRig.Branch;
    public string HeadRepository { get; set; } = "owner/repo";
    public string Head =>
        repo is null
            ? head
            : GitTestHelper.Git(repo, "rev-parse", "refs/heads/" + ReviewTestRig.Branch).Trim();

    public Task<PullRequestReviewSnapshot> ReadReviewFeedbackAsync(
        string url,
        int number,
        CancellationToken ct
    ) =>
        Task.FromResult(
            new PullRequestReviewSnapshot(
                number,
                ReviewTestRig.Url + "/pull/12",
                State,
                Author,
                HeadRepository,
                SourceBranch,
                Head,
                "main",
                Generated,
                Items.ToArray()
            )
        );

    public Task<bool> CanWriteReviewAsync(string url, string actor, CancellationToken ct) =>
        Task.FromResult(!Denied.Contains(actor));

    public Task ReplyToReviewAsync(
        string url,
        int number,
        ReviewFeedback feedback,
        string body,
        string marker,
        CancellationToken ct
    )
    {
        Replies.TryAdd(marker, body);
        return Task.CompletedTask;
    }

    public Task RequestReviewAgainAsync(
        string url,
        int number,
        IReadOnlyList<string> reviewers,
        CancellationToken ct
    )
    {
        Reviewers.AddRange(reviewers);
        return Task.CompletedTask;
    }

    public Task UpdateReviewBranchAsync(ReviewBranchUpdate request, CancellationToken ct)
    {
        Assert.Equal(Head, request.ExpectedHeadSha);
        Assert.Equal(ReviewTestRig.Branch, request.HeadBranch);
        Assert.Equal(
            request.ExpectedHeadSha,
            GitTestHelper
                .Git(request.LocalRepositoryPath, "rev-parse", request.CommitSha + "^")
                .Trim()
        );
        GitTestHelper.Git(
            request.LocalRepositoryPath,
            "push",
            "origin",
            request.CommitSha + ":refs/heads/" + request.HeadBranch
        );
        Pushes.Add(request);
        if (ThrowAfterPush)
        {
            ThrowAfterPush = false;
            throw new IOException("Acknowledgement lost");
        }
        return Task.CompletedTask;
    }

    public Task<PullRequestInfo> PublishAsync(GitPublishRequest r, CancellationToken ct) =>
        throw new NotSupportedException("Follow-up must not create a PR.");

    public Task<string> GetPullRequestStateAsync(string url, int number, CancellationToken ct) =>
        Task.FromResult(State);

    public Task AddCommentAsync(string url, int number, string comment, CancellationToken ct) =>
        throw new NotSupportedException("Use durable replies.");
}
