using System.Text.Json;
using Hrm.Cli;
using Hrm.Tests.Workspace;
using Microsoft.AspNetCore.Http;

namespace Hrm.Tests.Cli;

/// <summary>Parser, mã thoát và đầu ra của từng lệnh aitask chống server giả (HTTP thật).</summary>
public class AitaskCommandTests : IDisposable
{
    private static readonly Guid Id = Guid.Parse("0f0f0f0f-1111-2222-3333-444444444444");
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    private static object Detail(
        string status,
        string? summary = null,
        object[]? runs = null,
        string? title = "Add class B"
    ) =>
        new
        {
            id = Id,
            status,
            summary,
            title,
            repoUrl = "https://x/y.git",
            branch = "main",
            mode = "implement",
            runs = runs ?? Array.Empty<object>(),
        };

    private static object Run(string status, string? resultJson = null, string? error = null) =>
        new
        {
            id = Guid.NewGuid(),
            packageId = "WR-1",
            cli = "claude",
            model = "sonnet",
            tier = "T2",
            status,
            startedUtc = new DateTime(2026, 10, 10, 1, 0, 0, DateTimeKind.Utc),
            endedUtc = new DateTime(2026, 10, 10, 1, 0, 42, DateTimeKind.Utc),
            resultJson,
            errorMessage = error,
            routingSource = "Rule",
        };

    private const string ResultJson = """
        {"schema_version":"1.0","package_id":"WR-1","status":"completed","summary":"added class B",
         "files_changed":[{"path":"src/b.cs","change":"added"}],
         "verification":[{"command":"dotnet build","exit_code":0,"passed":true},{"command":"dotnet test","exit_code":1,"passed":false}],
         "acceptance":[{"criterion":"c1","met":true,"evidence":"e"},{"criterion":"c2","met":false,"evidence":"e"}],
         "blockers":["needs review"],"followups":["add tests"]}
        """;

    // ---------- parser / sử dụng ----------

    [Fact]
    public async Task NoArguments_PrintsHelpAndExitsWithUsage()
    {
        var r = await new CliHarness(null).RunAsync();

        Assert.Equal(ExitCodes.Usage, r.Code);
        foreach (
            var command in new[]
            {
                "submit",
                "status",
                "list",
                "result",
                "watch",
                "cancel",
                "retry",
                "login",
            }
        )
            Assert.Contains(command, r.Err);
    }

    [Fact]
    public async Task Help_ExitsZero_AndDocumentsEveryCommand()
    {
        var r = await new CliHarness(null).RunAsync("--help");

        Assert.Equal(ExitCodes.Ok, r.Code);
        foreach (
            var command in new[]
            {
                "submit",
                "status",
                "list",
                "result",
                "watch",
                "cancel",
                "retry",
                "login",
                "logout",
                "config",
                "completion",
            }
        )
            Assert.Contains(command, r.Out);
    }

    [Theory]
    [InlineData("submit", "--help", "--wait")]
    [InlineData("retry", "--help", "append")]
    [InlineData("list", "--help", "--status")]
    public async Task SubcommandHelp_ListsItsOptions(string command, string flag, string expected)
    {
        var r = await new CliHarness(null).RunAsync(command, flag);

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains(expected, r.Out);
    }

