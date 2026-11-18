using System.Net;
using static Hrm.Tests.Tenancy.TenancyApiFactory;

namespace Hrm.Tests.Tenancy;

public sealed class LimitedApiFactory : TenancyApiFactory
{
    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
        new Dictionary<string, string?>
        {
            ["Tenancy:Limits:AllowedClis:0"] = "claude",
            ["Tenancy:Limits:MaxTier"] = "T3",
            ["Tenancy:Limits:MaxConcurrentRunsPerProject"] = "4",
            ["Tenancy:Limits:MaxRequestsPerDayPerProject"] = "50",
            ["Tenancy:Limits:AllowNetwork"] = "false",
        };
}

/// <summary>Plan 015 phase 4 qua API: cấu hình project được kiểm tra theo trần hệ thống và có hiệu lực kế thừa.</summary>
public sealed class ProjectSettingsApiTests : IClassFixture<LimitedApiFactory>
{
    private readonly TenancyClient _c;

    public ProjectSettingsApiTests(LimitedApiFactory factory) => _c = new TenancyClient(factory);

    [Fact]
    public async Task Owner_StoresSettings_AndGetsEffectiveValuesInheritedFromSystem()
    {
        var project = await _c.CreateProjectAsync(Alice, "settings-ok");

        var (st0, before, _) = await _c.GetAsync(Alice, $"/api/projects/{project}");
        Assert.Equal(HttpStatusCode.OK, st0);
        var eff0 = before.GetProperty("effectiveSettings");
        Assert.Equal("T3", eff0.GetProperty("maxTier").GetString()); // kế thừa trần hệ thống
        Assert.Equal(4, eff0.GetProperty("maxConcurrentRuns").GetInt32());
        Assert.False(eff0.GetProperty("allowNetwork").GetBoolean());

        var put = await _c.PutAsync(
            Alice,
            $"/api/projects/{project}",
            new
            {
                name = "settings-ok",
                settings = new
                {
                    routing = new { allowedClis = new[] { "claude" }, maxTier = "T2" },
                    quota = new
                    {
                        maxConcurrentRuns = 1,
                        maxRequestsPerDay = 10,
                        monthlyBudgetUsd = 25,
                    },
                    review = new { requireHumanApproval = true },
                },
            }
        );
        Assert.Equal(HttpStatusCode.OK, put.Status);

        var (_, after, _) = await _c.GetAsync(Alice, $"/api/projects/{project}");
        var stored = after.GetProperty("settings");
        Assert.Equal(1, stored.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("T2", stored.GetProperty("routing").GetProperty("maxTier").GetString());
        var eff = after.GetProperty("effectiveSettings");
        Assert.Equal("T2", eff.GetProperty("maxTier").GetString());
        Assert.Equal(1, eff.GetProperty("maxConcurrentRuns").GetInt32());
        Assert.Equal(10, eff.GetProperty("maxRequestsPerDay").GetInt32());
        Assert.Equal(25m, eff.GetProperty("monthlyBudgetUsd").GetDecimal());
        Assert.True(eff.GetProperty("requireHumanApproval").GetBoolean());
        Assert.Equal("claude", eff.GetProperty("allowedClis")[0].GetString());

        // PUT không kèm settings giữ nguyên cấu hình.
        Assert.Equal(
            HttpStatusCode.OK,
            (
                await _c.PutAsync(
                    Alice,
                    $"/api/projects/{project}",
                    new { name = "settings-ok", defaultBranch = "dev" }
                )
            ).Status
        );
        var (_, kept, _) = await _c.GetAsync(Alice, $"/api/projects/{project}");
        Assert.Equal(
            "T2",
            kept.GetProperty("effectiveSettings").GetProperty("maxTier").GetString()
        );
    }

    [Fact]
    public async Task TwoProjects_HaveIndependentSettings()
    {
        var cheap = await _c.CreateProjectAsync(
            Alice,
            "indep-cheap",
            new { routing = new { maxTier = "T1" }, quota = new { maxRequestsPerDay = 1 } }
        );
        var open = await _c.CreateProjectAsync(Alice, "indep-open");

        var (_, a, _) = await _c.GetAsync(Alice, $"/api/projects/{cheap}");
        var (_, b, _) = await _c.GetAsync(Alice, $"/api/projects/{open}");
        Assert.Equal("T1", a.GetProperty("effectiveSettings").GetProperty("maxTier").GetString());
        Assert.Equal("T3", b.GetProperty("effectiveSettings").GetProperty("maxTier").GetString());
        Assert.Equal(
            1,
            a.GetProperty("effectiveSettings").GetProperty("maxRequestsPerDay").GetInt32()
        );
        Assert.Equal(
            50,
            b.GetProperty("effectiveSettings").GetProperty("maxRequestsPerDay").GetInt32()
        );
    }

    [Fact]
    public async Task SettingsLooserThanSystemCeiling_AreRejected()
    {
        var project = await _c.CreateProjectAsync(Alice, "settings-loose");

        var put = await _c.PutAsync(
            Alice,
            $"/api/projects/{project}",
            new
            {
                name = "settings-loose",
                settings = new
                {
                    routing = new { allowedClis = new[] { "codex" }, maxTier = "T4" },
                    quota = new { maxConcurrentRuns = 99, maxRequestsPerDay = 5000 },
                    sandbox = new { allowNetwork = true },
                },
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, put.Status);
        var detail = put.Body.GetProperty("detail").GetString()!;
        Assert.Contains("routing.allowedClis", detail);
        Assert.Contains("routing.maxTier", detail);
        Assert.Contains("quota.maxConcurrentRuns", detail);
        Assert.Contains("quota.maxRequestsPerDay", detail);
        Assert.Contains("sandbox.allowNetwork", detail);

        // Tạo mới cũng bị chặn, và không để lại project nửa vời.
        var create = await _c.PostAsync(
            Alice,
            "/api/projects",
            new { name = "settings-loose-new", settings = new { routing = new { maxTier = "T4" } } }
        );
        Assert.Equal(HttpStatusCode.BadRequest, create.Status);
        var (_, list, _) = await _c.GetAsync(Alice, "/api/projects");
        Assert.DoesNotContain(
            list.EnumerateArray(),
            p => p.GetProperty("name").GetString() == "settings-loose-new"
        );
    }

    [Theory]
    [InlineData("{\"unknownField\":true}")]
    [InlineData("{\"routing\":{\"maxTeir\":\"T1\"}}")]
    [InlineData("{\"schemaVersion\":42}")]
    public async Task UnknownFieldsOrVersions_AreRejected(string settingsJson)
    {
        var project = await _c.CreateProjectAsync(
            Alice,
            "settings-schema-" + Guid.NewGuid().ToString("N")[..8]
        );
        using var doc = System.Text.Json.JsonDocument.Parse(settingsJson);
        var put = await _c.PutAsync(
            Alice,
            $"/api/projects/{project}",
            new
            {
                name = "renamed-" + Guid.NewGuid().ToString("N")[..8],
                settings = doc.RootElement.Clone(),
            }
        );
        Assert.Equal(HttpStatusCode.BadRequest, put.Status);
    }

    [Fact]
    public async Task OnlyOwnerChangesSettings()
    {
        var project = await _c.CreateProjectAsync(Alice, "settings-owner-only");
        await _c.AddMemberAsync(Alice, project, Bob, "Maintainer");

        var put = await _c.PutAsync(
            Bob,
            $"/api/projects/{project}",
            new
            {
                name = "settings-owner-only",
                settings = new { routing = new { maxTier = "T1" } },
            }
        );
        Assert.Equal(HttpStatusCode.Forbidden, put.Status);
    }
}
