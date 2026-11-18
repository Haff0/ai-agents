using System.Diagnostics;
using Hrm.Cli.Output;
using Hrm.Contracts.WorkRequests;
using Hrm.Evals;

namespace Hrm.Tests.MultiRepo;

public sealed class ResultAndEvidenceTests
{
    [Fact]
    public void CLI_result_shows_each_repository_PR_and_aggregate_state_with_run_alias()
    {
        var detail = new WorkRequestDetail(
            Guid.NewGuid(),
            WorkRequestState.Completed,
            "done",
            [
                new(
                    Guid.NewGuid(),
                    "repo-lib",
                    "claude",
                    "model",
                    "T2",
                    "Completed",
                    DateTime.UtcNow,
                    DateTime.UtcNow,
                    null,
                    null,
                    "rule",
                    RepoAlias: "lib"
                ),
            ],
            Repositories:
            [
                new(
                    "lib",
                    "https://github.com/acme/lib",
                    "main",
                    "dependent",
                    [],
                    "Published",
                    null,
                    null,
                    "https://github.com/acme/lib/pull/1",
                    1,
                    "merged"
                ),
                new(
                    "app",
                    "https://github.com/acme/app",
                    "main",
                    "primary",
                    ["lib"],
                    "Published",
                    null,
                    null,
                    "https://github.com/acme/app/pull/2",
                    2,
                    "open"
                ),
            ],
            LinkedPullRequestState: "PartiallyMerged"
        );
        var text = ResultView.Render(detail);
        Assert.Contains("PartiallyMerged", text);
        Assert.Contains("/lib/pull/1", text);
        Assert.Contains("/app/pull/2", text);
        Assert.Contains("REPO", text);
    }

    [Fact]
    public async Task Production_and_eval_harness_fingerprints_match_after_multi_repo_sources_change()
    {
        var root = EvalSourceFingerprint.FindRoot(Directory.GetCurrentDirectory());
        var info = new ProcessStartInfo("python3")
        {
            WorkingDirectory = root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(
            "import importlib.util,pathlib; s=importlib.util.spec_from_file_location('gate','scripts/ci/eval-quality-gate.py'); m=importlib.util.module_from_spec(s); s.loader.exec_module(m); print(m.source_fingerprint(pathlib.Path('.').resolve()))"
        );
        using var process = Process.Start(info)!;
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, stderr);
        Assert.Equal(EvalSourceFingerprint.Compute(root), stdout.Trim());
        Assert.Contains(
            "src/Hrm.Infrastructure/MultiRepo/MultiRepoPipeline.cs",
            EvalSourceFingerprint.Files(root)
        );
    }
}