    [Theory]
    [InlineData("bogus")]
    [InlineData("status", "not-a-guid")]
    [InlineData("status")]
    [InlineData("submit")]
    [InlineData("list", "--take", "0")]
    [InlineData("list", "--take", "101")]
    [InlineData("list", "--skip", "-1")]
    [InlineData("list", "--status", "Bogus")]
    [InlineData("submit", "x", "--mode", "weird")]
    [InlineData("retry", "0f0f0f0f-1111-2222-3333-444444444444", "--mode", "bogus")]
    [InlineData("submit", "x", "--timeout", "-5")]
    [InlineData("watch", "0f0f0f0f-1111-2222-3333-444444444444", "--poll", "0")]
    [InlineData("completion", "fish")]
    public async Task BadArguments_ExitWithUsageCode_BeforeAnyNetworkCall(params string[] args)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, new { })
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(args);

        Assert.Equal(ExitCodes.Usage, r.Code);
        Assert.StartsWith("error:", r.Err.TrimStart());
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(null, "API url is not configured")]
    [InlineData("localhost:5140", "not a valid http(s) address")]
    [InlineData("ftp://host/", "not a valid http(s) address")]
    public async Task MissingOrInvalidUrl_IsUsageError(string? url, string message)
    {
        var harness = new CliHarness(null);
        if (url is not null)
            harness.Env["AITASK_URL"] = url;

        var r = await harness.RunAsync("status", Id.ToString());

        Assert.Equal(ExitCodes.Usage, r.Code);
        Assert.Contains(message, r.Err);
    }

    [Fact]
    public async Task UrlOption_BeatsEnvironment()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Queued"))
        );
        var harness = new CliHarness(FakeApiServer.ClosedAddress()); // env trỏ tới cổng đóng

        var r = await harness.RunAsync("status", Id.ToString(), "--url", server.BaseUri.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code);
    }

    // ---------- status / list / result ----------

    [Fact]
    public async Task Status_PrintsHumanSummary_AndRunsTable()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    Detail(
                        "Failed",
                        "AI CLI exited with code 2",
                        new[] { Run("Failed", error: "boom") }
                    )
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("status", Id.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code); // status là truy vấn: luôn 0 khi tìm thấy
        Assert.Contains("status: Failed", r.Out);
        Assert.Contains("title: Add class B", r.Out);
        Assert.Contains("repo: https://x/y.git @ main", r.Out);
        Assert.Contains("summary: AI CLI exited with code 2", r.Out);
        Assert.Contains("claude/sonnet", r.Out);
        Assert.Contains("42s", r.Out);
        Assert.Contains("error: boom", r.Out);
    }

    [Fact]
    public async Task Status_Json_IsTheServerPayloadVerbatim()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Running"))
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("status", Id.ToString(), "--json");

        using var doc = JsonDocument.Parse(r.Out);
        Assert.Equal("Running", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(Id.ToString(), doc.RootElement.GetProperty("id").GetString());
    }

    [Fact]
    public async Task Status_NotFound_ExitsWithGeneralError()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, 404, "Not Found")
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("status", Id.ToString());

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Contains("request not found", r.Err);
    }

    [Fact]
    public async Task List_PrintsTable_WithPagingHint()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        items = new[]
                        {
                            new
                            {
                                id = Id,
                                title = "First job",
                                status = "Running",
                                summary = (string?)null,
                                updatedUtc = new DateTime(2026, 10, 10, 8, 30, 0, DateTimeKind.Utc),
                            },
                            new
                            {
                                id = Guid.NewGuid(),
                                title = "Second\tjob \u001b[31mred",
                                status = "Completed",
                                summary = (string?)"ok",
                                updatedUtc = new DateTime(2026, 10, 9, 8, 30, 0, DateTimeKind.Utc),
                            },
                        },
                        total = 57,
                        skip = 0,
                        take = 2,
                    }
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "list",
            "--take",
            "2",
            "--status",
            "running"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        var lines = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("ID", lines[0]);
        Assert.Contains("STATUS", lines[0]);
        Assert.Contains("TITLE", lines[0]);
        Assert.Contains(Id.ToString(), lines[1]);
        Assert.Contains("Running", lines[1]);
        Assert.Contains("2026-10-10 08:30:00", lines[1]);
        Assert.DoesNotContain('\u001b', r.Out); // ký tự điều khiển từ dữ liệu bị vô hiệu
        Assert.Contains("showing 1-2 of 57; use --skip 2", r.Err);
        Assert.Equal(
            "/api/work-requests?skip=0&take=2&status=Running",
            server.Requests[0].PathAndQuery
        );
    }

    [Fact]
    public async Task List_Empty_SaysSoOnStderr()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        items = Array.Empty<object>(),
                        total = 0,
                        skip = 0,
                        take = 20,
                    }
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("list");

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Empty(r.Out);
        Assert.Contains("no requests found", r.Err);
    }

    [Theory]
    [InlineData("Completed", ExitCodes.Ok)]
    [InlineData("Failed", ExitCodes.Failed)]
    [InlineData("Cancelled", ExitCodes.Cancelled)]
    [InlineData("Running", ExitCodes.Error)]
    [InlineData("Queued", ExitCodes.Error)]
    [InlineData("Cancelling", ExitCodes.Error)]
    public async Task Result_ExitCodeFollowsFinalState(string status, int expected)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail(status))
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("result", Id.ToString());

        Assert.Equal(expected, r.Code);
        Assert.Contains($"status: {status}", r.Out);
        if (expected == ExitCodes.Error)
            Assert.Contains("still", r.Err);
    }

    [Fact]
    public async Task Result_RendersFilesChecksAndBlockers()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    Detail("Completed", "added class B", new[] { Run("Completed", ResultJson) })
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("result", Id.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains("files changed:", r.Out);
        Assert.Contains("added     src/b.cs", r.Out);
        Assert.Contains("pass  dotnet build (exit 0)", r.Out);
        Assert.Contains("FAIL  dotnet test (exit 1)", r.Out);
        Assert.Contains("acceptance: 1/2 criteria met", r.Out);
        Assert.Contains("- needs review", r.Out);
        Assert.Contains("- add tests", r.Out);
    }

    [Fact]
    public async Task Result_Out_WritesIndentedResultJson_OfTheCompletedRun()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    Detail(
                        "Completed",
                        "added class B",
                        new[] { Run("Failed", "{\"old\":true}"), Run("Completed", ResultJson) }
                    )
                )
        );
        var file = Path.Combine(_tmp.Path, "result.json");

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "result",
            Id.ToString(),
            "--out",
            file
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        var text = File.ReadAllText(file);
        Assert.Contains("\n", text.TrimEnd()); // đã thụt lề, không còn một dòng
        using var doc = JsonDocument.Parse(text);
        Assert.Equal("added class B", doc.RootElement.GetProperty("summary").GetString());
        Assert.Contains("saved result.json", r.Err);
    }

    [Fact]
    public async Task Result_Out_WithoutResultJson_FailsAndWritesNothing()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Queued"))
        );
        var file = Path.Combine(_tmp.Path, "none.json");

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "result",
            Id.ToString(),
            "--out",
            file
        );

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.False(File.Exists(file));
        Assert.Contains("no result.json is available", r.Err);
    }

    // ---------- submit ----------

    [Fact]
    public async Task Submit_SendsBodyAndIdempotencyKey_AndPrintsOnlyTheId()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id, correlationId = "c" })
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "submit",
            "Add class B\nwith details",
            "--repo",
            "https://x/y.git",
            "--branch",
            "dev",
            "--mode",
            "analyze"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal(Id.ToString(), r.Out.Trim());
        var req = Assert.Single(server.Requests);
        Assert.Equal("POST", req.Method);
        Assert.False(string.IsNullOrWhiteSpace(req.Header("Idempotency-Key")));
        using var body = JsonDocument.Parse(req.Body);
        Assert.Equal("Add class B", body.RootElement.GetProperty("title").GetString());
        Assert.Equal(
            "Add class B\nwith details",
            body.RootElement.GetProperty("description").GetString()
        );
        Assert.Equal("https://x/y.git", body.RootElement.GetProperty("repoUrl").GetString());
        Assert.Equal("dev", body.RootElement.GetProperty("branch").GetString());
        Assert.Equal("analyze", body.RootElement.GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Submit_UsesGivenIdempotencyKeyAndTitle_AndJsonOutput()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id })
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "submit",
            "do it",
            "--title",
            "My title",
            "--idempotency-key",
            "retry-safe-1",
            "--json"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        using var doc = JsonDocument.Parse(r.Out);
        Assert.Equal(Id.ToString(), doc.RootElement.GetProperty("id").GetString());
        Assert.Equal("retry-safe-1", server.Requests[0].Header("Idempotency-Key"));
        Assert.Contains("\"title\":\"My title\"", server.Requests[0].Body);
    }

    [Fact]
    public async Task Submit_Dash_ReadsPromptFromStdin()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id })
        );
        var harness = new CliHarness(server.BaseUri) { Stdin = "  piped prompt \nsecond line" };

        var r = await harness.RunAsync("submit", "-");

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains(
            "\"description\":\"  piped prompt \\nsecond line\"",
            server.Requests[0].Body
        );
        Assert.Contains("\"title\":\"piped prompt\"", server.Requests[0].Body);
    }

    [Theory]
    [InlineData("   ", "the prompt is empty")]
    [InlineData(null, "the prompt is empty")]
    public async Task Submit_EmptyPrompt_IsUsageError(string? stdin, string message)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id })
        );
        var harness = new CliHarness(server.BaseUri) { Stdin = stdin };

        var r = await harness.RunAsync("submit", "-");

        Assert.Equal(ExitCodes.Usage, r.Code);
        Assert.Contains(message, r.Err);
        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Submit_PromptOrTitleOverServerLimits_IsRejectedLocally()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id })
        );
        var harness = new CliHarness(server.BaseUri);

        var longPrompt = await harness.RunAsync("submit", new string('x', 20001));
        var longTitle = await harness.RunAsync("submit", "ok", "--title", new string('t', 201));

        Assert.Equal(ExitCodes.Usage, longPrompt.Code);
        Assert.Contains("too long", longPrompt.Err);
        Assert.Equal(ExitCodes.Usage, longTitle.Code);
        Assert.Empty(server.Requests);
    }

    [Theory]
    [InlineData(400, ExitCodes.Usage)]
    [InlineData(401, ExitCodes.Network)]
    [InlineData(403, ExitCodes.Network)]
    [InlineData(429, ExitCodes.Network)]
    [InlineData(500, ExitCodes.Network)]
    [InlineData(409, ExitCodes.Error)]
    public async Task Submit_HttpErrors_MapToExitCodes(int status, int expected)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, status, "Nope")
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("submit", "do it");

        Assert.Equal(expected, r.Code);
        Assert.StartsWith("error:", r.Err);
        Assert.Empty(r.Out);
    }

    [Fact]
    public async Task UnreachableApi_ExitsWithNetworkCode()
    {
        var r = await new CliHarness(FakeApiServer.ClosedAddress()).RunAsync(
            "status",
            Id.ToString()
        );

        Assert.Equal(ExitCodes.Network, r.Code);
        Assert.Contains("cannot reach the API", r.Err);
    }

    [Fact]
    public async Task Submit_Wait_FollowsEventStream_ThenPrintsResult()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                if (ctx.Request.Method == "POST")
                {
                    await FakeApiServer.Json(ctx, 201, new { id = Id });
                }
                else if (ctx.Request.Path.Value!.EndsWith("/events"))
                {
                    await FakeApiServer.BeginSse(ctx);
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Queued",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Running",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Completed",
                            summary = "added class B",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                }
                else
                {
                    await FakeApiServer.Json(
                        ctx,
                        200,
                        Detail("Completed", "added class B", new[] { Run("Completed", ResultJson) })
                    );
                }
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("submit", "do it", "--wait");

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains($"submitted {Id}", r.Err);
        Assert.Contains("status: Queued", r.Err);
        Assert.Contains("status: Running", r.Err);
        Assert.Contains("status: Completed", r.Out); // kết quả cuối ra stdout
        Assert.Contains("src/b.cs", r.Out);
    }

    [Fact]
    public async Task Submit_Wait_FailedRequest_ExitsWithFailedCode()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                if (ctx.Request.Method == "POST")
                    await FakeApiServer.Json(ctx, 201, new { id = Id });
                else if (ctx.Request.Path.Value!.EndsWith("/events"))
                {
                    await FakeApiServer.BeginSse(ctx);
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Failed",
                            summary = "boom",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                }
                else
                    await FakeApiServer.Json(
                        ctx,
                        200,
                        Detail("Failed", "boom", new[] { Run("Failed", error: "boom") })
                    );
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "submit",
            "do it",
            "--wait",
            "--json"
        );

        Assert.Equal(ExitCodes.Failed, r.Code);
        using var doc = JsonDocument.Parse(r.Out); // --json: stdout chỉ có kết quả
        Assert.Equal("Failed", doc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Submit_Wait_TimesOut_WithGeneralError()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                if (ctx.Request.Method == "POST")
                {
                    await FakeApiServer.Json(ctx, 201, new { id = Id });
                    return;
                }
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Running",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
                await Task.Delay(TimeSpan.FromSeconds(30), ctx.RequestAborted);
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync(
            "submit",
            "do it",
            "--wait",
            "--timeout",
            "1"
        );

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Contains("timed out after 1s", r.Err);
        Assert.Contains("last status: Running", r.Err);
    }

    // ---------- watch ----------

    [Theory]
    [InlineData("Completed", ExitCodes.Ok)]
    [InlineData("Failed", ExitCodes.Failed)]
    [InlineData("Cancelled", ExitCodes.Cancelled)]
    public async Task Watch_PrintsTransitions_AndExitsByFinalState(string final, int expected)
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Queued",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Running",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = final,
                        summary = "the end",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("watch", Id.ToString());

        Assert.Equal(expected, r.Code);
        var lines = r
            .Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r'))
            .ToArray();
        Assert.Equal(
            new[] { "status: Queued", "status: Running", $"status: {final}", "summary: the end" },
            lines
        );
    }

    [Fact]
    public async Task Watch_Json_EmitsOneEventPerLine()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Running",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Completed",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("watch", Id.ToString(), "--json");

        var lines = r.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.All(lines, l => JsonDocument.Parse(l).Dispose());
    }

    [Fact]
    public async Task Watch_ReconnectsAfterDrop_AndReportsItOnStderr()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                await FakeApiServer.BeginSse(ctx);
                if (index == 0)
                {
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Running",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                    await FakeApiServer.AbortAsync(ctx);
                    return;
                }
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Completed",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
            }
        );
        var harness = new CliHarness(server.BaseUri);

        var r = await harness.RunAsync("watch", Id.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains("reconnecting in 1s", r.Err);
        Assert.Contains("status: Completed", r.Out);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, harness.Delays);
    }

    [Fact]
    public async Task Watch_GivesUpAfterTooManyFailures_WithNetworkCode()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, 503, "down")
        );
        var harness = new CliHarness(server.BaseUri)
        {
            Watch = new Hrm.Cli.Client.WatchOptions { MaxReconnects = 3 },
        };

        var r = await harness.RunAsync("watch", Id.ToString());

        Assert.Equal(ExitCodes.Network, r.Code);
        Assert.Equal(4, server.Requests.Count);
        Assert.Contains("the API failed (503)", r.Err);
    }

    [Fact]
    public async Task Watch_UnknownRequest_ExitsWithGeneralError_WithoutRetrying()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, 404, "Not Found")
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("watch", Id.ToString());

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task Watch_Interrupted_ExitsWith130()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(
                    ctx,
                    new
                    {
                        id = Id,
                        status = "Running",
                        updatedUtc = DateTime.UtcNow,
                    }
                );
                await Task.Delay(TimeSpan.FromSeconds(30), ctx.RequestAborted);
            }
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

        var r = await new CliHarness(server.BaseUri).RunAsync(cts.Token, "watch", Id.ToString());

        Assert.Equal(AitaskApp.ExitInterrupted, r.Code);
    }

    // ---------- cancel / retry ----------

    [Fact]
    public async Task Cancel_Accepted_PrintsConfirmation()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 202, new { id = Id })
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("cancel", Id.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal($"cancelling {Id}", r.Out.Trim());
        Assert.Equal("POST", server.Requests[0].Method);
        Assert.EndsWith("/cancel", server.Requests[0].PathAndQuery);
    }

    [Fact]
    public async Task Cancel_Conflict_ExitsWithGeneralError()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Problem(
                    ctx,
                    409,
                    "Invalid state transition",
                    "Cannot transition WorkRequest from Completed to Cancelling."
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("cancel", Id.ToString());

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Contains("Cannot transition WorkRequest from Completed", r.Err);
    }

    [Theory]
    [InlineData("Cancelled", ExitCodes.Ok)]
    [InlineData("Completed", ExitCodes.Error)] // xong trước khi kịp huỷ
    [InlineData("Failed", ExitCodes.Failed)]
    public async Task Cancel_Wait_WaitsForTerminalState(string final, int expected)
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                if (ctx.Request.Method == "POST")
                    await FakeApiServer.Json(ctx, 202, new { id = Id });
                else if (ctx.Request.Path.Value!.EndsWith("/events"))
                {
                    await FakeApiServer.BeginSse(ctx);
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = "Cancelling",
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                    await FakeApiServer.SseEvent(
                        ctx,
                        new
                        {
                            id = Id,
                            status = final,
                            updatedUtc = DateTime.UtcNow,
                        }
                    );
                }
                else
                    await FakeApiServer.Json(ctx, 200, Detail(final));
            }
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("cancel", Id.ToString(), "--wait");

        Assert.Equal(expected, r.Code);
        Assert.Contains($"status: {final}", r.Out);
    }

    [Theory]
    [InlineData("append", "Requeue")]
    [InlineData("new", "NewRequest")]
    [InlineData(null, "Requeue")]
    public async Task Retry_MapsModeAndPrintsTheIdToFollow(string? mode, string apiMode)
    {
        var newId = Guid.NewGuid();
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 202, new { id = newId })
        );
        var args = mode is null
            ? new[] { "retry", Id.ToString() }
            : new[] { "retry", Id.ToString(), "--mode", mode };

        var r = await new CliHarness(server.BaseUri).RunAsync(args);

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal(newId.ToString(), r.Out.Trim());
        Assert.Equal(
            $"/api/work-requests/{Id}/retry?mode={apiMode}",
            server.Requests[0].PathAndQuery
        );
    }

    [Fact]
    public async Task Retry_OfNonTerminalRequest_ReportsConflict()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Problem(
                    ctx,
                    409,
                    "Invalid state transition",
                    "Only Failed or Cancelled requests can be retried (current: Running)."
                )
        );

        var r = await new CliHarness(server.BaseUri).RunAsync("retry", Id.ToString());

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Contains("Only Failed or Cancelled", r.Err);
    }

    // ---------- bảo mật khoá ----------

    [Fact]
    public async Task ApiKey_NeverAppearsInOutput_AcrossSuccessAndFailure()
    {
        await using var ok = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Running"))
        );
        await using var denied = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Problem(ctx, 401, "Unauthorized", $"bad key {CliHarness.ApiKey}")
        );
        var results = new List<CliResult>
        {
            await new CliHarness(ok.BaseUri).RunAsync("status", Id.ToString()),
            await new CliHarness(ok.BaseUri).RunAsync("status", Id.ToString(), "--json"),
            await new CliHarness(denied.BaseUri).RunAsync("status", Id.ToString()),
            await new CliHarness(denied.BaseUri).RunAsync("submit", "x"),
            await new CliHarness(ok.BaseUri).RunAsync("config"),
            await new CliHarness(ok.BaseUri).RunAsync("config", "--json"),
            await new CliHarness(FakeApiServer.ClosedAddress())
            {
                Watch = new Hrm.Cli.Client.WatchOptions { MaxReconnects = 1 },
            }.RunAsync("watch", Id.ToString()),
        };

        Assert.All(results, r => Assert.DoesNotContain(CliHarness.ApiKey, r.All));
        // Server cố ý lặp lại khoá trong detail: client không hiển thị detail của 401.
        Assert.Contains("authentication failed (401)", results[2].Err);
    }

    [Fact]
    public async Task ApiKeyOption_WarnsAboutShellHistory_ButStillWorks()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Queued"))
        );
        var harness = new CliHarness(server.BaseUri);
        harness.Env.Remove("AITASK_API_KEY");

        var r = await harness.RunAsync("status", Id.ToString(), "--api-key", "cli-key-777");

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains("--api-key is visible in shell history", r.Err);
        Assert.DoesNotContain("cli-key-777", r.All);
        Assert.Equal("cli-key-777", server.Requests[0].Header("X-Api-Key"));
    }

    [Fact]
    public async Task PlainHttpToRemoteHost_WarnsBeforeSendingTheKey()
    {
        // Handler giả trả về ngay: không cần DNS/mạng thật cho một host không phải loopback.
        var http = new HttpClient(
            new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.NotFound))
        );
        var harness = new CliHarness(null, http);
        harness.Env["AITASK_URL"] = "http://aitask-host.example/";

        var r = await harness.RunAsync("status", Id.ToString());

        Assert.Contains("over plain http to aitask-host.example", r.Err);
        Assert.DoesNotContain(CliHarness.ApiKey, r.All);

        harness.Env["AITASK_URL"] = "https://aitask-host.example/";
        Assert.DoesNotContain("plain http", (await harness.RunAsync("status", Id.ToString())).Err);
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
            _respond = respond;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        ) => Task.FromResult(_respond(request));
    }

    // ---------- login / logout / config ----------

    private string ConfigPath => Path.Combine(_tmp.Path, ".aitask", "config.json");

    [Fact]
    public async Task Login_VerifiesCredentials_ThenSavesConfig_WithoutEchoingTheKey()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        items = Array.Empty<object>(),
                        total = 0,
                        skip = 0,
                        take = 1,
                    }
                )
        );
        var harness = new CliHarness(null) { ConfigPath = ConfigPath, Secret = "typed-secret-key" };
        harness.Env.Remove("AITASK_API_KEY"); // nếu không, env sẽ thắng ô nhập tay

        var r = await harness.RunAsync("login", "--url", server.BaseUri.ToString());

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.DoesNotContain("typed-secret-key", r.All);
        Assert.Equal("typed-secret-key", server.Requests[0].Header("X-Api-Key"));
        var saved = JsonDocument.Parse(File.ReadAllText(ConfigPath)).RootElement;
        Assert.Equal(server.BaseUri.ToString(), saved.GetProperty("url").GetString());
        Assert.Equal("typed-secret-key", saved.GetProperty("apiKey").GetString());

        // Lệnh sau đó dùng được cấu hình đã lưu mà không cần env.
        await using var status = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 200, Detail("Queued"))
        );
        var again = new CliHarness(null) { ConfigPath = ConfigPath };
        again.Env.Remove("AITASK_API_KEY");
        again.Env.Remove("AITASK_URL");
        again.Env["AITASK_URL"] = status.BaseUri.ToString(); // env ưu tiên hơn file cho URL, khoá lấy từ file
        var s = await again.RunAsync("status", Id.ToString());
        Assert.True(s.Code == ExitCodes.Ok, s.All);
        Assert.Equal("typed-secret-key", status.Requests[0].Header("X-Api-Key"));
    }

    [Fact]
    public async Task Login_WithRejectedKey_SavesNothing()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, 401, "Unauthorized")
        );
        var harness = new CliHarness(null) { ConfigPath = ConfigPath, Secret = "wrong-key" };
        harness.Env.Remove("AITASK_API_KEY");

        var r = await harness.RunAsync("login", "--url", server.BaseUri.ToString());

        Assert.Equal(ExitCodes.Network, r.Code);
        Assert.Contains("login failed", r.Err);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Login_NoVerify_SavesEvenWhenServerIsDown()
    {
        var harness = new CliHarness(null) { ConfigPath = ConfigPath, Secret = "offline-key" };
        harness.Env.Remove("AITASK_API_KEY");

        var r = await harness.RunAsync(
            "login",
            "--url",
            "https://aitask.example.com/",
            "--no-verify",
            "--json"
        );

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Equal(
            "offline-key",
            JsonDocument
                .Parse(File.ReadAllText(ConfigPath))
                .RootElement.GetProperty("apiKey")
                .GetString()
        );
        Assert.DoesNotContain("offline-key", r.All);
    }

    [Fact]
    public async Task Login_WithoutAnyKey_IsUsageError()
    {
        var harness = new CliHarness(null) { ConfigPath = ConfigPath, Secret = "" };
        harness.Env.Remove("AITASK_API_KEY");

        var r = await harness.RunAsync(
            "login",
            "--url",
            "https://aitask.example.com/",
            "--no-verify"
        );

        Assert.Equal(ExitCodes.Usage, r.Code);
        Assert.False(File.Exists(ConfigPath));
    }

    [Fact]
    public async Task Logout_RemovesKeyButKeepsUrl()
    {
        var harness = new CliHarness(null) { ConfigPath = ConfigPath, Secret = "k-to-remove" };
        harness.Env.Remove("AITASK_API_KEY");
        await harness.RunAsync("login", "--url", "https://aitask.example.com/", "--no-verify");

        var r = await harness.RunAsync("logout");

        Assert.Equal(ExitCodes.Ok, r.Code);
        var saved = JsonDocument.Parse(File.ReadAllText(ConfigPath)).RootElement;
        Assert.Equal("https://aitask.example.com/", saved.GetProperty("url").GetString());
        Assert.True(
            !saved.TryGetProperty("apiKey", out var key) || key.ValueKind == JsonValueKind.Null
        );
        Assert.DoesNotContain("k-to-remove", File.ReadAllText(ConfigPath));

        var again = await harness.RunAsync("logout");
        Assert.Contains("not logged in", again.Out);
    }

    [Fact]
    public async Task Config_ShowsSourcesButNeverTheKey()
    {
        new Hrm.Cli.Config.ConfigStore(ConfigPath).Save(
            new Hrm.Cli.Config.StoredConfig("https://file.example/", "file-key-xyz")
        );
        var harness = new CliHarness(null) { ConfigPath = ConfigPath };
        harness.Env.Remove("AITASK_API_KEY");
        harness.Env["AITASK_URL"] = "https://env.example/";

        var text = await harness.RunAsync("config");
        var json = await harness.RunAsync("config", "--json");

        Assert.Contains("https://env.example/  [env]", text.Out);
        Assert.Contains("api key: set  [file]", text.Out);
        Assert.DoesNotContain("file-key-xyz", text.All + json.All);
        using var doc = JsonDocument.Parse(json.Out);
        Assert.Equal("env", doc.RootElement.GetProperty("urlSource").GetString());
        Assert.Equal("file", doc.RootElement.GetProperty("apiKeySource").GetString());
        Assert.Equal("set", doc.RootElement.GetProperty("apiKey").GetString());
    }

    [Fact]
    public async Task CorruptConfigFile_IsReportedClearly()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ConfigPath)!);
        File.WriteAllText(ConfigPath, "{ broken");
        var harness = new CliHarness(null) { ConfigPath = ConfigPath };

        var r = await harness.RunAsync("status", Id.ToString());

        Assert.Equal(ExitCodes.Error, r.Code);
        Assert.Contains("not valid JSON", r.Err);
    }

    // ---------- completion ----------

    [Theory]
    [InlineData("bash", "complete -F _aitask_complete aitask")]
    [InlineData("zsh", "compdef _aitask aitask")]
    [InlineData("powershell", "Register-ArgumentCompleter -Native -CommandName 'aitask'")]
    public async Task Completion_GeneratesScriptsFromTheCommandTree(string shell, string marker)
    {
        var r = await new CliHarness(null).RunAsync("completion", shell);

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains(marker, r.Out);
        foreach (
            var command in new[]
            {
                "submit",
                "status",
                "list",
                "result",
                "watch",
                "cancel",
                "retry",
                "login",
            }
        )
            Assert.Contains(command, r.Out);
        Assert.Contains("Queued", r.Out); // giá trị của --status
        Assert.Contains("--wait", r.Out);
        Assert.DoesNotContain("\r", r.Out); // script shell phải dùng LF
    }
}
