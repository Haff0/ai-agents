using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.WorkRequests;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Providers;

public sealed class ProviderStateApiTests
{
    [Fact]
    public void WaitingRunCannotBePurgedAndLeaseFailureCanCloseItWithoutLosingMetadata()
    {
        var run = AgentRun.Start(Guid.NewGuid(), "claude", "model", "T2");
        run.RecordProviderFailure("RateLimited", null);
        run.Fail("provider");
        var retry = DateTime.UtcNow.AddMinutes(1);
        run.WaitForProvider(retry);
        Assert.Equal(AgentRunStatus.WaitingForProvider, run.Status);
        Assert.Null(run.EndedUtc);
        Assert.Throws<InvalidOperationException>(() => run.PurgeContent(DateTime.UtcNow));
        run.Fail("Worker lost lease");
        run.PurgeContent(DateTime.UtcNow);
        Assert.Equal(("RateLimited", retry), (run.FailureKind, run.RetryAfterUtc));
    }

    [Fact]
    public async Task ApiAndSseExposeProviderChangesWhileRequestKeepsRunningAndRespectTenant()
    {
        await using var factory = new TenancyApiFactory();
        var client = new TenancyClient(factory);
        var project = await client.CreateProjectAsync(Alice, "Provider wait");
        var workId = await client.CreateWorkRequestAsync(Alice, project);
        Guid runId;
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, "worker");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var work = await db.WorkRequests.SingleAsync(w => w.Id == workId);
            work.MarkRunning();
            var run = AgentRun.Start(workId, "claude", "model", "T2", tenantId: TenantA);
            run.RecordProviderFailure("RateLimited", null);
            run.Fail("provider");
            run.WaitForProvider(DateTime.UtcNow.AddMinutes(1));
            db.AgentRuns.Add(run);
            runId = run.Id;
            await db.SaveChangesAsync();
        }
        var detail = await client.GetAsync(Alice, $"/api/work-requests/{workId}/result");
        Assert.Equal(
            "WaitingForProvider",
            detail.Body.GetProperty("runs")[0].GetProperty("status").GetString()
        );
        Assert.Equal("Running", detail.Body.GetProperty("status").GetString());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{workId}/result")).Status
        );
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/work-requests/{workId}/events"
        );
        request.Headers.Add("X-Api-Key", KeyOf(Alice));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancel.Token
        );
        response.EnsureSuccessStatusCode();
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel.Token));
        var waiting = await ReadProviderAsync(reader, cancel.Token);
        Assert.Equal(workId, waiting.Id);
        Assert.Equal("WaitingForProvider", Assert.Single(waiting.Runs).Status);
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, "worker");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var run = await db.AgentRuns.SingleAsync(r => r.Id == runId);
            run.EndProviderWait();
            await db.SaveChangesAsync();
        }
        var ended = await ReadProviderAsync(reader, cancel.Token);
        Assert.Equal("Failed", Assert.Single(ended.Runs).Status);
        Assert.Equal("RateLimited", ended.Runs[0].FailureKind);
        Assert.DoesNotContain("provider output", JsonSerializer.Serialize(ended));
        cancel.Cancel();
    }

    private static async Task<WorkRequestProviderEvent> ReadProviderAsync(
        StreamReader reader,
        CancellationToken ct
    )
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line != "event: provider")
                continue;
            var data = await reader.ReadLineAsync(ct);
            return JsonSerializer.Deserialize<WorkRequestProviderEvent>(
                data![6..],
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
            )!;
        }
        throw new InvalidOperationException("SSE ended before provider state.");
    }
}
