using System.Text.Json;
using Hrm.Cli;
using Hrm.Contracts.WorkRequests;
using Hrm.Tests.Cli;
using Hrm.Tests.Workspace;

namespace Hrm.Tests.Preview;

public sealed class PreviewCliTests
{
    private static PlanPreviewResult Payload() =>
        new(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new string('a', 64),
            "1. Inspect.\n2. Implement.",
            new[]
            {
                new PreviewPackage(
                    "WR-1",
                    "Task",
                    Array.Empty<string>(),
                    new[] { "**" },
                    new("T2", "claude", "model", 15, Array.Empty<string>()),
                    0.1m,
                    0.2m,
                    1,
                    15
                ),
            },
            0.1m,
            0.2m,
            1,
            15,
            new[] { "Estimate only" },
            DateTime.UtcNow.AddMinutes(30),
            "deterministic",
            0
        );

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviewPrintsTableOrJsonWithoutSubmission(bool json)
    {
        var payload = Payload();
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, payload)
        );
        using var files = new TempDir();
        File.WriteAllText(
            files.Sub("task.json"),
            "{\"title\":\"Task\",\"description\":\"Do work\"}"
        );
        var cli = new CliHarness(server.BaseUri);
        var args = new List<string> { "preview", "--file", files.Sub("task.json") };
        if (json)
            args.Add("--json");
        var result = await cli.RunAsync(args.ToArray());
        Assert.Equal(0, result.Code);
        Assert.Single(server.Requests);
        Assert.Equal("/api/work-requests/preview", server.Requests[0].PathAndQuery);
        if (json)
        {
            using var doc = JsonDocument.Parse(result.Out);
            Assert.Equal(payload.Id, doc.RootElement.GetProperty("id").GetGuid());
        }
        else
        {
            Assert.Contains("Package", result.Out);
            Assert.Contains("USD", result.Out);
            Assert.Contains("Estimate only", result.Out);
        }
    }

    [Theory]
    [InlineData("n", false)]
    [InlineData("y", true)]
    public async Task RunSubmitsOnlyAfterExplicitConfirmation(string answer, bool submitted)
    {
        var payload = Payload();
        var work = Guid.NewGuid();
        await using var server = await FakeApiServer.StartAsync(
            (ctx, n) =>
                FakeApiServer.Json(
                    ctx,
                    n == 0 ? 200 : 201,
                    n == 0 ? (object)payload : new { id = work }
                )
        );
        using var files = new TempDir();
        File.WriteAllText(
            files.Sub("task.json"),
            "{\"title\":\"Task\",\"description\":\"Do work\"}"
        );
        var cli = new CliHarness(server.BaseUri) { Secret = answer };
        var result = await cli.RunAsync("preview", "--file", files.Sub("task.json"), "--run");
        Assert.Equal(0, result.Code);
        Assert.Equal(submitted ? 2 : 1, server.Requests.Count);
        if (submitted)
        {
            using var doc = JsonDocument.Parse(server.Requests[1].Body);
            Assert.Equal(payload.Id, doc.RootElement.GetProperty("previewId").GetGuid());
            Assert.Equal(payload.ProjectId, doc.RootElement.GetProperty("projectId").GetGuid());
            Assert.Equal(
                "preview-" + payload.Id.ToString("N"),
                server.Requests[1].Header("Idempotency-Key")
            );
        }
    }

    [Fact]
    public async Task ExplicitJsonRunProducesOneObject_AndStdinRequiresYesBeforeApiCall()
    {
        var payload = Payload();
        await using var server = await FakeApiServer.StartAsync(
            (ctx, n) =>
                FakeApiServer.Json(
                    ctx,
                    n == 0 ? 200 : 201,
                    n == 0 ? (object)payload : new { id = Guid.NewGuid() }
                )
        );
        var cli = new CliHarness(server.BaseUri)
        {
            Stdin = "{\"title\":\"Task\",\"description\":\"Do work\"}",
        };
        var denied = await cli.RunAsync("preview", "--file", "-", "--run", "--json");
        Assert.Equal(ExitCodes.Usage, denied.Code);
        Assert.Empty(server.Requests);
        var done = await cli.RunAsync("preview", "--file", "-", "--run", "--yes", "--json");
        Assert.Equal(0, done.Code);
        using var doc = JsonDocument.Parse(done.Out);
        Assert.Equal(
            payload.Id,
            doc.RootElement.GetProperty("preview").GetProperty("id").GetGuid()
        );
        Assert.True(doc.RootElement.TryGetProperty("workRequestId", out _));
    }

    [Theory]
    [InlineData("not-json")]
    [InlineData("{}")]
    public async Task InvalidFileDoesNotCallApi(string json)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 500, new { })
        );
        var cli = new CliHarness(server.BaseUri) { Stdin = json };
        var result = await cli.RunAsync("preview", "--file", "-");
        Assert.Equal(ExitCodes.Usage, result.Code);
        Assert.Empty(server.Requests);
    }
}
