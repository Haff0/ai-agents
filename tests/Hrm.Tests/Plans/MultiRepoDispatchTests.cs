using System.Collections.Concurrent;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.Plans;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Tests.Plans;

/// <summary>Plan 055 phase 14: mỗi package chạy trên repo đích của nó, mỗi repo có nhánh tích hợp và lần build/test riêng.</summary>
public sealed class MultiRepoDispatchTests
{
    private const string Main = "https://example.com/main.git";
    private const string Api = "https://example.com/api.git";

    private sealed class RepoExecutor : IPackageExecutor
    {
        public ConcurrentDictionary<string, (string? RepoUrl, string BaseBranch)> Seen { get; } =
            new();

        public Task<PackageOutcome> ExecuteAsync(PackageExecutionRequest r, CancellationToken ct)
        {
            Seen[r.Package.Id] = (r.RepoUrl, r.BaseBranch);
            var path = r.RepoUrl == Api ? "/cache/api" : "/cache/main";
            return Task.FromResult(
                new PackageOutcome(
                    r.Package.Id,
                    PackageOutcomeStatus.Accepted,
                    null,
                    null,
                    r.Package.Tier,
                    1,
                    r.Package.Branch,
                    RepoPath: path
                )
            );
        }
    }

    private sealed class RecordingIntegrator : IBranchIntegrator
    {
        public ConcurrentQueue<string> Calls { get; } = new();
        public HashSet<string> FailVerify { get; } = [];

        public Task<IntegrationReport> IntegrateAsync(
            string planId,
            string repoPath,
            string baseBranch,
            IReadOnlyList<IntegrationBranch> orderedBranches,
            CancellationToken ct
        ) => throw new NotSupportedException();

        public Task PrepareAsync(
            string planId,
            string repoPath,
            string baseBranch,
            CancellationToken ct
        )
        {
            Calls.Enqueue($"prepare {repoPath}");
            return Task.CompletedTask;
        }

        public Task<MergeOutcome> MergeAsync(
            string planId,
            string repoPath,
            string baseBranch,
            IntegrationBranch branch,
            CancellationToken ct
        )
        {
            Calls.Enqueue($"merge {repoPath} {branch.PackageId}");
            return Task.FromResult(new MergeOutcome(true, "integration/" + planId, [], null));
        }

        public Task<IntegrationVerification> VerifyAsync(
            string planId,
            string repoPath,
            CancellationToken ct
        )
        {
            Calls.Enqueue($"verify {repoPath}");
            return Task.FromResult(
                new IntegrationVerification(!FailVerify.Contains(repoPath), "log")
            );
        }

        public Task ReleaseAsync(string planId, string repoPath, CancellationToken ct)
        {
            Calls.Enqueue($"release {repoPath}");
            return Task.CompletedTask;
        }
    }

    private sealed class NoProvisioner : IWorkspaceProvisioner
    {
        public Task<AppWorkspace> ProvisionAsync(WorkspaceRequest request, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task CleanupAsync(AppWorkspace workspace, CancellationToken ct) =>
            Task.CompletedTask;
    }

    private static WorkPackage Pkg(string id, string[] deps, string scope, string? alias) =>
        new(
            id,
            "920-multi",
            id,
            "implementer",
            "T1",
            null,
            deps,
            [scope],
            [],
            $"ai/920-multi/{id}",
            15,
            "# x",
            "rule",
            1,
            alias
        );

