using System.Text.Json;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Approvals;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Repositories;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Candidates;
using Hrm.Tests.Reviews;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Tests.MultiRepo;

internal sealed class MultiRepoTestRig : IDisposable
{
    public TempDir Temp { get; } = new();
    public CandidateTestRig Pipeline { get; } = new();
    public Dictionary<string, string> Origins { get; } = [];
    public List<string> Events { get; } = [];
    public FakeAccess Access { get; }
    public MappedProvisioner Workspaces { get; private set; } = null!;
    public ProbeVerifier Integration { get; } = new();
    public ServiceProvider Services { get; }
    public Guid Id { get; } = Guid.NewGuid();
    public RepoTarget[] Targets { get; }

    public static string Url(string alias) => "https://github.com/acme/" + alias;

    public MultiRepoTestRig(
        bool approval = false,
        bool readOnly = false,
        string? mode = null,
        string[]? integration = null,
        string? declaration = null
    )
    {
        Targets =
        [
            new("contracts", Url("contracts"), "main", readOnly ? "readonly" : "dependent"),
            new("service", Url("service"), "main", "primary", ["contracts"]),
        ];
        var config = new Dictionary<string, string?>
        {
            ["MultiRepo:Enabled"] = "true",
            ["Approval:Enabled"] = approval.ToString(),
            ["Approval:RequireDifferentApprover"] = "false",
        };
        for (var i = 0; i < Targets.Length; i++)
        {
            var target = Targets[i];
            var origin = Temp.Sub(target.Alias);
            GitTestHelper.CreateRepo(origin);
            File.WriteAllText(Path.Combine(origin, target.Alias + "-only.txt"), target.Alias);
            File.WriteAllText(Path.Combine(origin, "src/a.cs"), "public interface IOriginal {}\n");
            if (declaration is not null)
            {
                Directory.CreateDirectory(Path.Combine(origin, ".ai"));
                File.WriteAllText(Path.Combine(origin, ".ai/verify.json"), declaration);
            }
            GitTestHelper.Git(origin, "add", "-A");
            GitTestHelper.Git(origin, "commit", "-m", "fixture");
            Origins[target.RepoUrl] = origin;
            config[$"MultiRepo:Repositories:{i}:TenantId"] = DefaultIds.TenantId.ToString();
            config[$"MultiRepo:Repositories:{i}:ProjectId"] = DefaultIds.ProjectId.ToString();
            config[$"MultiRepo:Repositories:{i}:RepoUrl"] = target.RepoUrl;
            config[$"MultiRepo:Repositories:{i}:TokenVariable"] =
                "HRM_" + target.Alias.ToUpperInvariant() + "_TOKEN";
        }
        Access = new(Events);
        Services = Pipeline.Services(
            Temp.Sub("workspaces"),
            config,
            s =>
            {
                s.AddSingleton<IMultiRepoAccess>(Access);
                s.AddSingleton<IProjectPolicyProvider>(new ReviewTestRig.Policies(approval));
                s.AddSingleton<IIntegrationVerifier>(Integration);
                s.AddSingleton<IWorkspaceProvisioner>(sp =>
                    Workspaces = new(
                        ActivatorUtilities.CreateInstance<GitWorkspaceProvisioner>(sp),
                        Origins
                    )
                );
            }
        );
        Pipeline.Cli.Behavior = (request, _) =>
        {
            var alias = RepoInvocationContext.Current!.Alias;
            Events.Add("AI:" + alias);
            Assert.True(File.Exists(Path.Combine(request.WorkDir, alias + "-only.txt")));
            Assert.False(
                File.Exists(
                    Path.Combine(
                        request.WorkDir,
                        (alias == "service" ? "contracts" : "service") + "-only.txt"
                    )
                )
            );
            File.WriteAllText(
                Path.Combine(request.WorkDir, "src/a.cs"),
                "public interface I" + alias + " { }\n"
            );
            return Task.CompletedTask;
        };
        using var scope = Scope();
        var request = new WorkRequest(
            Id,
            DefaultIds.TenantId,
            DefaultIds.ProjectId,
            "Update contract and consumer",
            "Implement the public contract and consumer",
            Url("service"),
            "main",
            mode
        );
        request.SetRepositories(
            JsonSerializer.Serialize(Targets),
            JsonSerializer.Serialize(integration ?? [])
        );
        scope
            .ServiceProvider.GetRequiredService<IWorkRepository>()
            .AddAsync(request, default)
            .GetAwaiter()
            .GetResult();
    }

    public IServiceScope Scope(Guid? tenant = null)
    {
        var scope = Services.CreateScope();
        CandidateTestRig.Tenant(scope.ServiceProvider, tenant);
        return scope;
    }

    public async Task<string> ExecuteAsync(CancellationToken ct = default)
    {
        using var scope = Scope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var parent = await db.WorkRequests.SingleAsync(w => w.Id == Id, ct);
        if (parent.Status == WorkRequestStatus.Queued)
        {
            parent.MarkRunning();
            await db.SaveChangesAsync(ct);
        }
        return await scope
            .ServiceProvider.GetRequiredService<IMultiRepoPipeline>()
            .ExecuteAsync(parent, ct);
    }

