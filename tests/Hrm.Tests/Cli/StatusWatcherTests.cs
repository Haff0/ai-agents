using Hrm.Cli.Client;
using Hrm.Contracts.WorkRequests;
using Microsoft.AspNetCore.Http;

namespace Hrm.Tests.Cli;

/// <summary>Theo dõi SSE: nhận chuỗi trạng thái, tự nối lại khi server ngắt giữa chừng, bỏ cuộc đúng lúc.</summary>
public class StatusWatcherTests
{
    private static readonly Guid Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    private static object Ev(string status, string? summary = null) =>
        new
        {
            id = Id,
            status,
            summary,
            updatedUtc = DateTime.UtcNow,
        };

    private static (
        StatusWatcher Watcher,
        List<WorkRequestState> Seen,
        List<TimeSpan> Delays,
        List<string> Notices
    ) Create(Uri baseUri, WatchOptions? options = null, TimeSpan? idle = null)
    {
        var client = new AitaskClient(
            new HttpClient { Timeout = TimeSpan.FromSeconds(10) },
            baseUri,
            "k"
        )
        {
            SseIdleTimeout = idle ?? TimeSpan.FromSeconds(10),
        };
        var seen = new List<WorkRequestState>();
        var delays = new List<TimeSpan>();
        var notices = new List<string>();
        var watcher = new StatusWatcher(
            client,
            (t, _) =>
            {
                delays.Add(t);
                return Task.CompletedTask;
            },
            options ?? new WatchOptions { MaxReconnects = 5 }
        )
        {
            OnChange = (ev, _) => seen.Add(ev.Status),
            OnNotice = notices.Add,
        };
        return (watcher, seen, delays, notices);
    }