    private static async Task<(
        DispatchResult Result,
        RepoExecutor Exec,
        RecordingIntegrator Integrator
    )> RunAsync(Action<RecordingIntegrator>? arrange = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // A (repo chính) -> B (api) -> C (api); D (repo chính) độc lập.
            foreach (
                var p in new[]
                {
                    Pkg("920-01", [], "src/a/**", null),
                    Pkg("920-02", ["920-01"], "src/b/**", "api"),
                    Pkg("920-03", ["920-02"], "src/c/**", "api"),
                    Pkg("920-04", [], "src/d/**", null),
                }
            )
                File.WriteAllText(
                    Path.Combine(dir, WorkPackageWriter.FileName(p)),
                    WorkPackageWriter.Render(p)
                );

            var exec = new RepoExecutor();
            var integrator = new RecordingIntegrator();
            arrange?.Invoke(integrator);
            var dispatcher = new PlanDispatcher(
                new PackageScheduler(exec, NullLogger<PackageScheduler>.Instance),
                exec,
                integrator,
                new NoProvisioner(),
                Options.Create(new DispatchOptions { MaxParallel = 1 }),
                NullLogger<PlanDispatcher>.Instance
            );
            var hooks = new PlanRunHooks(
                Guid.NewGuid(),
                new Dictionary<string, PackageOutcome>(),
                new Dictionary<string, string>(),
                RepoUrls: new Dictionary<string, string> { ["api"] = Api }
            );
            var result = await dispatcher.RunAsync(
                new DispatchRequest("920-multi", Main, "main", dir, Approved: true, Hooks: hooks),
                default
            );
            return (result, exec, integrator);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Each_package_runs_on_its_own_repo_and_starts_from_that_repos_integration_branch()
    {
        var (result, exec, _) = await RunAsync();

        Assert.Equal(DispatchStatus.Completed, result.Status);
        Assert.Equal(Main, exec.Seen["920-01"].RepoUrl);
        Assert.Equal(Api, exec.Seen["920-02"].RepoUrl);
        Assert.Equal(Api, exec.Seen["920-03"].RepoUrl);
        Assert.Equal(Main, exec.Seen["920-04"].RepoUrl);
        // 920-02 là package đầu tiên của repo api: bắt đầu từ nhánh gốc, dù repo chính đã có nhánh tích hợp.
        Assert.Equal("main", exec.Seen["920-02"].BaseBranch);
        // 920-03 là package thứ hai của repo api: bắt đầu từ nhánh tích hợp của repo đó.
        Assert.Equal("integration/920-multi", exec.Seen["920-03"].BaseBranch);
    }

    [Fact]
    public async Task Integration_is_prepared_merged_verified_and_released_once_per_repo()
    {
        var (_, _, integrator) = await RunAsync();
        var calls = integrator.Calls.ToArray();

        Assert.Equal(1, calls.Count(c => c == "prepare /cache/main"));
        Assert.Equal(1, calls.Count(c => c == "prepare /cache/api"));
        Assert.Equal(2, calls.Count(c => c.StartsWith("merge /cache/main")));
        Assert.Equal(2, calls.Count(c => c.StartsWith("merge /cache/api")));
        Assert.Equal(1, calls.Count(c => c == "verify /cache/main"));
        Assert.Equal(1, calls.Count(c => c == "verify /cache/api"));
        Assert.Equal(1, calls.Count(c => c == "release /cache/main"));
        Assert.Equal(1, calls.Count(c => c == "release /cache/api"));
    }

    [Fact]
    public async Task One_failing_repo_fails_the_whole_verification()
    {
        var (result, _, _) = await RunAsync(i => i.FailVerify.Add("/cache/api"));
        Assert.Equal(DispatchStatus.VerificationFailed, result.Status);
    }

    [Fact]
    public void Unknown_repo_alias_is_a_blocking_dag_error()
    {
        var known = new HashSet<string> { "api" };
        var ok = DagValidator.Validate(
            [Pkg("920-01", [], "src/a/**", "api")],
            new DagValidatorOptions(KnownRepoAliases: known)
        );
        Assert.DoesNotContain(ok.Issues, i => i.Code == DagIssueCodes.UnknownRepoAlias);

        var bad = DagValidator.Validate(
            [Pkg("920-01", [], "src/a/**", "ghost")],
            new DagValidatorOptions(KnownRepoAliases: known)
        );
        Assert.Contains(bad.Issues, i => i.Code == DagIssueCodes.UnknownRepoAlias && i.IsError);
        Assert.True(bad.HasErrors);
        Assert.Contains(
            DagValidator.Validate([Pkg("920-01", [], "src/a/**", "api")]).Issues,
            i => i.Code == DagIssueCodes.UnknownRepoAlias
        );
    }
}
