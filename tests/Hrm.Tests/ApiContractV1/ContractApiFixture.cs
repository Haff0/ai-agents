using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Tests.Tenancy;
using Hrm.Tests.Workspace;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.ApiContractV1;

public sealed class ContractApiFixture : TenancyApiFactory
{
    private readonly TempDir _temp = new();
    public int RateLimit { get; init; } = 100000;
    public int? QueryFailure { get; init; }
    public bool Admin { get; init; }

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
        new Dictionary<string, string?>
        {
            ["ApiContract:CursorKeyRingPath"] = _temp.Sub("keys"),
            ["RateLimit:PermitPerMinute"] = RateLimit.ToString(),
            ["Auth:ApiKeys:0:Scopes:6"] = Admin ? "admin" : "work:read",
        };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        if (QueryFailure is { } failure)
            builder.ConfigureServices(s =>
            {
                s.RemoveAll<IWorkRequestQueries>();
                s.AddScoped<IWorkRequestQueries>(sp => new ThrowingQuery(
                    new WorkRequestQueries(sp.GetRequiredService<AppDbContext>()),
                    failure
                ));
            });
    }

    public HttpClient Client(string? subject = Alice)
    {
        var client = CreateClient(
            new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }
        );
        if (subject is not null)
            client.DefaultRequestHeaders.Add("X-Api-Key", KeyOf(subject));
        client.DefaultRequestHeaders.Add("X-Correlation-Id", "v1-test-trace");
        return client;
    }

    public async Task<Guid> ProjectAsync()
    {
        using var client = Client();
        var response = await client.PostAsJsonAsync(
            "/api/v1/projects",
            new { name = "v1 " + Guid.NewGuid() }
        );
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id")
            .GetGuid();
    }

    public async Task<Guid[]> SeedAsync(
        Guid project,
        int count,
        WorkRequestStatus status = WorkRequestStatus.Queued
    )
    {
        using var scope = Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(TenantA, "test");
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ids = new List<Guid>();
        var time = DateTime.UtcNow.AddHours(-1);
        for (var i = 0; i < count; i++)
        {
            var work = new WorkRequest(
                Guid.NewGuid(),
                TenantA,
                project,
                "v1 row " + i,
                "private description",
                null,
                null,
                null
            );
            if (status == WorkRequestStatus.Completed)
            {
                work.MarkRunning();
                work.MarkCompleted("done");
            }
            db.WorkRequests.Add(work);
            db.Entry(work).Property(w => w.CreatedUtc).CurrentValue = time;
            ids.Add(work.Id);
        }
        await db.SaveChangesAsync();
        return ids.ToArray();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _temp.Dispose();
    }

    private sealed class ThrowingQuery(IWorkRequestQueries inner, int status) : IWorkRequestQueries
    {
        public Task<Guid?> GetProjectIdAsync(Guid id, CancellationToken ct) =>
            status == 500
                ? throw new InvalidOperationException("fixture-secret-stack-message")
                : throw new BadHttpRequestException("fixture-secret-stack-message", status);

        public Task<(IReadOnlyList<WorkRequest> Items, int Total)> ListAsync(
            IReadOnlyCollection<Guid>? projects,
            WorkRequestStatus? state,
            int skip,
            int take,
            CancellationToken ct
        ) => inner.ListAsync(projects, state, skip, take, ct);

        public Task<IReadOnlyList<WorkRequest>> ListCursorAsync(
            IReadOnlyCollection<Guid> projects,
            WorkRequestStatus? state,
            Hrm.Application.Abstractions.Pagination.CursorPosition position,
            CancellationToken ct
        ) => inner.ListCursorAsync(projects, state, position, ct);

        public Task<int> CountRunningAsync(Guid? project, DateTime at, CancellationToken ct) =>
            inner.CountRunningAsync(project, at, ct);

        public Task<int> CountQueuedAsync(Guid? project, CancellationToken ct) =>
            inner.CountQueuedAsync(project, ct);

        public Task<int> CountCreatedSinceAsync(Guid project, DateTime at, CancellationToken ct) =>
            inner.CountCreatedSinceAsync(project, at, ct);
    }
}

internal static class ContractProblemAssertions
{
    public static async Task<JsonElement> ReadAsync(
        HttpResponseMessage response,
        int status,
        string? code = null
    )
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, body.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("errorCode").GetString()));
        Assert.Equal("v1-test-trace", body.GetProperty("traceId").GetString());
        Assert.StartsWith("https://", body.GetProperty("type").GetString());
        if (code is not null)
            Assert.Equal(code, body.GetProperty("errorCode").GetString());
        return body;
    }
}
