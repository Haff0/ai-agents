using System.Net;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.CreateWorkRequest;
using Hrm.Contracts.Events;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Messaging.Outbox;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Issues;
using Hrm.Tests.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Cost;

public sealed class TriggerProvenanceTests : IClassFixture<TenancyApiFactory>
{
    private readonly TenancyApiFactory _factory;

    public TriggerProvenanceTests(TenancyApiFactory factory) => _factory = factory;

    [Fact]
    public async Task HttpBodyAndHaffPrefixCannotOverrideServerApiOrigin()
    {
        var client = new TenancyClient(_factory);
        var project = await client.CreateProjectAsync(
            TenancyApiFactory.Alice,
            "trigger provenance"
        );
        var (status, body, _) = await client.PostAsync(
            TenancyApiFactory.Alice,
            $"/api/projects/{project}/work-requests",
            new
            {
                title = "test",
                description = "test",
                triggerSource = "repair",
            },
            ("Idempotency-Key", "haff:forged-" + Guid.NewGuid().ToString("N"))
        );
        Assert.Equal(HttpStatusCode.Created, status);
        var id = body.GetProperty("id").GetGuid();
        using var scope = _factory.Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenancyApiFactory.TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var events = (
            await db.Set<OutboxMessage>()
                .Where(x => x.Type == nameof(WorkRequestCreatedEvent))
                .ToListAsync()
        ).Select(x =>
            JsonSerializer.Deserialize<WorkRequestCreatedEvent>(
                x.Payload,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
            )!
        );
        Assert.Equal(
            RunTriggerSources.Api,
            Assert.Single(events.Where(x => x.WorkRequestId == id)).TriggerSource
        );
    }

    [Theory]
    [InlineData("chat", "chat")]
    [InlineData("schedule", "schedule")]
    [InlineData("issue_intake", "issue_intake")]
    [InlineData(null, "unknown")]
    [InlineData("repair", "unknown")]
    [InlineData("haff:forged", "unknown")]
    public async Task InternalCommandOriginSurvivesActualOutboxSerialization(
        string? origin,
        string expected
    )
    {
        await using var db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        var handler = new CreateWorkRequestHandler(new WorkRepository(db), new EfEventOutbox(db));
        var id = await handler.HandleAsync(
            new("t", "d", IdempotencyKey: "haff:client-input", TriggerSource: origin),
            "test",
            default
        );
        var row = await db.Set<OutboxMessage>().SingleAsync();
        var evt = JsonSerializer.Deserialize<WorkRequestCreatedEvent>(
            row.Payload,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        )!;
        Assert.Equal(id, evt.WorkRequestId);
        Assert.Equal(expected, evt.TriggerSource);
    }

    [Fact]
    public async Task AuthorizedIssueIntakeSuppliesIssueOriginToItsOutboxEvent()
    {
        using var rig = new IssueRig();
        await rig.SeedAsync();
        await rig.AcceptAsync();
        Assert.True(await rig.ProcessAsync());
        var envelope = Assert.Single(
            await rig.DbAsync(db => db.Set<OutboxMessage>().ToListAsync())
        );
        var created = JsonSerializer.Deserialize<WorkRequestCreatedEvent>(
            envelope.Payload,
            new JsonSerializerOptions(JsonSerializerDefaults.Web)
        )!;
        Assert.Equal(RunTriggerSources.IssueIntake, created.TriggerSource);
    }
}
