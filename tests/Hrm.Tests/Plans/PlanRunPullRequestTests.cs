using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Domain.Plans;
using Hrm.Infrastructure.Plans;
using Hrm.Tests.Tenancy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 13: một PR duy nhất từ nhánh tích hợp, chỉ khi mọi thứ xanh, không ghi vào nhánh gốc.</summary>
public sealed partial class PlanRunExecutorTests
{
    /// <summary>Host Git giả: ghi lại yêu cầu, có thể được lập trình để lỗi, không bao giờ chạm mạng.</summary>
    public sealed class FakeGitHost : IGitHost
    {
        public ConcurrentQueue<GitPublishRequest> Published { get; } = new();
        public int FailTimes { get; set; }
        public bool DenyAccess { get; set; }

        public Task EnsureRepositoryAccessAsync(string repoUrl, bool write, CancellationToken ct) =>
            DenyAccess ? throw new HttpRequestException("no access") : Task.CompletedTask;

        public Task<PullRequestInfo> PublishAsync(GitPublishRequest request, CancellationToken ct)
        {
            if (FailTimes > 0)
            {
                FailTimes--;
                throw new HttpRequestException("git host down");
            }
            Published.Enqueue(request);
            return Task.FromResult(
                new PullRequestInfo("https://example.com/pr/1", 1, "open", true)
            );
        }

        public Task<string> GetPullRequestStateAsync(
            string repositoryUrl,
            int number,
            CancellationToken ct
        ) => Task.FromResult("open");

        public Task AddCommentAsync(
            string repositoryUrl,
            int number,
            string comment,
            CancellationToken ct
        ) => Task.CompletedTask;
    }

