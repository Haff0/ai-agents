using System.Text.Json;
using Hrm.Cli;
using Hrm.Tests.Workspace;

namespace Hrm.Tests.Cli;

/// <summary>Plan 055 phase 15: <c>aitask plan ...</c> gọi đúng đường dẫn, mã thoát và xuất/nhập tệp package (server giả).</summary>
public sealed class PlanCommandTests : IDisposable
{
    private static readonly Guid Project = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid Run = Guid.Parse("0f0f0f0f-1111-2222-3333-444444444444");
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private static string Base => $"/api/v1/projects/{Project}/plan-runs";

    private static object Detail(string state = "Draft", string hash = "abc") =>
        new
        {
            run = new
            {
                id = Run,
                projectId = Project,
                planId = "055-x",
                state,
                dagVersion = 1,
                approvedSnapshotHash = (string?)null,
                budgetUsd = 5m,
                costUsd = 0m,
                maxRuns = 20,
                createdBy = "alice",
                pauseReason = (string?)null,
                pullRequestUrl = (string?)null,
                createdUtc = DateTime.UtcNow,
                updatedUtc = DateTime.UtcNow,
            },
            dag = new
            {
                version = 1,
                hash,
                origin = "Rules",
                packages = new[]
                {
                    new
                    {
                        id = "055-01",
                        title = "First",
                        role = "implementer",
                        tier = "T1",
                        cli = (string?)null,
                        dependsOn = Array.Empty<string>(),
                        filesScope = new[] { "src/a/**" },
                        readScope = Array.Empty<string>(),
                        timeoutMinutes = 30,
                        body = "# x",
                        repoAlias = (string?)null,
                        candidates = 1,
                    },
                },
                issues = Array.Empty<object>(),
                estimate = (object?)null,
                createdUtc = DateTime.UtcNow,
            },
            packages = Array.Empty<object>(),
        };

