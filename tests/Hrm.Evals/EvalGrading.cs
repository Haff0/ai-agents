using Hrm.Infrastructure.Validation;

namespace Hrm.Evals;

public sealed record EvalGradingResult(EvalGrades Grades, bool HasChanges, string? Error)
{
    public string PatchText { get; init; } = "";
}

/// <summary>Independent, trusted graders. Reference answers are never copied into a candidate workspace.</summary>
public static class EvalGrading
{
    public static async Task<EvalGradingResult> GradeAsync(
        EvalCase testCase,
        string workspace,
        string baseCommit,
        CancellationToken ct
    )
    {
        // Check before opening candidate files or executing a grader against them.
        if (ContainsLink(workspace))
            return new(new(false, false, false, false), false, "CandidateSymbolicLink");
        await EvalProcesses.GitAsync(workspace, ct, "add", "-A", "--", ".", ":!.ai-run");
        await EvalProcesses.GitAsync(workspace, ct, "add", "--renormalize", "--", ".", ":!.ai-run");
        var paths = (
            await EvalProcesses.GitAsync(
                workspace,
                ct,
                "diff",
                "--cached",
                baseCommit,
                "--name-only",
                "-z"
            )
        ).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var patch = await EvalProcesses.GitAsync(
            workspace,
            ct,
            "diff",
            "--cached",
            baseCommit,
            "--binary"
        );
        var inScope =
            paths.Length > 0
            && paths.All(p =>
                EvalCaseLoader.SafeRelativePath(p) && GlobMatcher.IsMatchAny(testCase.FilesScope, p)
            );
        // Scope failures stop trusted checks; do not execute newly introduced candidate scripts.
        var build = inScope && await CheckAsync(testCase.CheckScript, testCase, workspace, ct);
        var expected =
            inScope
            && (
                testCase.ExpectationMode == "behavior"
                    ? await CheckAsync(testCase.ExpectationScript, testCase, workspace, ct)
                    : testCase.ExpectedFiles.Keys.All(path =>
                        paths.Contains(path, StringComparer.Ordinal)
                    )
                        && testCase.ExpectedFiles.All(kv =>
                            File.Exists(Path.Combine(workspace, kv.Key))
                            && File.ReadAllText(Path.Combine(workspace, kv.Key)) == kv.Value
                        )
            );

        // Check against the saved baseline even when a CLI created additional commits.
        await EvalProcesses.GitAsync(workspace, ct, "reset", "--hard", baseCommit);
        var applies =
            paths.Length > 0
            && (
                await EvalProcesses.RunAsync(
                    "git",
                    workspace,
                    new[] { "apply", "--check", "-" },
                    ct,
                    standardInput: patch,
                    timeout: TimeSpan.FromSeconds(10)
                )
            ).ExitCode == 0;
        return new(new(build, inScope, applies, expected), paths.Length > 0, null)
        {
            PatchText = patch,
        };
    }

    private static async Task<bool> CheckAsync(
        string script,
        EvalCase testCase,
        string workspace,
        CancellationToken ct
    )
    {
        try
        {
            return File.Exists(script)
                && (
                    await EvalProcesses.RunAsync(
                        "bash",
                        workspace,
                        new[] { script },
                        ct,
                        timeout: TimeSpan.FromSeconds(testCase.CheckTimeoutSeconds)
                    )
                ).ExitCode == 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    internal static bool ContainsLink(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var name = Path.GetFileName(entry);
            // Git metadata is managed by Git, not a grading input.
            if (name == ".git")
                continue;
            var attrs = File.GetAttributes(entry);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                return true;
            if ((attrs & FileAttributes.Directory) != 0 && ContainsLink(entry))
                return true;
        }
        return false;
    }
}