    private sealed class HostFactory : TenancyApiFactory
    {
        public FakeGitHost Git { get; } = new();
        public FakeGitHost ApiGit { get; } = new();
        public bool DenyApiRepo { get; set; }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureServices(s =>
            {
                s.AddSingleton<IGitHost>(Git);
                s.AddSingleton<IMultiRepoAccess>(new FakeMultiRepo(this));
            });
        }
    }

    [Fact]
    public async Task A_green_run_opens_exactly_one_pr_from_the_integration_branch()
    {
        var id = await ApprovedRunAsync();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(new()), default)
        );

        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.Completed, run.State);
        Assert.Equal("https://example.com/pr/1", run.PullRequestUrl);
        var pr = Assert.Single(_factory.Git.Published);
        Assert.Equal("integration/910-chain", pr.SourceBranch); // không bao giờ là nhánh gốc
        Assert.Equal("main", pr.TargetBranch);
        Assert.Equal("/repo", pr.LocalRepositoryPath);
        Assert.Contains("910-01", pr.Body);
        Assert.Contains("Not verified", pr.Body);

        // Chạy lại (Worker khởi động lại) không mở thêm PR.
        Assert.False(
            await Executor()
                .ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(new()), default)
        );
        Assert.Single(_factory.Git.Published);
    }

    [Fact]
    public async Task Without_a_green_run_no_pr_is_opened()
    {
        var id = await ApprovedRunAsync();
        await Executor()
            .ExecuteAsync(
                TenantA,
                id,
                "w1",
                _ => new SchedulerEngine(new(), null, ["910-02"]),
                default
            );
        Assert.Empty(_factory.Git.Published);
        Assert.Null((await RunAsync(id)).PullRequestUrl);
        Assert.NotEqual(PlanRunState.Completed, (await RunAsync(id)).State);
    }

    [Fact]
    public async Task A_failing_git_host_keeps_the_run_integrating_and_the_next_pass_finishes_it()
    {
        _factory.Git.FailTimes = 1;
        var id = await ApprovedRunAsync();
        await Executor().ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(new()), default);

        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.Integrating, run.State);
        Assert.Null(run.LeaseOwner);
        Assert.Empty(_factory.Git.Published);

        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(new()), default)
        );
        Assert.Equal(PlanRunState.Completed, (await RunAsync(id)).State);
        Assert.Single(_factory.Git.Published);
        var kinds = await InDbAsync(db => db.PlanRunEvents.Select(e => e.Kind).ToListAsync());
        Assert.Contains("plan.pr.failed", kinds);
        Assert.Contains("plan.pr.opened", kinds);
    }

    [Fact]
    public async Task Repeated_git_host_failures_end_in_failed()
    {
        _factory.Git.FailTimes = 100;
        var id = await ApprovedRunAsync();
        await Executor().ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(new()), default);
        for (var i = 0; i < 5; i++)
            await Executor()
                .ExecuteAsync(TenantA, id, "w" + i, _ => new SchedulerEngine(new()), default);
        Assert.Equal(PlanRunState.Failed, (await RunAsync(id)).State);
        Assert.Empty(_factory.Git.Published);
    }

    [Fact]
    public void The_description_never_leaks_secrets()
    {
        var run = PlanRun.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "910-chain",
            PlanSourceKind.Content,
            "h",
            null,
            "main",
            "alice",
            5m,
            10,
            DateTime.UtcNow
        );
        const string token = "ghp_abcdefghijklmnopqrstuvwxyz0123456789";
        run.SetDagVersion(1, DateTime.UtcNow);
        run.SubmitForApproval(DateTime.UtcNow);
        run.Approve("bob-" + token, "x", "x", DateTime.UtcNow);
        var pkg = PackageRun.Create(run.TenantId, run.Id, "910-01", DateTime.UtcNow);
        var body = PlanRunPrDescription.Build(run, [pkg], 1);
        Assert.DoesNotContain(token, body);
        Assert.Contains("910-01", body);
        Assert.True(body.Length <= PlanRunPrDescription.MaxLength);
    }

    private sealed class FakeMultiRepo(HostFactory factory) : IMultiRepoAccess
    {
        public RepoBinding Resolve(Guid tenant, Guid project, string repoUrl) =>
            repoUrl.Contains("denied", StringComparison.Ordinal)
                ? throw new MultiRepoException("not allowed", 403)
                : new RepoBinding
                {
                    TenantId = tenant,
                    ProjectId = project,
                    RepoUrl = repoUrl,
                    TokenVariable = "TOKEN_X",
                };

        public IDisposable Enter(
            Guid tenant,
            Guid project,
            string repoUrl,
            bool readOnly = false
        ) => new NoopDisposable();

        public IGitHost Host(Guid tenant, Guid project, string repoUrl)
        {
            factory.ApiGit.DenyAccess = factory.DenyApiRepo;
            return factory.ApiGit;
        }

        private sealed class NoopDisposable : IDisposable
        {
            public void Dispose() { }
        }
    }

    // ---------- Phase 14: đa repo

    private async Task<(Guid Id, string Hash)> MultiRepoRunAsync(string alias = "api")
    {
        var (status, created, _) = await _c.PostAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs",
            new
            {
                source = "content",
                planId = "910-chain",
                content = ChainPlan,
                budgetUsd = 50m,
                maxRuns = 50,
                repos = new[] { new { alias = "api", repoUrl = "https://github.com/o/api" } },
            }
        );
        Assert.Equal(HttpStatusCode.Created, status);
        var id = created.GetProperty("run").GetProperty("id").GetGuid();
        var packages = created.GetProperty("dag").GetProperty("packages").EnumerateArray().ToList();
        var edited = JsonSerializer.Deserialize<Dictionary<string, object?>>(
            packages[1].GetRawText()
        )!;
        edited["repoAlias"] = alias;
        var (ps, updated, _) = await _c.PutAsync(
            Alice,
            RunPath(id, "/dag"),
            new
            {
                expectedVersion = 1,
                packages = new object[]
                {
                    JsonSerializer.Deserialize<JsonElement>(packages[0].GetRawText()),
                    edited,
                    JsonSerializer.Deserialize<JsonElement>(packages[2].GetRawText()),
                },
            }
        );
        Assert.Equal(HttpStatusCode.OK, ps);
        return (id, updated.GetProperty("dag").GetProperty("hash").GetString()!);
    }

    [Fact]
    public async Task Repositories_must_be_in_the_project_allowlist_at_creation()
    {
        var (status, body, _) = await _c.PostAsync(
            Alice,
            $"/api/projects/{_project}/plan-runs",
            new
            {
                source = "content",
                planId = "910-chain",
                content = ChainPlan,
                budgetUsd = 5m,
                maxRuns = 10,
                repos = new[] { new { alias = "x", repoUrl = "https://github.com/o/denied" } },
            }
        );
        Assert.Equal((HttpStatusCode)422, status);
        Assert.Contains("not allowed", body.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task An_unknown_alias_in_the_dag_blocks_approval()
    {
        var (id, hash) = await MultiRepoRunAsync(alias: "ghost");
        var (status, _, _) = await _c.PostAsync(
            Bob,
            RunPath(id, "/approve"),
            new { expectedHash = hash }
        );
        Assert.Equal(HttpStatusCode.Conflict, status);
    }

    [Fact]
    public async Task A_multi_repo_run_opens_one_pr_per_repo_and_records_the_merge_order()
    {
        var (id, hash) = await MultiRepoRunAsync();
        Assert.Equal(
            HttpStatusCode.OK,
            (await _c.PostAsync(Bob, RunPath(id, "/approve"), new { expectedHash = hash })).Status
        );
        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default)
        );

        Assert.Equal(PlanRunState.Completed, (await RunAsync(id)).State);
        var main = Assert.Single(_factory.Git.Published);
        var api = Assert.Single(_factory.ApiGit.Published);
        Assert.Equal("/repo", main.LocalRepositoryPath);
        Assert.Equal("/repo-api", api.LocalRepositoryPath);
        Assert.Equal("https://github.com/o/api", api.RepositoryUrl);
        Assert.Equal("integration/910-chain", api.SourceBranch);
        Assert.Contains("Merge order", api.Body);
        Assert.Contains("910-02", api.Body);

        var (_, detail, _) = await _c.GetAsync(Alice, RunPath(id, ""));
        var prs = detail.GetProperty("run").GetProperty("pullRequests");
        Assert.Equal(2, prs.EnumerateObject().Count());
        Assert.True(prs.TryGetProperty("api", out _));

        // Chạy lại không mở thêm PR ở repo nào.
        await Executor().ExecuteAsync(TenantA, id, "w2", _ => new SchedulerEngine(new()), default);
        Assert.Single(_factory.Git.Published);
        Assert.Single(_factory.ApiGit.Published);
    }

    [Fact]
    public async Task Losing_write_access_to_one_repo_pauses_before_any_package_runs()
    {
        var (id, hash) = await MultiRepoRunAsync();
        await _c.PostAsync(Bob, RunPath(id, "/approve"), new { expectedHash = hash });
        _factory.DenyApiRepo = true;
        var executed = new ConcurrentQueue<string>();
        Assert.True(
            await Executor()
                .ExecuteAsync(TenantA, id, "w1", _ => new SchedulerEngine(executed), default)
        );

        Assert.Empty(executed);
        var run = await RunAsync(id);
        Assert.Equal(PlanRunState.Paused, run.State);
        Assert.Equal("RepoAccessDenied:api", run.PauseReason);
        Assert.Empty(_factory.Git.Published);
    }
}
