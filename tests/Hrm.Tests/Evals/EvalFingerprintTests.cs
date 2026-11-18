using Hrm.Evals;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Evals;

public sealed class EvalFingerprintTests
{
    [Fact]
    public async Task Provider_manifest_and_ci_verifier_agree_on_actual_source_and_case_fingerprints()
    {
        var root = RepoRoot.Path();
        var result = await EvalProcesses.RunAsync(
            "python3",
            root,
            new[]
            {
                "-B",
                "-c",
                """
                import importlib.util,sys,pathlib
                spec=importlib.util.spec_from_file_location('gate','scripts/ci/eval-quality-gate.py')
                gate=importlib.util.module_from_spec(spec);spec.loader.exec_module(gate)
                print(gate.source_fingerprint(pathlib.Path(sys.argv[1])))
                print(gate.case_hash(pathlib.Path(sys.argv[1])/'evals/golden/pagination'))
                """,
                root,
            },
            default
        );
        Assert.Equal(0, result.ExitCode);
        var lines = result.Stdout.Trim().Split('\n');
        Assert.Equal(EvalSourceFingerprint.Compute(root), lines[0].Trim());
        Assert.Equal(
            EvalLiveApp.CaseHash(
                EvalCaseLoader.Load(Path.Combine(root, "evals/golden/pagination"))
            ),
            lines[1].Trim()
        );
    }
}
