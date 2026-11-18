namespace Hrm.Evals;

/// <summary>
/// Outcome of the automatic, AI-free controls for one imported case.
/// <see cref="UnsolvedFails"/> is null when that control did not apply or was not evaluated.
/// </summary>
public sealed record ControlResult(
    string CaseId,
    bool Passed,
    int ReferenceScore,
    bool EmptyControlHeld,
    bool? UnsolvedFails,
    IReadOnlyList<string> Reasons
);

public sealed record ControlledCase(ImportedCase Case, ControlResult Control);

public sealed record ControlReport(
    IReadOnlyList<ControlledCase> Accepted,
    IReadOnlyList<ControlledCase> Excluded
);

/// <summary>
/// Proves an imported case is usable before it joins any report. Three controls, none call an AI:
/// the reference must grade 100; an untouched workspace must grade 0 (plan 014 empty control);
/// <c>expect.sh</c> must fail on the unsolved <c>repo/</c>. The empty control alone proves nothing
/// because <see cref="EvalGrading"/> skips every check when the candidate has no changes.
/// </summary>
public static class ControlChecker
{
    public static async Task<ControlResult> RunAsync(EvalCase testCase, CancellationToken ct)
    {
        var reasons = new List<string>();

        var referenceScore = 0;
        var referencePassed = false;
        try
        {
            var reference = await NewWorkspaceAsync(testCase, ct);
            try
            {
                EvalProcesses.CopyFiles(testCase.ReferencePath, reference.Path);
                var graded = await EvalGrading.GradeAsync(
                    testCase,
                    reference.Path,
                    reference.BaseCommit,
                    ct
                );
                referenceScore = graded.Grades.Score;
                referencePassed = graded.Error is null && graded.Grades.Passed;
                if (!referencePassed)
                    reasons.Add(
                        $"Reference control failed (score {referenceScore}): {DescribeFailure(graded)}."
                    );
            }
            finally
            {
                TryDelete(reference.Path);
            }
        }
        catch (Exception ex) when (IsRecoverable(ex, ct))
        {
            reasons.Add($"Reference control could not run: {ex.GetType().Name}.");
        }

        var emptyHeld = false;
        bool? unsolvedFails = null;
        try
        {
            var unsolved = await NewWorkspaceAsync(testCase, ct);
            try
            {
                var empty = await EvalGrading.GradeAsync(
                    testCase,
                    unsolved.Path,
                    unsolved.BaseCommit,
                    ct
                );
                emptyHeld = empty.Error is null && !empty.HasChanges && empty.Grades.Score == 0;
                if (!emptyHeld)
                    reasons.Add("Empty control failed: an unchanged workspace did not grade 0.");

                // A broken bash/python would make the reference fail first; without that guard its
                // non-zero exit would be mistaken for a discriminating check.
                if (testCase.ExpectationMode != "behavior")
                {
                    // exact mode compares file contents, so the unsolved control is not applicable.
                }
                else if (!referencePassed)
                {
                    reasons.Add(
                        "Unsolved control skipped: the reference control did not pass, so a failure here would prove nothing."
                    );
                }
                else
                {
                    unsolvedFails = await ExpectScriptFailsAsync(testCase, unsolved.Path, ct);
                    if (unsolvedFails is null)
                        reasons.Add(
                            $"Unsolved control timed out after {testCase.CheckTimeoutSeconds}s."
                        );
                    else if (unsolvedFails == false)
                        reasons.Add(
                            "Unsolved control failed: expect.sh passes on the unsolved repo/, so the check does not discriminate."
                        );
                }
            }
            finally
            {
                TryDelete(unsolved.Path);
            }
        }
        catch (Exception ex) when (IsRecoverable(ex, ct))
        {
            reasons.Add($"Empty/unsolved control could not run: {ex.GetType().Name}.");
        }

        var passed =
            referencePassed
            && emptyHeld
            && (testCase.ExpectationMode != "behavior" || unsolvedFails == true);
        return new ControlResult(
            testCase.Id,
            passed,
            referenceScore,
            emptyHeld,
            unsolvedFails,
            reasons
        );
    }

    /// <summary>
    /// Runs the controls for every case the importer wrote. A case that fails is removed from disk
    /// (generated, re-importable) so that <see cref="EvalCaseLoader.LoadAll"/> never picks it up.
    /// </summary>
    public static async Task<ControlReport> CheckImportedAsync(
        ImportResult import,
        CancellationToken ct
    )
    {
        var accepted = new List<ControlledCase>();
        var excluded = new List<ControlledCase>();
        foreach (var imported in import.Imported)
        {
            ct.ThrowIfCancellationRequested();
            ControlResult control;
            try
            {
                control = await RunAsync(EvalCaseLoader.Load(imported.Directory), ct);
            }
            catch (Exception ex) when (IsRecoverable(ex, ct))
            {
                control = new ControlResult(
                    imported.Id,
                    false,
                    0,
                    false,
                    null,
                    new[] { $"Case could not be loaded for the controls: {ex.GetType().Name}." }
                );
            }

            if (control.Passed)
            {
                accepted.Add(new(imported, control));
                continue;
            }
            EvalCaseImporter.TryDelete(imported.Directory);
            excluded.Add(new(imported, control));
        }
        return new ControlReport(accepted, excluded);
    }

    private static async Task<bool?> ExpectScriptFailsAsync(
        EvalCase testCase,
        string workspace,
        CancellationToken ct
    )
    {
        try
        {
            var run = await EvalProcesses.RunAsync(
                "bash",
                workspace,
                new[] { testCase.ExpectationScript },
                ct,
                timeout: TimeSpan.FromSeconds(testCase.CheckTimeoutSeconds)
            );
            return run.ExitCode != 0;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string DescribeFailure(EvalGradingResult graded)
    {
        if (graded.Error is not null)
            return $"grader error {graded.Error}";
        var failed = new List<string>();
        if (!graded.Grades.BuildTest)
            failed.Add("check.sh");
        if (!graded.Grades.Scope)
            failed.Add("scope");
        if (!graded.Grades.Patch)
            failed.Add("patch apply");
        if (!graded.Grades.Expected)
            failed.Add("expect.sh");
        return failed.Count == 0 ? "no grade failed" : "failed " + string.Join(", ", failed);
    }

    private static bool IsRecoverable(Exception ex, CancellationToken ct) =>
        !(ex is OperationCanceledException && ct.IsCancellationRequested);

    private sealed record Workspace(string Path, string BaseCommit);

    private static async Task<Workspace> NewWorkspaceAsync(EvalCase testCase, CancellationToken ct)
    {
        var path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "hrm-control-" + Guid.NewGuid().ToString("N")
        );
        Directory.CreateDirectory(path);
        try
        {
            EvalProcesses.CopyFiles(testCase.RepositoryPath, path);
            await EvalProcesses.GitAsync(path, ct, "init", "-q");
            await EvalProcesses.GitAsync(path, ct, "config", "user.name", "Hrm Eval");
            await EvalProcesses.GitAsync(
                path,
                ct,
                "config",
                "user.email",
                "eval@localhost.invalid"
            );
            await EvalProcesses.GitAsync(path, ct, "add", "-A");
            await EvalProcesses.GitAsync(
                path,
                ct,
                "-c",
                "commit.gpgsign=false",
                "commit",
                "-q",
                "-m",
                "baseline"
            );
            var baseCommit = (await EvalProcesses.GitAsync(path, ct, "rev-parse", "HEAD")).Trim();
            return new Workspace(path, baseCommit);
        }
        catch
        {
            TryDelete(path);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;
            // Git object files are read-only on Windows and make Directory.Delete throw.
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(path, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
