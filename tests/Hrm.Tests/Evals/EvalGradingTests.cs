using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Evals;
using Hrm.Infrastructure.Routing;
using Hrm.Tests.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Evals;

public sealed class EvalGradingTests
{
    private sealed class Triage : IComplexityTriage
    {
        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(null);
    }

    private sealed class Candidate(Func<AiCliRequest, Task> action) : IAiCliRunner
    {
        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            await action(request);
            return new(0, "", "", false, TimeSpan.Zero, false);
        }
    }

    private static EvalCase Case() =>
        EvalCaseLoader.Load(Path.Combine(RepoRoot.Path(), "evals/cases/smoke-01"));

    private static Task<EvalResult> Run(
        EvalCase c,
        Func<AiCliRequest, Task> action,
        CancellationToken ct = default
    )
    {
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(new Triage(), new RuleBasedGuard(opts), opts);
        return new EvalRunner(router, _ => new Candidate(action)).RunAsync(c, "test", ct);
    }

    [Fact]
    public async Task Candidate_commit_is_still_compared_to_original_baseline()
    {
        var c = Case();
        var r = await Run(
            c,
            async req =>
            {
                await new GoldenFixtureRunner(c).RunAsync(req, default);
                await EvalProcesses.GitAsync(req.WorkDir, default, "add", "-A");
                await EvalProcesses.GitAsync(
                    req.WorkDir,
                    default,
                    "add",
                    "--renormalize",
                    "--",
                    "."
                );
                await EvalProcesses.GitAsync(
                    req.WorkDir,
                    default,
                    "-c",
                    "commit.gpgsign=false",
                    "commit",
                    "-qm",
                    "candidate"
                );
            }
        );
        Assert.True(r.Passed);
        Assert.Equal(100, r.Score);
    }

    [Fact]
    public async Task Symlink_candidate_is_rejected_before_reading_target()
    {
        if (OperatingSystem.IsWindows())
            return;
        var r = await Run(
            Case(),
            req =>
            {
                File.Delete(Path.Combine(req.WorkDir, "src/task.txt"));
                File.CreateSymbolicLink(Path.Combine(req.WorkDir, "src/task.txt"), "/etc/hostname");
                return Task.CompletedTask;
            }
        );
        Assert.False(r.Passed);
        Assert.Equal(0, r.Score);
        Assert.Equal("CandidateSymbolicLink", r.Error);
    }

    [Fact]
    public async Task Grader_timeout_is_a_failed_grade_and_preserves_other_results()
    {
        var root = Path.Combine(Path.GetTempPath(), "eval-timeout-" + Guid.NewGuid().ToString("N"));
        var c = Case();
        try
        {
            var fixture = Path.Combine(root, c.Id);
            EvalProcesses.CopyFiles(c.DirectoryPath, fixture);
            File.WriteAllText(Path.Combine(fixture, "check.sh"), "sleep 10\n");
            c = c with { DirectoryPath = fixture, CheckTimeoutSeconds = 1 };
            var r = await Run(c, req => new GoldenFixtureRunner(c).RunAsync(req, default));
            Assert.False(r.Passed);
            Assert.False(r.Grades.BuildTest);
            Assert.True(r.Grades.Expected);
            Assert.True(r.Grades.Patch);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task Caller_cancellation_is_not_reclassified_as_a_failed_grade()
    {
        using var ct = new CancellationTokenSource();
        ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Run(Case(), _ => Task.CompletedTask, ct.Token)
        );
    }
}
