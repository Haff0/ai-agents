using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Tenancy;

/// <summary>Host API đầy đủ (DB in-memory) với nhiều API key thuộc các tenant/chủ thể khác nhau.</summary>
public class TenancyApiFactory : WebApplicationFactory<AI_Tool_Management.Program>
{
    public static readonly Guid TenantA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    public static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    // Mỗi key: tên = chủ thể. Tất cả (trừ legacy) có đủ scope để vai trò trong project là rào chắn duy nhất.
    public const string Alice = "alice"; // tenant A
    public const string Bob = "bob"; // tenant A
    public const string Carol = "carol"; // tenant A
    public const string Dave = "dave"; // tenant A
    public const string Mallory = "mallory"; // tenant B
    public const string Legacy = "legacy"; // không TenantId, chỉ work:read/work:write (client cũ)

    public static string KeyOf(string name) => "key-" + name;

    public FakeCodeSearch Search { get; } = new();

    protected virtual IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
        Array.Empty<KeyValuePair<string, string?>>();

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.ConfigureServices(s =>
        {
            var dbName = Guid.NewGuid().ToString();
            foreach (
                var d in s.Where(x =>
                        x.ServiceType == typeof(DbContextOptions<AppDbContext>)
                        || x.ServiceType == typeof(DbContextOptions)
                    )
                    .ToList()
            )
                s.Remove(d);
            s.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(dbName));

            foreach (var d in s.Where(x => x.ServiceType == typeof(ICodeSearch)).ToList())
                s.Remove(d);
            s.AddSingleton<ICodeSearch>(Search);
        });

        builder.ConfigureAppConfiguration(
            (_, cfg) =>
            {
                var map = new Dictionary<string, string?>();
                var i = 0;
                void Key(string name, Guid? tenant, params string[] scopes)
                {
                    map[$"Auth:ApiKeys:{i}:Name"] = name;
                    map[$"Auth:ApiKeys:{i}:KeyHash"] = Hash(KeyOf(name));
                    if (tenant is not null)
                        map[$"Auth:ApiKeys:{i}:TenantId"] = tenant.Value.ToString();
                    for (var j = 0; j < scopes.Length; j++)
                        map[$"Auth:ApiKeys:{i}:Scopes:{j}"] = scopes[j];
                    i++;
                }

                var all = new[]
                {
                    "work:read",
                    "work:write",
                    "search:read",
                    "project:read",
                    "project:write",
                    "work:approve",
                };
                Key(Alice, TenantA, all);
                Key(Bob, TenantA, all);
                Key(Carol, TenantA, all);
                Key(Dave, TenantA, all);
                Key(Mallory, TenantB, all);
                Key(Legacy, null, "work:read", "work:write", "search:read");

                map["RateLimit:PermitPerMinute"] = "100000";
                foreach (var kv in ExtraConfig())
                    map[kv.Key] = kv.Value;
                cfg.AddInMemoryCollection(map);
            }
        );
    }

    private static string Hash(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    public sealed class FakeCodeSearch : ICodeSearch
    {
        public List<CodeSearchQuery> Queries { get; } = new();

        public Task<IReadOnlyList<CodeSearchResult>> SearchAsync(
            CodeSearchQuery query,
            CancellationToken ct
        )
        {
            lock (Queries)
                Queries.Add(query);
            return Task.FromResult<IReadOnlyList<CodeSearchResult>>(
                Array.Empty<CodeSearchResult>()
            );
        }
    }
}

/// <summary>Gọi HTTP bằng API key theo tên chủ thể.</summary>
public sealed class TenancyClient
{
    private readonly HttpClient _http;

    public TenancyClient(WebApplicationFactory<AI_Tool_Management.Program> factory) =>
        _http = factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }
        );

    public async Task<(
        HttpStatusCode Status,
        JsonElement Body,
        HttpResponseMessage Response
    )> SendAsync(
        string subject,
        HttpMethod method,
        string path,
        object? body = null,
        params (string Name, string Value)[] headers
    )
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Add("X-Api-Key", TenancyApiFactory.KeyOf(subject));
        foreach (var (name, value) in headers)
            req.Headers.Add(name, value);
        if (body is not null)
            req.Content = JsonContent.Create(body);

        var res = await _http.SendAsync(req);
        var text = await res.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (
            !string.IsNullOrWhiteSpace(text)
            && res.Content.Headers.ContentType?.MediaType?.Contains("json") == true
        )
        {
            using var doc = JsonDocument.Parse(text);
            json = doc.RootElement.Clone();
        }
        return (res.StatusCode, json, res);
    }

    public Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> GetAsync(
        string subject,
        string path,
        params (string, string)[] headers
    ) => SendAsync(subject, HttpMethod.Get, path, null, headers);

    public Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> PostAsync(
        string subject,
        string path,
        object? body = null,
        params (string, string)[] headers
    ) => SendAsync(subject, HttpMethod.Post, path, body ?? new { }, headers);

    public Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)> PutAsync(
        string subject,
        string path,
        object body,
        params (string, string)[] headers
    ) => SendAsync(subject, HttpMethod.Put, path, body, headers);

    public Task<(
        HttpStatusCode Status,
        JsonElement Body,
        HttpResponseMessage Response
    )> DeleteAsync(string subject, string path, params (string, string)[] headers) =>
        SendAsync(subject, HttpMethod.Delete, path, null, headers);

    public async Task<Guid> CreateProjectAsync(
        string subject,
        string name,
        object? settings = null,
        string? repoUrl = null,
        string? branch = null
    )
    {
        var (status, body, _) = await PostAsync(
            subject,
            "/api/projects",
            new
            {
                name,
                repoUrl,
                defaultBranch = branch,
                settings,
            }
        );
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("id").GetGuid();
    }

    public async Task<Guid> CreateWorkRequestAsync(
        string subject,
        Guid? projectId = null,
        string title = "t",
        string? idempotencyKey = null
    )
    {
        var path = projectId is null
            ? "/api/work-requests"
            : $"/api/projects/{projectId}/work-requests";
        var headers = idempotencyKey is null
            ? Array.Empty<(string, string)>()
            : new[] { ("Idempotency-Key", idempotencyKey) };
        var (status, body, res) = await PostAsync(
            subject,
            path,
            new { title, description = "d" },
            headers
        );
        Assert.True(status == HttpStatusCode.Created, $"{status}: {body}");
        return body.GetProperty("id").GetGuid();
    }

    public async Task AddMemberAsync(string actor, Guid projectId, string subject, string role)
    {
        var (status, body, _) = await PostAsync(
            actor,
            $"/api/projects/{projectId}/members",
            new { subjectId = subject, role }
        );
        Assert.True(status == HttpStatusCode.OK, $"{status}: {body}");
    }
}