    public async Task ApproveAsync()
    {
        using var scope = Scope();
        var approvals = scope.ServiceProvider.GetRequiredService<IApprovalService>();
        var pending = (await approvals.GetLatestAsync(Id, default))!;
        Assert.Equal(
            ApprovalOperationOutcome.Ok,
            (
                await approvals.DecideAsync(
                    Id,
                    pending.SnapshotHash,
                    true,
                    "maintainer",
                    null,
                    "test",
                    default
                )
            ).Outcome
        );
    }

    public async Task<WorkRequestRepo[]> RowsAsync()
    {
        using var scope = Scope();
        return await scope
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .WorkRequestRepos.OrderBy(r => r.Alias)
            .ToArrayAsync();
    }

    public void Dispose()
    {
        Services.Dispose();
        Temp.Dispose();
    }

    internal sealed class MappedProvisioner(
        IWorkspaceProvisioner inner,
        Dictionary<string, string> origins
    ) : IWorkspaceProvisioner
    {
        public HashSet<string> Live { get; } = [];
        public List<WorkspaceRequest> Requests { get; } = [];

        public async Task<AppWorkspace> ProvisionAsync(
            WorkspaceRequest request,
            CancellationToken ct
        )
        {
            Requests.Add(request);
            var workspace = await inner.ProvisionAsync(
                request with
                {
                    RepoUrl = GitTestHelper.FileUrl(origins[request.RepoUrl!]),
                },
                ct
            );
            Live.Add(workspace.Path);
            return workspace;
        }

        public async Task CleanupAsync(AppWorkspace workspace, CancellationToken ct)
        {
            await inner.CleanupAsync(workspace, ct);
            Live.Remove(workspace.Path);
        }
    }

    internal sealed class FakeAccess(List<string> events) : IMultiRepoAccess, IGitHost
    {
        public List<GitPublishRequest> Publications { get; } = [];
        public Dictionary<string, string> Bodies { get; } = [];
        public Dictionary<string, string> States { get; } = [];
        public string? Deny { get; set; }
        public string? FailPublishOnce { get; set; }

        public RepoBinding Resolve(Guid tenant, Guid project, string repoUrl) =>
            new()
            {
                TenantId = tenant,
                ProjectId = project,
                RepoUrl = repoUrl,
                TokenVariable = "FAKE_" + repoUrl.Split('/').Last().ToUpperInvariant(),
            };

        public IDisposable Enter(
            Guid tenant,
            Guid project,
            string repoUrl,
            bool readOnly = false
        ) => new Empty();

        public IGitHost Host(Guid tenant, Guid project, string repoUrl) => this;

        public Task EnsureRepositoryAccessAsync(string repoUrl, bool write, CancellationToken ct)
        {
            events.Add("access:" + repoUrl.Split('/').Last());
            if (repoUrl == Deny)
                throw new IOException("denied fake repository");
            return Task.CompletedTask;
        }

        public Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (request.RepositoryUrl == FailPublishOnce)
            {
                FailPublishOnce = null;
                throw new IOException("publication interrupted");
            }
            GitHostPolicy.ValidatePublish(request);
            var head = GitTestHelper
                .Git(request.LocalRepositoryPath, "rev-parse", "refs/heads/" + request.SourceBranch)
                .Trim();
            Assert.Equal(40, head.Length);
            if (Publications.All(p => p.RepositoryUrl != request.RepositoryUrl))
                Publications.Add(request);
            Bodies[request.RepositoryUrl] = request.Body;
            States.TryAdd(request.RepositoryUrl, "open");
            return Task.FromResult(
                new PullRequestInfo(
                    request.RepositoryUrl + "/pull/42",
                    42,
                    States[request.RepositoryUrl],
                    true
                )
            );
        }

        public Task UpdateLinkedPullRequestsAsync(
            string url,
            int number,
            string body,
            CancellationToken ct
        )
        {
            Bodies[url] = body;
            return Task.CompletedTask;
        }

        public Task<string> GetPullRequestStateAsync(
            string url,
            int number,
            CancellationToken ct
        ) => Task.FromResult(States[url]);

        public Task AddCommentAsync(string url, int number, string comment, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected comment");

        private sealed class Empty : IDisposable
        {
            public void Dispose() { }
        }
    }

    internal sealed class ProbeVerifier : IIntegrationVerifier
    {
        public sealed record VerificationCall(
            string Path,
            IReadOnlyList<string> Commands,
            RepoVerificationPolicy? Policy
        );

        public List<VerificationCall> Calls { get; } = [];
        public bool Fail { get; set; }
        public bool Mutate { get; set; }

        public Task<IntegrationVerification> VerifyAsync(
            string workDir,
            IReadOnlyList<string> commands,
            TimeSpan timeout,
            CancellationToken ct
        )
        {
            var policy = RepoVerificationContext.Current;
            Calls.Add(new(workDir, commands, policy));
            if (Mutate && policy?.ReadOnlyMounts.Count > 0)
                File.AppendAllText(Path.Combine(workDir, "src/a.cs"), "// unreviewed\n");
            return Task.FromResult(new IntegrationVerification(!Fail, "fake verification"));
        }
    }
}
