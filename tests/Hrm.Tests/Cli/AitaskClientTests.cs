using Hrm.Cli.Client;
using Hrm.Contracts.WorkRequests;
using Microsoft.AspNetCore.Http;

namespace Hrm.Tests.Cli;

/// <summary>Typed client chống server giả thật: 200/401/403/404/409/400/429/500, mất kết nối, phản hồi sai định dạng.</summary>
public class AitaskClientTests
{
    private static readonly Guid Id = Guid.Parse("11111111-2222-3333-4444-555555555555");

    private static AitaskClient ClientFor(Uri baseUri, string? key = "k-123") =>
        new(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }, baseUri, key);

    [Fact]
    public async Task Get_Ok_ParsesDto_AndKeepsRawJson()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        id = Id,
                        status = "Running",
                        summary = "working",
                        title = "T",
                        futureField = 42,
                        runs = Array.Empty<object>(),
                    }
                )
        );

        var result = await ClientFor(server.BaseUri).GetAsync(Id, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(WorkRequestState.Running, result.Value!.Status);
        Assert.Equal("working", result.Value.Summary);
        Assert.Contains("futureField", result.Raw); // JSON gốc giữ nguyên trường client chưa biết
    }

    [Fact]
    public async Task Requests_CarryApiKey_ContractVersion_AndUserAgent_ButNeverKeyInUrl()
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

        await ClientFor(server.BaseUri, "my-secret-key")
            .ListAsync(WorkRequestState.Running, 5, 10, default);

        var req = Assert.Single(server.Requests);
        Assert.Equal("GET", req.Method);
        Assert.Equal("/api/work-requests?skip=5&take=10&status=Running", req.PathAndQuery);
        Assert.Equal("my-secret-key", req.Header("X-Api-Key"));
        Assert.Equal(ApiContract.Version, req.Header(ApiContract.VersionHeader));
        Assert.StartsWith("aitask/", req.Header("User-Agent"));
        Assert.DoesNotContain("my-secret-key", req.PathAndQuery);
    }

    [Fact]
    public async Task Create_SendsIdempotencyKey_AndJsonBodyWithoutNulls()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 201, new { id = Id, correlationId = "c" })
        );

        var result = await ClientFor(server.BaseUri)
            .CreateAsync(
                new CreateWorkRequestBody("Title", "Do it", RepoUrl: "https://x/y.git"),
                "idem-1",
                default
            );

        Assert.Equal(Id, result.Value!.Id);
        var req = Assert.Single(server.Requests);
        Assert.Equal("POST", req.Method);
        Assert.Equal("idem-1", req.Header("Idempotency-Key"));
        Assert.Contains("\"title\":\"Title\"", req.Body);
        Assert.Contains("\"repoUrl\":\"https://x/y.git\"", req.Body);
        Assert.DoesNotContain("branch", req.Body);
        Assert.DoesNotContain("null", req.Body);
    }

    [Theory]
    [InlineData(401, ApiErrorKind.Unauthorized, "authentication failed")]
    [InlineData(403, ApiErrorKind.Unauthorized, "permission denied")]
    [InlineData(404, ApiErrorKind.NotFound, "not found")]
    [InlineData(409, ApiErrorKind.Conflict, "Only Failed")]
    [InlineData(400, ApiErrorKind.BadRequest, "rejected")]
    [InlineData(422, ApiErrorKind.BadRequest, "rejected")]
    [InlineData(500, ApiErrorKind.Server, "the API failed (500)")]
    [InlineData(503, ApiErrorKind.Server, "the API failed (503)")]
    [InlineData(418, ApiErrorKind.Unexpected, "418")]
    public async Task ErrorStatus_MapsToKindAndReadableMessage(
        int status,
        ApiErrorKind kind,
        string messagePart
    )
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Problem(
                    ctx,
                    status,
                    "Boom",
                    "Only Failed or Cancelled requests can be retried"
                )
        );

        var result = await ClientFor(server.BaseUri).GetAsync(Id, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(kind, result.Error!.Kind);
        Assert.Equal(status, result.Error.StatusCode);
        Assert.Contains(messagePart, result.Error.Message);
        Assert.DoesNotContain("k-123", result.Error.Message);
    }

    [Fact]
    public async Task ValidationProblem_IncludesFieldErrors()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
            {
                ctx.Response.StatusCode = 400;
                ctx.Response.ContentType = "application/problem+json";
                return ctx.Response.WriteAsync(
                    """{"title":"One or more validation errors occurred.","errors":{"Title":["The Title field is required."]}}"""
                );
            }
        );

        var result = await ClientFor(server.BaseUri)
            .CreateAsync(new CreateWorkRequestBody("", "x"), "k", default);

        Assert.Equal(ApiErrorKind.BadRequest, result.Error!.Kind);
        Assert.Contains("Title: The Title field is required.", result.Error.Message);
    }

    [Fact]
    public async Task RateLimited_ExposesRetryAfter()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
            {
                ctx.Response.StatusCode = 429;
                ctx.Response.Headers.RetryAfter = "7";
                return Task.CompletedTask;
            }
        );

        var result = await ClientFor(server.BaseUri).GetAsync(Id, default);

        Assert.Equal(ApiErrorKind.RateLimited, result.Error!.Kind);
        Assert.Equal(TimeSpan.FromSeconds(7), result.Error.RetryAfter);
        Assert.Contains("retry in 7s", result.Error.Message);
        Assert.True(result.Error.IsRetryable);
    }

    [Fact]
    public async Task ConnectionRefused_IsNetworkError()
    {
        var result = await ClientFor(FakeApiServer.ClosedAddress()).GetAsync(Id, default);

        Assert.Equal(ApiErrorKind.Network, result.Error!.Kind);
        Assert.StartsWith("cannot reach the API", result.Error.Message);
        Assert.True(result.Error.IsRetryable);
    }

    [Fact]
    public async Task HtmlInsteadOfJson_IsUnexpectedResponse()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                ctx.Response.ContentType = "text/html";
                await ctx.Response.WriteAsync("<html>captive portal</html>");
            }
        );

        var result = await ClientFor(server.BaseUri).GetAsync(Id, default);

        Assert.Equal(ApiErrorKind.Unexpected, result.Error!.Kind);
        Assert.Contains("unexpected response", result.Error.Message);
        Assert.False(result.Error.IsRetryable);
    }

    [Fact]
    public async Task Timeout_IsNetworkError()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) => await Task.Delay(TimeSpan.FromSeconds(5), ctx.RequestAborted)
        );
        var client = new AitaskClient(
            new HttpClient { Timeout = TimeSpan.FromMilliseconds(200) },
            server.BaseUri,
            "k"
        );

        var result = await client.GetAsync(Id, default);

        Assert.Equal(ApiErrorKind.Network, result.Error!.Kind);
        Assert.Contains("timed out", result.Error.Message);
    }

    [Fact]
    public async Task UserCancellation_PropagatesInsteadOfBecomingAnError()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) => await Task.Delay(TimeSpan.FromSeconds(5), ctx.RequestAborted)
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ClientFor(server.BaseUri).GetAsync(Id, cts.Token)
        );
    }

    [Fact]
    public async Task BasePathPrefix_IsPreserved()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) =>
                FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        id = Id,
                        status = "Queued",
                        runs = Array.Empty<object>(),
                    }
                ),
            "/hrm"
        );

        // Cố ý bỏ dấu '/' cuối để chắc chắn client tự chuẩn hoá.
        var result = await ClientFor(new Uri(server.BaseUri.ToString().TrimEnd('/')))
            .GetAsync(Id, default);

        Assert.True(result.IsSuccess);
        Assert.Equal($"/hrm/api/work-requests/{Id}", Assert.Single(server.Requests).PathAndQuery);
    }

    [Theory]
    [InlineData(true, "NewRequest")]
    [InlineData(false, "Requeue")]
    public async Task Retry_MapsModeToQuery(bool newRequest, string expected)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 202, new { id = Id })
        );

        var result = await ClientFor(server.BaseUri).RetryAsync(Id, newRequest, default);

        Assert.Equal(Id, result.Value!.Id);
        Assert.Equal(
            $"/api/work-requests/{Id}/retry?mode={expected}",
            Assert.Single(server.Requests).PathAndQuery
        );
    }

    [Fact]
    public async Task Cancel_PostsToCancelEndpoint()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Json(ctx, 202, new { id = Id })
        );

        var result = await ClientFor(server.BaseUri).CancelAsync(Id, default);

        Assert.True(result.IsSuccess);
        var req = Assert.Single(server.Requests);
        Assert.Equal("POST", req.Method);
        Assert.Equal($"/api/work-requests/{Id}/cancel", req.PathAndQuery);
    }
}
