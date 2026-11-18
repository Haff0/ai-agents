using System.Text.Json.Nodes;
using Hrm.Api.Contract;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.ApiContractV1;

public sealed class OpenApiCompatibilityTests : IClassFixture<ContractApiFixture>
{
    private readonly ContractApiFixture _factory;

    public OpenApiCompatibilityTests(ContractApiFixture factory) => _factory = factory;

    private static JsonObject Snapshot() =>
        JsonNode
            .Parse(
                File.ReadAllText(
                    Path.Combine(ContractToolSupport.Root, "documentation/api/openapi/v1.json")
                )
            )!
            .AsObject();

    private static JsonObject Get(JsonObject document) =>
        document["paths"]!["/api/v1/work-requests"]!["get"]!.AsObject();

    private static JsonObject Model(JsonObject document, string suffix) =>
        document["components"]!["schemas"]!
            .AsObject()
            .Single(p => p.Key.EndsWith(suffix, StringComparison.Ordinal))
            .Value!.AsObject();

    [Fact]
    public void Runtime_metadata_matches_committed_snapshot_with_valid_v1_shapes_and_transport_security()
    {
        var actual = JsonNode.Parse(OpenApiExport.Generate(_factory.Services));
        var expected = Snapshot();
        Assert.True(JsonNode.DeepEquals(expected, actual));
        Assert.All(
            expected["paths"]!.AsObject().Select(p => p.Key),
            path => Assert.StartsWith("/api/v1/", path)
        );
        Assert.Null(expected["security"]);
        Assert.NotNull(expected["components"]!["securitySchemes"]!["ApiKey"]);
        Assert.NotNull(
            expected["paths"]!["/api/v1/work-requests/{id}/events"]!["get"]!["responses"]!["200"]![
                "content"
            ]!["text/event-stream"]
        );
        Assert.Contains(
            Model(expected, "ApiProblem")["required"]!.AsArray(),
            node => node!.GetValue<string>() == "traceId"
        );
        Assert.Contains(
            Model(expected, "PagedResultOfWorkRequestDto")["required"]!.AsArray(),
            node => node!.GetValue<string>() == "nextCursor"
        );
    }

    [Fact]
    public async Task Actual_contract_command_accepts_current_generated_snapshot_and_client()
    {
        var result = await ContractToolSupport.RunAsync(
            "python3",
            "scripts/api-contract.py",
            "check",
            "--base",
            "c0b5dd2".PadRight(40, '0')
        );
        // Nonexistent exact SHA is rejected; a valid source revision is required, not a mutable branch argument.
        Assert.NotEqual(0, result.Exit);
        result = await ContractToolSupport.RunAsync("python3", "scripts/api-contract.py", "check");
        Assert.True(result.Exit == 0, result.Output);
    }

    [Theory]
    [InlineData("path")]
    [InlineData("error-code")]
    [InlineData("operation")]
    [InlineData("response-field")]
    [InlineData("required-output")]
    [InlineData("type")]
    [InlineData("required-parameter")]
    [InlineData("media")]
    [InlineData("security")]
    [InlineData("operation-id")]
    [InlineData("response-status")]
    public async Task Breaking_wire_and_SDK_changes_are_rejected_even_after_snapshot_is_updated(
        string change
    )
    {
        using var temp = new TempDir();
        var original = Snapshot();
        var current = Snapshot();
        switch (change)
        {
            case "error-code":
                Model(current, "ApiProblem")["properties"]!["errorCode"]!["x-error-codes"]!
                    .AsArray()
                    .RemoveAt(0);
                break;
            case "path":
                current["paths"]!.AsObject().Remove("/api/v1/work-requests");
                break;
            case "operation":
                current["paths"]!["/api/v1/work-requests"]!.AsObject().Remove("get");
                break;
            case "response-field":
                Model(current, "WorkRequestResultDto")["properties"]!.AsObject().Remove("summary");
                break;
            case "required-output":
                var required = Model(current, "PagedResultOfWorkRequestDto")["required"]!.AsArray();
                required.Remove(required.Single(n => n!.GetValue<string>() == "items"));
                break;
            case "type":
                Model(current, "WorkRequestResultDto")["properties"]!["title"]!["type"] = "integer";
                break;
            case "required-parameter":
                Get(current)["parameters"]!
                    .AsArray()
                    .Single(p => p!["name"]!.GetValue<string>() == "limit")!["required"] = true;
                break;
            case "media":
                var content = Get(current)["responses"]!["200"]!["content"]!.AsObject();
                content["text/plain"] = content["application/json"]!.DeepClone();
                content.Remove("application/json");
                break;
            case "security":
                Get(current)["security"] = new JsonArray();
                break;
            case "operation-id":
                Get(current)["operationId"] = "RenamedSdkMethod";
                break;
            case "response-status":
                Get(current)["responses"]!.AsObject().Remove("200");
                break;
        }
        await File.WriteAllTextAsync(temp.Sub("old.json"), original.ToJsonString());
        await File.WriteAllTextAsync(temp.Sub("new.json"), current.ToJsonString());
        var result = await ContractToolSupport.RunAsync(
            "python3",
            "scripts/api-contract.py",
            "breaking",
            "--old",
            temp.Sub("old.json"),
            "--new",
            temp.Sub("new.json")
        );
        Assert.NotEqual(0, result.Exit);
        Assert.False(string.IsNullOrWhiteSpace(result.Output));
    }

