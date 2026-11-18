using System.Text.Json.Nodes;
using Hrm.Evals;
using Hrm.Tests.Routing;

namespace Hrm.Tests.Evals;

public sealed class EvalSchemaTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "eval-schema-" + Guid.NewGuid().ToString("N")
    );

    private string Fixture(Action<JsonObject> edit)
    {
        var source = Path.Combine(RepoRoot.Path(), "evals/cases/smoke-01");
        var target = Path.Combine(_root, "smoke-01");
        EvalProcesses.CopyFiles(source, target);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(target, "case.yaml")))!.AsObject();
        edit(json);
        File.WriteAllText(Path.Combine(target, "case.yaml"), json.ToJsonString());
        return target;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(301)]
    public void Rejects_unbounded_or_invalid_check_timeout(int seconds) =>
        Assert.Throws<FormatException>(() =>
            EvalCaseLoader.Load(Fixture(j => j["checkTimeoutSeconds"] = seconds))
        );

    [Fact]
    public void Behavior_case_requires_trusted_expectation_script() =>
        Assert.Throws<FormatException>(() =>
            EvalCaseLoader.Load(Fixture(j => j["expectationMode"] = "behavior"))
        );

    [Fact]
    public void Cannot_load_an_empty_suite_as_a_successful_experiment()
    {
        Directory.CreateDirectory(_root);
        Assert.Throws<FormatException>(() => EvalCaseLoader.LoadAll(_root));
    }

    [Fact]
    public void Rejects_missing_reference_or_out_of_scope_expected_path()
    {
        var target = Fixture(j => j["filesScope"] = new JsonArray("docs/**"));
        Assert.Throws<FormatException>(() => EvalCaseLoader.Load(target));
    }

    [Fact]
    public void Behavior_metadata_remains_backward_compatible_with_exact_fixtures()
    {
        var target = Fixture(j =>
        {
            j["expectationMode"] = "behavior";
            j["checkTimeoutSeconds"] = 90;
        });
        File.WriteAllText(Path.Combine(target, "expect.sh"), "exit 0\n");
        var result = EvalCaseLoader.Load(target);
        Assert.Equal("behavior", result.ExpectationMode);
        Assert.Equal(90, result.CheckTimeoutSeconds);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, true);
    }
}
