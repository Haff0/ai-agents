using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Retention;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Retention;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Candidates;

[Collection("Retention")]
public sealed class CandidateApiRetentionTests
{
    [Fact]
    public async Task Result_and_live_events_show_all_members_then_one_selected_and_deny_other_tenant()
    {
        await using var factory = new TenancyApiFactory();
        var client = new TenancyClient(factory);
        var project = await client.CreateProjectAsync(Alice, "Candidates");
        var work = await client.CreateWorkRequestAsync(Alice, project);
        var group = Guid.NewGuid();
        var ids = new List<Guid>();
        using (var scope = factory.Services.CreateScope())
        {
            CandidateTestRig.Tenant(scope.ServiceProvider, TenantA);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await db.WorkRequests.SingleAsync(w => w.Id == work)).MarkRunning();
            for (var i = 1; i <= 3; i++)
            {
                var row = CandidateRun.Start(
                    Guid.NewGuid(),
                    TenantA,
                    work,
                    group,
                    "P",
                    i,
                    "claude",
                    "model"
                );
                ids.Add(row.Id);
                db.CandidateRuns.Add(row);
            }
            await db.SaveChangesAsync();
        }
        var detail = await client.GetAsync(
            Alice,
            $"/api/projects/{project}/work-requests/{work}/result"
        );
        Assert.Equal(3, detail.Body.GetProperty("candidates").GetArrayLength());
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{work}/result")).Status
        );
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await client.GetAsync(Mallory, $"/api/work-requests/{work}/events")).Status
        );
        using var http = factory.CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/work-requests/{work}/events"
        );
        request.Headers.Add("X-Api-Key", KeyOf(Alice));
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancel.Token
        );
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancel.Token));
        var running = await ReadCandidate(reader, cancel.Token);
        Assert.All(
            running.GetProperty("candidates").EnumerateArray(),
            c => Assert.Equal("Running", c.GetProperty("verdict").GetString())
        );
        using (var scope = factory.Services.CreateScope())
        {
            CandidateTestRig.Tenant(scope.ServiceProvider, TenantA);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (
                var row in await db.CandidateRuns.Where(c => c.WorkRequestId == work).ToListAsync()
            )
                row.Complete(
                    row.Index == 1 ? "Selected" : "NotSelected",
                    "host result",
                    JsonSerializer.Serialize(CandidatePolicyScoreTests.Green),
                    0.1m,
                    null,
                    null
                );
            await db.SaveChangesAsync();
        }
        var completed = await ReadCandidate(reader, cancel.Token);
        Assert.Single(
            completed
                .GetProperty("candidates")
                .EnumerateArray()
                .Where(c => c.GetProperty("verdict").GetString() == "Selected")
        );
        var updated = await client.GetAsync(Alice, $"/api/work-requests/{work}/result");
        var winner = updated
            .Body.GetProperty("candidates")
            .EnumerateArray()
            .Single(c => c.GetProperty("verdict").GetString() == "Selected");
        Assert.True(winner.GetProperty("score").GetProperty("buildAndTestsPassed").GetBoolean());
        cancel.Cancel();
    }

    [Fact]
    public async Task Request_retention_purges_reason_preserves_measurements_then_hard_delete_removes_rows()
    {
        var rig = new RetentionTestRig();
        var work = await rig.AddRequestAsync(WorkRequestStatus.Completed);
        using (var db = rig.NewDb())
        {
            var row = CandidateRun.Start(
                Guid.NewGuid(),
                work.TenantId,
                work.Id,
                Guid.NewGuid(),
                "P",
                1,
                "claude",
                "model"
            );
            row.Complete(
                "Selected",
                "private reason",
                JsonSerializer.Serialize(CandidatePolicyScoreTests.Green),
                0.1m,
                null,
                null
            );
            db.CandidateRuns.Add(row);
            await db.SaveChangesAsync();
        }
        rig.AdvanceDays(181);
        var options = new RetentionOptions
        {
            CompletedRequestDays = 180,
            HardDeleteDays = 1,
            BatchPauseMilliseconds = 0,
        };
        await rig.NewCleaner(options).RunOnceAsync(default);
        using (var db = rig.NewDb())
        {
            var candidate = await db.CandidateRuns.SingleAsync();
            Assert.Null(candidate.Reason);
            Assert.NotNull(candidate.ScoreJson);
            Assert.Equal(0.1m, candidate.CostUsd);
        }
        rig.AdvanceDays(2);
        await rig.NewCleaner(options).RunOnceAsync(default);
        using (var db = rig.NewDb())
            Assert.Empty(await db.CandidateRuns.ToListAsync());
    }

    private static async Task<JsonElement> ReadCandidate(StreamReader reader, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
            if (line == "event: candidate")
            {
                var data = await reader.ReadLineAsync(ct);
                return JsonDocument.Parse(data![6..]).RootElement.Clone();
            }
        throw new InvalidOperationException("SSE ended before candidate event.");
    }
}