    [Theory]
    [InlineData("description")]
    [InlineData("new-error-code")]
    [InlineData("optional-property")]
    [InlineData("new-operation")]
    public async Task Documented_safe_additions_remain_compatible(string change)
    {
        using var temp = new TempDir();
        var original = Snapshot();
        var current = Snapshot();
        if (change == "new-error-code")
            Model(current, "ApiProblem")["properties"]!["errorCode"]!["x-error-codes"]!
                .AsArray()
                .Add("request.new_code");
        else if (change == "description")
            Get(current)["description"] = "Improved client guidance.";
        else if (change == "optional-property")
            Model(current, "WorkRequestResultDto")["properties"]!["extra"] = new JsonObject
            {
                ["type"] = "string",
                ["nullable"] = true,
            };
        else
        {
            var operation = Get(current).DeepClone();
            operation["operationId"] = "AdditionalOperation";
            current["paths"]!["/api/v1/additional"] = new JsonObject { ["get"] = operation };
        }
        await File.WriteAllTextAsync(temp.Sub("old.json"), original.ToJsonString());
        await File.WriteAllTextAsync(temp.Sub("new.json"), current.ToJsonString());
        var result = await ContractToolSupport.RunAsync(
            "python3",
            "scripts/api-contract.py",
            "breaking",
            "--old",
            temp.Sub("old.json"),
            "--new",
            temp.Sub("new.json")
        );
        Assert.True(result.Exit == 0, result.Output);
    }

    [Fact]
    public async Task Protected_base_checker_still_rejects_breaking_change_when_current_checker_is_replaced()
    {
        using var temp = new TempDir();
        var root = ContractToolSupport.Root;
        foreach (
            var directory in new[]
            {
                "scripts",
                "documentation/api/openapi",
                "src/Hrm.Api/obj/openapi",
                "clients/typescript",
            }
        )
            Directory.CreateDirectory(temp.Sub(directory));
        var original = Snapshot();
        File.WriteAllText(
            temp.Sub("scripts/api-contract.py"),
            File.ReadAllText(Path.Combine(root, "scripts/api-contract.py"))
        );
        File.WriteAllText(temp.Sub("documentation/api/openapi/v1.json"), original.ToJsonString());
        GitTestHelper.Git(temp.Path, "init", "-b", "main");
        GitTestHelper.Git(temp.Path, "add", "scripts", "documentation");
        GitTestHelper.Git(temp.Path, "commit", "-m", "protected baseline");
        var baseline = GitTestHelper.Git(temp.Path, "rev-parse", "HEAD").Trim();
        var changed = Snapshot();
        Model(changed, "WorkRequestResultDto")["properties"]!.AsObject().Remove("summary");
        File.WriteAllText(temp.Sub("documentation/api/openapi/v1.json"), changed.ToJsonString());
        File.WriteAllText(temp.Sub("src/Hrm.Api/obj/openapi/v1.json"), changed.ToJsonString());
        File.WriteAllText(
            temp.Sub("protected.py"),
            GitTestHelper.Git(temp.Path, "show", baseline + ":scripts/api-contract.py")
        );
        var generation = await ContractToolSupport.RunAsync(
            "python3",
            temp.Sub("protected.py"),
            "typescript",
            "--root",
            temp.Path
        );
        Assert.True(generation.Exit == 0, generation.Output);
        File.WriteAllText(temp.Sub("scripts/api-contract.py"), "raise SystemExit(0)\n");
        var result = await ContractToolSupport.RunAsync(
            "python3",
            temp.Sub("protected.py"),
            "check",
            "--root",
            temp.Path,
            "--base",
            baseline
        );
        Assert.NotEqual(0, result.Exit);
        Assert.Contains("property removed", result.Output);
    }
}
