using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Hrm.Api.Contract;
using Hrm.Application.Abstractions.Pagination;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Contracts.Api;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Hrm.Tests.Workspace;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.ApiContractV1;

public sealed class CursorCollectionTests : IClassFixture<ContractApiFixture>
{
    private readonly ContractApiFixture _factory;

    public CursorCollectionTests(ContractApiFixture factory) => _factory = factory;

    [Fact]
    public async Task Keyset_walks_250_tied_timestamps_without_duplicates_omissions_or_newer_insert()
    {
        var project = await _factory.ProjectAsync();
        var expected = await _factory.SeedAsync(project, 250);
        using var client = _factory.Client();
        var route = $"/api/v1/projects/{project}/work-requests?limit=73";
        var collected = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            using var response = await client.GetAsync(
                route + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))
            );
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            var items = body.GetProperty("items").EnumerateArray().ToArray();
            Assert.InRange(items.Length, 1, 73);
            collected.AddRange(items.Select(i => i.GetProperty("id").GetGuid()));
            cursor = body.GetProperty("nextCursor").GetString();
            Assert.False(body.TryGetProperty("total", out _));
            if (++pages == 1)
            {
                using var scope = _factory.Services.CreateScope();
                scope
                    .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                    .SetTenant(TenancyApiFactory.TenantA);
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var added = new WorkRequest(
                    Guid.NewGuid(),
                    TenancyApiFactory.TenantA,
                    project,
                    "newer insertion",
                    "new",
                    null,
                    null,
                    null
                );
                db.WorkRequests.Add(added);
                db.Entry(added).Property(w => w.CreatedUtc).CurrentValue =
                    DateTime.UtcNow.AddSeconds(1);
                await db.SaveChangesAsync();
            }
            Assert.True(pages <= 4);
        } while (cursor is not null);
        Assert.Equal(4, pages);
        Assert.Equal(250, collected.Count);
        Assert.Equal(250, collected.Distinct().Count());
        Assert.Equal(expected.OrderByDescending(i => i), collected);
    }

    [Theory]
    [InlineData("0", ErrorCodes.InvalidLimit)]
    [InlineData("101", ErrorCodes.InvalidLimit)]
    [InlineData("bad", ErrorCodes.InvalidLimit)]
    public async Task Invalid_limit_is_rejected_explicitly(string limit, string code)
    {
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v1/work-requests?limit=" + limit),
            400,
            code
        );
    }

    [Theory]
    [InlineData("bad")]
    [InlineData("")]
    public async Task Malformed_cursor_is_rejected(string cursor)
    {
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v1/work-requests?cursor=" + cursor),
            400,
            ErrorCodes.InvalidCursor
        );
    }

    [Theory]
    [InlineData("take=2")]
    [InlineData("skip=1")]
    public async Task Legacy_offset_parameters_cannot_silently_select_wrong_v1_paging(string query)
    {
        using var client = _factory.Client();
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync("/api/v1/work-requests?" + query),
            400,
            ErrorCodes.InvalidRequest
        );
    }

    [Theory]
    [InlineData("tamper")]
    [InlineData("filter")]
    [InlineData("tenant")]
    [InlineData("subject")]
    public async Task Protected_cursor_rejects_tampering_or_different_query_identity(string change)
    {
        var project = await _factory.ProjectAsync();
        await _factory.SeedAsync(project, 3);
        using var alice = _factory.Client();
        var first = await alice.GetFromJsonAsync<JsonElement>("/api/v1/work-requests?limit=1");
        var token = first.GetProperty("nextCursor").GetString()!;
        if (change == "tamper")
        {
            var at = token.Length / 2;
            token = token[..at] + (token[at] == 'A' ? 'B' : 'A') + token[(at + 1)..];
        }
        var suffix = change == "filter" ? "&status=Completed" : "";
        using var client = _factory.Client(
            change == "tenant" ? TenancyApiFactory.Mallory
            : change == "subject" ? TenancyApiFactory.Bob
            : TenancyApiFactory.Alice
        );
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync(
                "/api/v1/work-requests?limit=1&cursor=" + Uri.EscapeDataString(token) + suffix
            ),
            400,
            ErrorCodes.InvalidCursor
        );
    }

    [Fact]
    public void Signed_but_expired_cursor_requires_restart_without_waiting_for_time_to_pass()
    {
        using var temp = new TempDir();
        var tenant = new AmbientTenantContext();
        tenant.SetTenant(Guid.NewGuid(), "alice");
        var protection = DataProtectionProvider.Create(new DirectoryInfo(temp.Sub("keys")));
        var pagination = new CursorPagination(protection, tenant);
        var http = new DefaultHttpContext();
        http.Request.Path = "/api/v1/work-requests";
        var session = pagination.Read(http);
        var token = pagination.Encode(session with { ExpiresUtc = DateTime.UtcNow.AddSeconds(-1) });
        http.Request.QueryString = QueryString.Create("cursor", token);
        Assert.Equal(
            ErrorCodes.InvalidCursor,
            Assert.Throws<CursorRequestException>(() => pagination.Read(http)).ErrorCode
        );
    }

    [Fact]
    public async Task Complete_project_collection_is_paged_while_legacy_array_shape_is_preserved()
    {
        await _factory.ProjectAsync();
        await _factory.ProjectAsync();
        using var client = _factory.Client();
        var v1 = await client.GetFromJsonAsync<JsonElement>("/api/v1/projects?limit=1");
        Assert.Single(v1.GetProperty("items").EnumerateArray());
        Assert.NotNull(v1.GetProperty("nextCursor").GetString());
        var legacy = await client.GetFromJsonAsync<JsonElement>("/api/projects");
        Assert.Equal(JsonValueKind.Array, legacy.ValueKind);
    }

    [Theory]
    [InlineData("work")]
    [InlineData("schedule")]
    [InlineData("run")]
    [InlineData("memory")]
    [InlineData("index")]
    [InlineData("delivery")]
    public void Every_database_cursor_translates_to_PostgreSQL_keyset_without_offset(
        string resource
    )
    {
        using var db = AppDbContextFactory.Create(null);
        var position = new CursorPosition(
            DateTime.UtcNow,
            DateTime.UtcNow.AddDays(-1),
            Guid.NewGuid(),
            100
        );
        var sql = resource switch
        {
            "work" => db.WorkRequests.Seek(position).ToQueryString(),
            "schedule" => db.Schedules.Seek(position).ToQueryString(),
            "run" => db.ScheduleRuns.Seek(position).ToQueryString(),
            "memory" => db.ProjectMemoryNotes.Seek(position).ToQueryString(),
            "index" => db.CodeIndexJobs.Seek(position).ToQueryString(),
            _ => db.NotificationDeliveries.Seek(position).ToQueryString(),
        };
        Assert.Contains("ORDER BY", sql);
        Assert.Contains("DESC", sql);
        Assert.Contains("LIMIT", sql);
        Assert.DoesNotContain("OFFSET", sql);
    }

    [Fact]
    public async Task Cursor_allows_page_size_change_but_permission_revocation_invalidates_work_request_scope()
    {
        var project = await _factory.ProjectAsync();
        await _factory.SeedAsync(project, 5);
        using var client = _factory.Client();
        var route = $"/api/v1/projects/{project}/work-requests";
        var first = await client.GetFromJsonAsync<JsonElement>(route + "?limit=1");
        var token = first.GetProperty("nextCursor").GetString()!;
        var second = await client.GetFromJsonAsync<JsonElement>(
            route + "?limit=3&cursor=" + Uri.EscapeDataString(token)
        );
        Assert.Equal(3, second.GetProperty("items").GetArrayLength());
        var rootPage = await client.GetFromJsonAsync<JsonElement>("/api/v1/work-requests?limit=1");
        var rootToken = rootPage.GetProperty("nextCursor").GetString()!;
        using (var scope = _factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenancyApiFactory.TenantA);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ProjectMembers.Remove(
                await db.ProjectMembers.SingleAsync(m =>
                    m.ProjectId == project && m.SubjectId == TenancyApiFactory.Alice
                )
            );
            await db.SaveChangesAsync();
        }
        await ContractProblemAssertions.ReadAsync(
            await client.GetAsync(
                "/api/v1/work-requests?limit=1&cursor=" + Uri.EscapeDataString(rootToken)
            ),
            400,
            ErrorCodes.InvalidCursor
        );
    }

    [Fact]
    public async Task Native_audit_cursor_is_wrapped_in_uniform_envelope_without_losing_records()
    {
        using var factory = new ContractApiFixture { Admin = true };
        using (var scope = factory.Services.CreateScope())
        {
            scope
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .SetTenant(TenancyApiFactory.TenantA, "fixture");
            var audit =
                scope.ServiceProvider.GetRequiredService<Hrm.Application.Abstractions.Audit.IAuditLog>();
            for (var i = 0; i < 5; i++)
                audit.Append(new("v1.fixture", "Fixture", i.ToString()));
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // The base InMemory API fixture does not emulate PostgreSQL's non-key identity sequence.
            var sequence = 1000L;
            foreach (var entry in db.ChangeTracker.Entries<Hrm.Domain.Audit.AuditEntry>())
                entry.Property(e => e.Sequence).CurrentValue = ++sequence;
            await db.SaveChangesAsync();
        }
        using var client = factory.Client();
        var ids = new List<Guid>();
        string? cursor = null;
        do
        {
            using var response = await client.GetAsync(
                "/api/v1/audit?limit=2&action=v1.fixture&order=asc"
                    + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))
            );
            Assert.True(
                response.StatusCode == HttpStatusCode.OK,
                "After " + ids.Count + " rows: " + await response.Content.ReadAsStringAsync()
            );
            var page = await response.Content.ReadFromJsonAsync<JsonElement>();
            ids.AddRange(
                page.GetProperty("items")
                    .EnumerateArray()
                    .Select(i => i.GetProperty("id").GetGuid())
            );
            var sequences = page.GetProperty("items")
                .EnumerateArray()
                .Select(i => i.GetProperty("sequence").GetInt64())
                .ToArray();
            Assert.All(
                sequences,
                sequence => Assert.True(sequence > 0, "Native audit sequence: " + sequence)
            );
            cursor = page.GetProperty("nextCursor").GetString();
            Assert.True(ids.Count <= 5);
        } while (cursor is not null);
        Assert.Equal(5, ids.Count);
        Assert.Equal(5, ids.Distinct().Count());
    }

    [Fact]
    public void Cursor_context_distinguishes_repeated_query_values_from_a_single_comma_value()
    {
        using var temp = new TempDir();
        var tenant = new AmbientTenantContext();
        tenant.SetTenant(Guid.NewGuid(), "alice");
        var pagination = new CursorPagination(
            DataProtectionProvider.Create(new DirectoryInfo(temp.Sub("keys"))),
            tenant
        );
        var http = new DefaultHttpContext();
        http.Request.Path = "/api/v1/audit";
        http.Request.QueryString = new QueryString("?actor=foo,bar");
        var token = pagination.Encode(pagination.Read(http, native: true));
        http.Request.QueryString = new QueryString(
            "?actor=foo&actor=bar&cursor=" + Uri.EscapeDataString(token)
        );
        Assert.Equal(
            ErrorCodes.InvalidCursor,
            Assert
                .Throws<CursorRequestException>(() => pagination.Read(http, native: true))
                .ErrorCode
        );
    }
}
