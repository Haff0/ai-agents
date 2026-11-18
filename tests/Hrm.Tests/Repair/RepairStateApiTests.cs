using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Repair;

public sealed class RepairStateApiTests
{
    [Fact]
    public async Task Result_and_SSE_expose_running_then_completed_repair_without_leaking_diagnostics_across_tenants()
    {
        await using var factory = new TenancyApiFactory();
        var client = new TenancyClient(factory);
        var project = await client.CreateProjectAsync(Alice, "Repair history");
        var workId = await client.CreateWorkRequestAsync(Alice, project);
        Guid attemptId;
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, "worker");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.WorkRequests.SingleAsync(w => w.Id == workId)).MarkRunning();
            var parent = AgentRun.Start(workId, "claude", "model", "T2", tenantId: TenantA);
            db.AgentRuns.Add(parent);
            var attempt = RepairAttempt.Start(
                TenantA,
                workId,
                parent.Id,
                1,
                "claude",
                "model",
                "T2",
                new string('a', 64),
                "diagnostic visible only in result"
            );
            db.RepairAttempts.Add(attempt);
            attemptId = attempt.Id;
            await db.SaveChangesAsync();
        }
        var detail = await client.GetAsync(Alice, $"/api/work-requests/{workId}/result");
        Assert.Equal(
            "Running",
            detail
                .Body.GetProperty("runs")[0]
                .GetProperty("repairAttempts")[0]
                .GetProperty("outcome")
                .GetString()
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{workId}/result")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{workId}/events")).Status
        );
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/work-requests/{workId}/events"
        );
        request.Headers.Add("X-Api-Key", KeyOf(Alice));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancel.Token
        );
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel.Token));
        var running = await ReadRepair(reader, cancel.Token);
        Assert.Equal(
            "Running",
            running.GetProperty("attempts")[0].GetProperty("outcome").GetString()
        );
        Assert.DoesNotContain("diagnostic visible", running.GetRawText());
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenantA, "worker");
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var attempt = await db.RepairAttempts.SingleAsync(r => r.Id == attemptId);
            attempt.Complete(null, "Passed", 10, 0.01m, new string('b', 64), "Validation passed.");
            await db.SaveChangesAsync();
        }
        var completed = await ReadRepair(reader, cancel.Token);
        Assert.Equal(
            "Passed",
            completed.GetProperty("attempts")[0].GetProperty("outcome").GetString()
        );
        Assert.Equal(10, completed.GetProperty("attempts")[0].GetProperty("tokens").GetInt32());
        cancel.Cancel();
    }

    private static async Task<JsonElement> ReadRepair(StreamReader reader, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line != "event: repair")
                continue;
            var data = await reader.ReadLineAsync(ct);
            return JsonDocument.Parse(data![6..]).RootElement.Clone();
        }
        throw new InvalidOperationException("SSE ended before repair progress");
    }
}
