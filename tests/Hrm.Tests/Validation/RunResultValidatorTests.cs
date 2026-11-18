using System.Text.Json.Nodes;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Validation;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Validation;

public class RunResultValidatorTests : IDisposable
{
    private const string Pkg = "PKG-001";
    private readonly TempDir _tmp = new();
    private readonly string _repo;
    private readonly string _base;
    private readonly RunResultValidator _sut = new(Options.Create(new WorkspaceOptions()));
    private readonly string[] _scope = { "src/**" };

    public RunResultValidatorTests()
    {
        _repo = _tmp.Sub("repo");
        _base = GitTestHelper.CreateRepo(_repo);
    }

    public void Dispose() => _tmp.Dispose();

    private static JsonObject ValidResult() =>
        JsonNode
            .Parse(
                """
                {
                  "schema_version": "1.0",
                  "package_id": "PKG-001",
                  "status": "completed",
                  "summary": "done",
                  "files_changed": [{ "path": "src/b.cs", "change": "added" }],
                  "verification": [{ "command": "dotnet build", "exit_code": 0, "passed": true }],
                  "acceptance": [{ "criterion": "c", "met": true, "evidence": "e" }],
                  "model": { "cli": "claude", "name": "m", "tier": "T2" },
                  "blockers": [],
                  "followups": [],
                  "usage": { "duration_ms": 1, "input_tokens": 2, "output_tokens": 3 }
                }
                """
            )!
            .AsObject();

    /// <summary>Adds src/b.cs, commits, writes artifacts (patch = diff vs base).</summary>
    private void WriteRun(
        JsonObject? result = null,
        bool report = true,
        bool patch = true,
        bool log = true,
        bool resultFile = true
    )
    {
        File.WriteAllText(Path.Combine(_repo, "src", "b.cs"), "class B {}\n");
        GitTestHelper.Git(_repo, "add", "-A");
        GitTestHelper.Git(_repo, "commit", "-m", "work");
        var dir = Path.Combine(_repo, ".ai-run");
        Directory.CreateDirectory(dir);
        if (resultFile)
            File.WriteAllText(
                Path.Combine(dir, "result.json"),
                (result ?? ValidResult()).ToJsonString()
            );
        if (report)
            File.WriteAllText(Path.Combine(dir, "report.md"), "r");
        if (log)
            File.WriteAllText(Path.Combine(dir, "verify.log"), "l");
        if (patch)
            File.WriteAllText(
                Path.Combine(dir, "changes.patch"),
                GitTestHelper.Git(_repo, "diff", _base, "HEAD")
            );
    }

    private Task<ValidationReport> Validate(string[]? scope = null, string pkg = Pkg) =>
        _sut.ValidateAsync(
            new RunValidationInput(_repo, _base, scope ?? _scope, pkg),
            CancellationToken.None
        );

    private static void AssertHas(ValidationReport r, string code)
    {
        Assert.False(r.Passed);
        Assert.Contains(r.Failures, f => f.Code == code);
    }

    [Fact]
    public async Task ValidRun_Passes()
    {
        WriteRun();
        var r = await Validate();
        Assert.True(r.Passed, string.Join("; ", r.Failures.Select(f => f.Code + ":" + f.Message)));
        Assert.NotNull(r.Result);
        Assert.Equal(Pkg, r.Result!.PackageId);
        Assert.Equal("completed", r.Result.Status);
        Assert.Equal(3, r.Result.Usage.OutputTokens);
        Assert.Equal("T2", r.Result.Model.Tier);
    }