    [Fact]
    public async Task ReceivesFullSequence_AndStopsAtTerminal()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(ctx, Ev("Queued"));
                await FakeApiServer.SseEvent(ctx, Ev("Running"));
                await ctx.Response.WriteAsync(": heartbeat\n\n");
                await FakeApiServer.SseEvent(ctx, Ev("Completed", "all done"));
            }
        );
        var (watcher, seen, delays, _) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(
            new[] { WorkRequestState.Queued, WorkRequestState.Running, WorkRequestState.Completed },
            seen
        );
        Assert.Equal(WorkRequestState.Completed, outcome.Final!.Status);
        Assert.Equal("all done", outcome.Final.Summary);
        Assert.Null(outcome.Error);
        Assert.Empty(delays);
        Assert.Single(server.Requests);
        Assert.Equal("text/event-stream", server.Requests[0].Header("Accept"));
    }

    [Fact]
    public async Task ServerDropsMidStream_ReconnectsWithBackoff_AndDoesNotRepeatStatuses()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                await FakeApiServer.BeginSse(ctx);
                if (index == 0)
                {
                    await FakeApiServer.SseEvent(ctx, Ev("Queued"));
                    await FakeApiServer.SseEvent(ctx, Ev("Running"));
                    await FakeApiServer.AbortAsync(ctx); // ngắt đột ngột như mất mạng
                    return;
                }
                await FakeApiServer.SseEvent(ctx, Ev("Running")); // sau khi nối lại server gửi lại trạng thái hiện tại
                await FakeApiServer.SseEvent(ctx, Ev("Completed"));
            }
        );
        var (watcher, seen, delays, notices) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Completed, outcome.Final!.Status);
        Assert.Equal(
            new[] { WorkRequestState.Queued, WorkRequestState.Running, WorkRequestState.Completed },
            seen
        );
        Assert.Equal(2, server.Requests.Count);
        Assert.Equal(new[] { TimeSpan.FromSeconds(1) }, delays);
        Assert.Contains(notices, n => n.Contains("reconnecting in 1s (1/5)"));
    }

    [Fact]
    public async Task ServerClosesStreamWithoutTerminal_IsTreatedAsDisconnect()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(
                    ctx,
                    Ev(index == 0 ? "Running" : "Failed", index == 0 ? null : "boom")
                );
            }
        );
        var (watcher, seen, _, _) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Failed, outcome.Final!.Status);
        Assert.Equal(new[] { WorkRequestState.Running, WorkRequestState.Failed }, seen);
    }

    [Fact]
    public async Task RepeatedFailuresWithoutProgress_BackOffExponentially_ThenGiveUp()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, 503, "unavailable")
        );
        var (watcher, _, delays, _) = Create(
            server.BaseUri,
            new WatchOptions
            {
                MaxReconnects = 4,
                InitialBackoff = TimeSpan.FromSeconds(1),
                MaxBackoff = TimeSpan.FromSeconds(5),
            }
        );

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Null(outcome.Final);
        Assert.Equal(ApiErrorKind.Server, outcome.Error!.Kind);
        Assert.Equal(new[] { 1, 2, 4, 5 }.Select(s => TimeSpan.FromSeconds(s)), delays); // 1,2,4 rồi chặn ở MaxBackoff=5
        Assert.Equal(5, server.Requests.Count); // lần đầu + 4 lần nối lại
    }

    [Fact]
    public async Task ProgressResetsTheFailureBudget()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                await FakeApiServer.BeginSse(ctx);
                if (index < 3)
                {
                    await FakeApiServer.SseEvent(ctx, Ev(index == 0 ? "Queued" : "Running"));
                    await FakeApiServer.AbortAsync(ctx);
                    return;
                }
                await FakeApiServer.SseEvent(ctx, Ev("Completed"));
            }
        );
        var (watcher, _, delays, _) = Create(
            server.BaseUri,
            new WatchOptions { MaxReconnects = 1 }
        );

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Completed, outcome.Final!.Status);
        // Với MaxReconnects=1 vẫn nối lại được 3 lần vì mỗi lần trước đó đều nhận thêm sự kiện.
        Assert.Equal(3, delays.Count);
    }

    [Theory]
    [InlineData(401, ApiErrorKind.Unauthorized)]
    [InlineData(404, ApiErrorKind.NotFound)]
    [InlineData(400, ApiErrorKind.BadRequest)]
    public async Task PermanentErrors_StopImmediatelyWithoutRetry(int status, ApiErrorKind kind)
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, _) => FakeApiServer.Problem(ctx, status, "nope")
        );
        var (watcher, _, delays, _) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(kind, outcome.Error!.Kind);
        Assert.Empty(delays);
        Assert.Single(server.Requests);
    }

    [Fact]
    public async Task RateLimit_HonoursRetryAfter()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                if (index == 0)
                {
                    ctx.Response.StatusCode = 429;
                    ctx.Response.Headers.RetryAfter = "9";
                    return;
                }
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(ctx, Ev("Cancelled"));
            }
        );
        var (watcher, _, delays, _) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Cancelled, outcome.Final!.Status);
        Assert.Equal(new[] { TimeSpan.FromSeconds(9) }, delays);
    }

    [Fact]
    public async Task SilentConnection_IsDetectedByIdleTimeout_AndReconnected()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, index) =>
            {
                await FakeApiServer.BeginSse(ctx);
                if (index == 0)
                {
                    await FakeApiServer.SseEvent(ctx, Ev("Running"));
                    await Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted); // im lặng, không heartbeat
                    return;
                }
                await FakeApiServer.SseEvent(ctx, Ev("Completed"));
            }
        );
        var (watcher, _, delays, notices) = Create(
            server.BaseUri,
            idle: TimeSpan.FromMilliseconds(300)
        );

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Completed, outcome.Final!.Status);
        Assert.Single(delays);
        Assert.Contains(notices, n => n.Contains("no data from the server"));
    }

    [Fact]
    public async Task NonSseContent_IsReportedAsUnexpected_NotRetriedForever()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                ctx.Response.ContentType = "text/html";
                await ctx.Response.WriteAsync("<html/>");
            }
        );
        var (watcher, _, delays, _) = Create(server.BaseUri);

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(ApiErrorKind.Unexpected, outcome.Error!.Kind);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task PollMode_WatchesViaGet_UntilTerminal()
    {
        await using var server = await FakeApiServer.StartAsync(
            (ctx, index) =>
            {
                var status = index switch
                {
                    0 => "Queued",
                    1 => "Running",
                    _ => "Failed",
                };
                return FakeApiServer.Json(
                    ctx,
                    200,
                    new
                    {
                        id = Id,
                        status,
                        summary = index >= 2 ? "bad" : null,
                        runs = Array.Empty<object>(),
                    }
                );
            }
        );
        var (watcher, seen, delays, _) = Create(
            server.BaseUri,
            new WatchOptions { PollInterval = TimeSpan.FromSeconds(3) }
        );

        var outcome = await watcher.RunAsync(Id, default);

        Assert.Equal(WorkRequestState.Failed, outcome.Final!.Status);
        Assert.Equal(
            new[] { WorkRequestState.Queued, WorkRequestState.Running, WorkRequestState.Failed },
            seen
        );
        Assert.Equal(new[] { TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3) }, delays);
        Assert.All(server.Requests, r => Assert.Equal($"/api/work-requests/{Id}", r.PathAndQuery));
    }

    [Fact]
    public async Task UserCancellation_StopsTheWatcher()
    {
        await using var server = await FakeApiServer.StartAsync(
            async (ctx, _) =>
            {
                await FakeApiServer.BeginSse(ctx);
                await FakeApiServer.SseEvent(ctx, Ev("Running"));
                await Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted);
            }
        );
        var (watcher, _, _, _) = Create(server.BaseUri);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            watcher.RunAsync(Id, cts.Token)
        );
        Assert.Equal(WorkRequestState.Running, watcher.LastStatus);
    }
}