    [Fact]
    public async Task Create_posts_the_request_and_prints_the_hash_to_approve()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, Detail(hash: "deadbeef"))
        );
        var plan = Path.Combine(_tmp.Path, "plan.md");
        await File.WriteAllTextAsync(plan, "# Plan\n- **Trạng thái:** approved\n");

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            "create",
            "--project",
            Project.ToString(),
            "--source",
            "content",
            "--plan-id",
            "055-x",
            "--content-file",
            plan,
            "--budget",
            "5",
            "--max-runs",
            "20",
            "--repo",
            "api=https://github.com/o/api"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains("deadbeef", r.Out);
        Assert.Contains("state Draft", r.Out);
        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(Base, request.PathAndQuery);
        Assert.Equal(CliHarness.ApiKey, request.Header("X-Api-Key"));
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal("content", body.RootElement.GetProperty("source").GetString());
        Assert.Equal(5m, body.RootElement.GetProperty("budgetUsd").GetDecimal());
        Assert.Equal(
            "api",
            body.RootElement.GetProperty("repos")[0].GetProperty("alias").GetString()
        );
        Assert.DoesNotContain(CliHarness.ApiKey, r.All);
    }

    [Fact]
    public async Task Project_is_required_and_bad_repo_pairs_are_usage_errors()
    {
        var harness = new CliHarness(null);
        Assert.Equal(
            ExitCodes.Usage,
            (await harness.RunAsync("plan", "show", Run.ToString())).Code
        );
        var r = await harness.RunAsync(
            "plan",
            "create",
            "--project",
            Project.ToString(),
            "--budget",
            "1",
            "--max-runs",
            "1",
            "--repo",
            "nonsense"
        );
        Assert.Equal(ExitCodes.Usage, r.Code);
    }

    [Theory]
    [InlineData("pause", "/pause")]
    [InlineData("resume", "/resume")]
    [InlineData("cancel", "/cancel")]
    [InlineData("replan", "/replan")]
    public async Task Control_commands_post_to_the_matching_endpoint(string verb, string suffix)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Paused"))
        );
        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            verb,
            Run.ToString(),
            "--project",
            Project.ToString()
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        var request = Assert.Single(server.Requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal($"{Base}/{Run}{suffix}", request.PathAndQuery);
    }

    [Theory]
    [InlineData("retry")]
    [InlineData("skip")]
    public async Task Package_commands_target_the_package_endpoint(string verb)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Paused"))
        );
        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            verb,
            Run.ToString(),
            "055-03",
            "--project",
            Project.ToString()
        );
        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal(
            $"{Base}/{Run}/packages/055-03/{verb}",
            Assert.Single(server.Requests).PathAndQuery
        );
    }

    [Fact]
    public async Task Approve_sends_the_exact_hash_and_a_conflict_is_reported()
    {
        await using var ok = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Approved"))
        );
        var approved = await new CliHarness(ok.BaseUri).RunAsync(
            "plan",
            "approve",
            Run.ToString(),
            "--project",
            Project.ToString(),
            "--hash",
            new string('a', 64)
        );
        Assert.Equal(ExitCodes.Ok, approved.Code);
        using (var body = JsonDocument.Parse(Assert.Single(ok.Requests).Body))
            Assert.Equal(
                new string('a', 64),
                body.RootElement.GetProperty("expectedHash").GetString()
            );

        await using var conflict = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Problem(
                    ctx,
                    409,
                    "Plan run conflict",
                    "The DAG changed since it was reviewed; reload it."
                )
        );
        var refused = await new CliHarness(conflict.BaseUri).RunAsync(
            "plan",
            "approve",
            Run.ToString(),
            "--project",
            Project.ToString(),
            "--hash",
            "x"
        );
        Assert.Equal(ExitCodes.Error, refused.Code);
        Assert.Contains("conflict", refused.Err);
    }

    [Theory]
    [InlineData("Completed", 0)]
    [InlineData("Failed", 3)]
    [InlineData("Cancelled", 4)]
    [InlineData("Paused", 1)]
    public async Task Run_follows_the_events_and_exits_with_the_final_state(
        string state,
        int expected
    )
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                if (ctx.Request.Path.Value!.EndsWith("/events", StringComparison.Ordinal))
                {
                    await FakeApiServer.BeginSse(ctx);
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            sequence = 1,
                            kind = "plan.created",
                            data = new { },
                        },
                        "plan.created"
                    );
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            sequence = 2,
                            kind = "plan.completed",
                            data = new { },
                        },
                        "plan.completed"
                    );
                    return;
                }
                await FakeApiServer.Json(ctx, 200, Detail(state));
            }
        );
        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            "run",
            Run.ToString(),
            "--project",
            Project.ToString()
        );

        Assert.Equal(expected, r.Code);
        Assert.Contains("#1 plan.created", r.Out);
        Assert.Contains("#2 plan.completed", r.Out);
    }

    [Fact]
    public async Task Export_writes_package_files_and_refuses_unsafe_names()
    {
        const string content = "---\nid: 055-01\n---\nbody";
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, new[] { new { name = "055-01.md", content } })
        );
        var dir = Path.Combine(_tmp.Path, "out");
        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            "export",
            Run.ToString(),
            "--project",
            Project.ToString(),
            "--out",
            dir
        );
        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(dir, "055-01.md")));

        await using var evil = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(ctx, 200, new[] { new { name = "../escape.md", content = "x" } })
        );
        var bad = await new CliHarness(evil.BaseUri).RunAsync(
            "plan",
            "export",
            Run.ToString(),
            "--project",
            Project.ToString(),
            "--out",
            Path.Combine(_tmp.Path, "o2")
        );
        Assert.NotEqual(ExitCodes.Ok, bad.Code);
        Assert.False(File.Exists(Path.Combine(_tmp.Path, "escape.md")));
    }

    [Fact]
    public async Task Import_sends_the_package_files_and_skips_readme_and_underscore_files()
    {
        var dir = Path.Combine(_tmp.Path, "in");
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "055-01.md"), "package one");
        await File.WriteAllTextAsync(Path.Combine(dir, "README.md"), "skip");
        await File.WriteAllTextAsync(Path.Combine(dir, "_notes.md"), "skip");
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail())
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "plan",
            "import",
            Run.ToString(),
            "--project",
            Project.ToString(),
            "--from",
            dir,
            "--expected-version",
            "1"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        var request = Assert.Single(server.Requests);
        Assert.Equal($"{Base}/{Run}/packages/import", request.PathAndQuery);
        using var body = JsonDocument.Parse(request.Body);
        Assert.Equal(1, body.RootElement.GetProperty("expectedVersion").GetInt32());
        var files = body.RootElement.GetProperty("files");
        Assert.Equal(1, files.GetArrayLength());
        Assert.Equal("055-01.md", files[0].GetProperty("name").GetString());
    }
}