    [Fact]
    public async Task UncommittedAndUntrackedChangesInScope_Pass()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, "src", "c.cs"), "class C {}");
        Assert.True((await Validate()).Passed);
    }

    [Fact]
    public async Task MissingResultJson_Fails()
    {
        WriteRun(resultFile: false);
        AssertHas(await Validate(), ValidationCodes.MissingArtifact);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("patch")]
    [InlineData("log")]
    public async Task MissingArtifact_Fails(string which)
    {
        WriteRun(report: which != "report", patch: which != "patch", log: which != "log");
        var r = await Validate();
        AssertHas(r, ValidationCodes.MissingArtifact);
    }

    [Fact]
    public async Task InvalidJson_FailsSchema()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, ".ai-run", "result.json"), "{ nope");
        AssertHas(await Validate(), ValidationCodes.Schema);
    }

    public static IEnumerable<object[]> BadResults()
    {
        yield return new object[]
        {
            "missing required",
            (Action<JsonObject>)(o => o.Remove("summary")),
        };
        yield return new object[] { "extra property", (Action<JsonObject>)(o => o["extra"] = 1) };
        yield return new object[]
        {
            "bad schema_version",
            (Action<JsonObject>)(o => o["schema_version"] = "2.0"),
        };
        yield return new object[]
        {
            "bad status enum",
            (Action<JsonObject>)(o => o["status"] = "done"),
        };
        yield return new object[]
        {
            "bad change enum",
            (Action<JsonObject>)(o => o["files_changed"]![0]!["change"] = "renamed"),
        };
        yield return new object[]
        {
            "bad tier enum",
            (Action<JsonObject>)(o => o["model"]!["tier"] = "T9"),
        };
        yield return new object[]
        {
            "wrong type exit_code",
            (Action<JsonObject>)(o => o["verification"]![0]!["exit_code"] = "0"),
        };
        yield return new object[]
        {
            "wrong type passed",
            (Action<JsonObject>)(o => o["verification"]![0]!["passed"] = "true"),
        };
        yield return new object[]
        {
            "negative usage",
            (Action<JsonObject>)(o => o["usage"]!["duration_ms"] = -1),
        };
        yield return new object[] { "empty summary", (Action<JsonObject>)(o => o["summary"] = "") };
        yield return new object[]
        {
            "package mismatch",
            (Action<JsonObject>)(o => o["package_id"] = "PKG-999"),
        };
        yield return new object[]
        {
            "package bad chars",
            (Action<JsonObject>)(o => o["package_id"] = "a b"),
        };
        yield return new object[]
        {
            "blocked no blockers",
            (Action<JsonObject>)(o => o["status"] = "blocked"),
        };
        yield return new object[]
        {
            "completed verification failed",
            (Action<JsonObject>)(
                o =>
                {
                    o["verification"]![0]!["passed"] = false;
                    o["verification"]![0]!["exit_code"] = 1;
                }
            ),
        };
        yield return new object[]
        {
            "completed acceptance not met",
            (Action<JsonObject>)(o => o["acceptance"]![0]!["met"] = false),
        };
    }

    [Theory]
    [MemberData(nameof(BadResults))]
    public async Task BadResult_FailsSchema(string name, Action<JsonObject> mutate)
    {
        var result = ValidResult();
        mutate(result);
        WriteRun(result);
        var r = await Validate();
        AssertHas(r, ValidationCodes.Schema);
        Assert.Null(r.Result);
        Assert.False(string.IsNullOrEmpty(name));
    }

    [Fact]
    public async Task BlockedWithBlockers_PassesSchema()
    {
        var result = ValidResult();
        result["status"] = "blocked";
        result["blockers"] = new JsonArray("missing X");
        result["verification"]![0]!["passed"] = false;
        WriteRun(result);
        Assert.True((await Validate()).Passed);
    }

    [Fact]
    public async Task FileOutsideScope_Fails()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, "README.md"), "changed\n");
        var r = await Validate();
        AssertHas(r, ValidationCodes.OutOfScope);
        Assert.Contains(r.Failures, f => f.Message.Contains("README.md"));
    }

    [Fact]
    public async Task UntrackedFileOutsideScope_Fails()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, "stray.txt"), "x");
        AssertHas(await Validate(), ValidationCodes.OutOfScope);
    }

    [Fact]
    public async Task FilesChangedOutsideScope_Fails()
    {
        var result = ValidResult();
        result["files_changed"]![0]!["path"] = "docs/x.md";
        WriteRun(result);
        AssertHas(await Validate(), ValidationCodes.OutOfScope);
    }

    [Theory]
    [InlineData("src/.env")]
    [InlineData("src/key.pem")]
    [InlineData("src/App.csproj.user")]
    public async Task ForbiddenFile_Fails(string path)
    {
        WriteRun();
        File.WriteAllText(
            Path.Combine(_repo, path.Replace('/', Path.DirectorySeparatorChar)),
            "secret"
        );
        AssertHas(await Validate(), ValidationCodes.ForbiddenFile);
    }

    [Fact]
    public async Task CorruptPatch_Fails()
    {
        WriteRun();
        File.WriteAllText(
            Path.Combine(_repo, ".ai-run", "changes.patch"),
            "diff --git a/src/a.cs b/src/a.cs\n--- a/src/a.cs\n+++ b/src/a.cs\n@@ -1,1 +1,1 @@\n-totally different line\n+new\n"
        );
        AssertHas(await Validate(), ValidationCodes.PatchNotApplicable);
    }

    [Fact]
    public async Task GarbagePatch_Fails()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, ".ai-run", "changes.patch"), "not a patch at all");
        AssertHas(await Validate(), ValidationCodes.PatchNotApplicable);
    }

    [Fact]
    public async Task EmptyPatchWithChanges_Fails()
    {
        WriteRun();
        File.WriteAllText(Path.Combine(_repo, ".ai-run", "changes.patch"), "");
        AssertHas(await Validate(), ValidationCodes.PatchNotApplicable);
    }

    [Fact]
    public async Task InvalidBaseCommit_FailsWithGitError()
    {
        WriteRun();
        var r = await _sut.ValidateAsync(
            new RunValidationInput(_repo, "--bad", _scope, Pkg),
            CancellationToken.None
        );
        AssertHas(r, ValidationCodes.GitError);
    }
}
