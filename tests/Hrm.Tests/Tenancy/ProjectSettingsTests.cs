using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Tenancy;

public class ProjectSettingsTests
{
    private static ProjectSettingsService Service(Action<SystemLimitsOptions>? limits = null)
    {
        var o = new TenancyOptions();
        limits?.Invoke(o.Limits);
        return new ProjectSettingsService(Options.Create(o));
    }

    // ---- Codec / schema ----
    [Fact]
    public void Codec_RoundTrips_AndWritesVersion()
    {
        var s = new ProjectSettings
        {
            Routing = new RoutingSettings
            {
                AllowedClis = new() { "claude" },
                MaxTier = ModelTier.T2,
            },
            Quota = new QuotaSettings { MaxConcurrentRuns = 2, MonthlyBudgetUsd = 50m },
            Sandbox = new SandboxSettings { AllowNetwork = false },
            Git = new GitSettings { Provider = "github", OpenPullRequest = true },
            Review = new ReviewSettings { RequireHumanApproval = true },
        };

        var json = ProjectSettingsCodec.Serialize(s);
        Assert.Contains("\"schemaVersion\":1", json);
        Assert.Contains("\"maxTier\":\"T2\"", json);

        var back = ProjectSettingsCodec.Parse(json);
        Assert.Equal(ModelTier.T2, back.Routing!.MaxTier);
        Assert.Equal(2, back.Quota!.MaxConcurrentRuns);
        Assert.Equal(50m, back.Quota.MonthlyBudgetUsd);
        Assert.False(back.Sandbox!.AllowNetwork);
        Assert.Equal("github", back.Git!.Provider);
        Assert.True(back.Review!.RequireHumanApproval);
    }

    [Theory]
    [InlineData("{\"unknownField\":1}")]
    [InlineData("{\"routing\":{\"maxTeir\":\"T2\"}}")]
    [InlineData("{\"schemaVersion\":99}")]
    [InlineData("{\"schemaVersion\":0}")]
    [InlineData("{\"routing\":{\"maxTier\":2}}")]
    [InlineData("{\"routing\":{\"maxTier\":\"T9\"}}")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void Codec_RejectsInvalidSettings(string json) =>
        Assert.Throws<ProjectSettingsException>(() => ProjectSettingsCodec.Parse(json));

    [Fact]
    public void Codec_EmptyMeansInheritEverything()
    {
        Assert.Equal(1, ProjectSettingsCodec.Parse(null).SchemaVersion);
        Assert.Equal(1, ProjectSettingsCodec.Parse("  ").SchemaVersion);
        Assert.Null(ProjectSettingsCodec.Parse("{}").Routing);
    }

    // ---- Validation against system ceiling ----
    [Fact]
    public void Validate_RejectsLoosening_AcceptsTightening()
    {
        var svc = Service(l =>
        {
            l.AllowedClis = new() { "claude", "codex" };
            l.AllowedModels = new() { "m-small", "m-big" };
            l.MaxTier = ModelTier.T3;
            l.MaxConcurrentRunsPerProject = 4;
            l.MaxRequestsPerDayPerProject = 100;
            l.MaxQueuedPerProject = 50;
            l.MaxMonthlyBudgetUsd = 200m;
            l.AllowNetwork = false;
        });

        Assert.Empty(
            svc.Validate(
                new ProjectSettings
                {
                    Routing = new RoutingSettings
                    {
                        AllowedClis = new() { "claude" },
                        AllowedModels = new() { "m-small" },
                        MaxTier = ModelTier.T2,
                    },
                    Quota = new QuotaSettings
                    {
                        MaxConcurrentRuns = 1,
                        MaxRequestsPerDay = 10,
                        MaxQueuedRequests = 5,
                        MonthlyBudgetUsd = 20m,
                    },
                    Sandbox = new SandboxSettings { AllowNetwork = false },
                }
            )
        );

        var errors = svc.Validate(
            new ProjectSettings
            {
                Routing = new RoutingSettings
                {
                    AllowedClis = new() { "gemini" },
                    AllowedModels = new() { "m-huge" },
                    MaxTier = ModelTier.T4,
                },
                Quota = new QuotaSettings
                {
                    MaxConcurrentRuns = 9,
                    MaxRequestsPerDay = 1000,
                    MaxQueuedRequests = 500,
                    MonthlyBudgetUsd = 999m,
                },
                Sandbox = new SandboxSettings { AllowNetwork = true },
            }
        );
        Assert.Contains(errors, e => e.Contains("routing.allowedClis") && e.Contains("gemini"));
        Assert.Contains(errors, e => e.Contains("routing.allowedModels") && e.Contains("m-huge"));
        Assert.Contains(errors, e => e.Contains("routing.maxTier"));
        Assert.Contains(errors, e => e.Contains("quota.maxConcurrentRuns"));
        Assert.Contains(errors, e => e.Contains("quota.maxRequestsPerDay"));
        Assert.Contains(errors, e => e.Contains("quota.maxQueuedRequests"));
        Assert.Contains(errors, e => e.Contains("quota.monthlyBudgetUsd"));
        Assert.Contains(errors, e => e.Contains("sandbox.allowNetwork"));
    }

    [Fact]
    public void Validate_RejectsNonsense()
    {
        var errors = Service()
            .Validate(
                new ProjectSettings
                {
                    Routing = new RoutingSettings
                    {
                        AllowedClis = new(),
                        AllowedModels = new() { " " },
                    },
                    Quota = new QuotaSettings { MaxConcurrentRuns = 0, MonthlyBudgetUsd = -1m },
                    Git = new GitSettings { Provider = "bad provider!" },
                }
            );
        Assert.Contains(errors, e => e.Contains("routing.allowedClis"));
        Assert.Contains(errors, e => e.Contains("routing.allowedModels"));
        Assert.Contains(errors, e => e.Contains("quota.maxConcurrentRuns"));
        Assert.Contains(errors, e => e.Contains("quota.monthlyBudgetUsd"));
        Assert.Contains(errors, e => e.Contains("git.provider"));
    }

    // ---- Effective settings (inheritance + clamp) ----
    [Fact]
    public void Resolve_InheritsSystemDefaults_WhenProjectSaysNothing()
    {
        var svc = Service(l =>
        {
            l.AllowedClis = new() { "claude" };
            l.MaxTier = ModelTier.T3;
            l.MaxConcurrentRunsPerProject = 3;
            l.AllowNetwork = false;
        });

        var eff = svc.Resolve(null);
        Assert.Equal(new[] { "claude" }, eff.AllowedClis);
        Assert.Null(eff.AllowedModels);
        Assert.Equal(ModelTier.T3, eff.MaxTier);
        Assert.Equal(3, eff.MaxConcurrentRuns);
        Assert.Null(eff.MaxRequestsPerDay);
        Assert.False(eff.AllowNetwork);
        Assert.False(eff.RequireHumanApproval);
    }

    [Fact]
    public void Resolve_ProjectOnlyTightens_EvenIfCeilingLoweredAfterwards()
    {
        // Project đã lưu cấu hình rộng hơn trần hiện tại (trần bị hạ sau đó): hiệu lực vẫn bị kẹp theo trần.
        var svc = Service(l =>
        {
            l.AllowedClis = new() { "claude" };
            l.MaxTier = ModelTier.T2;
            l.MaxConcurrentRunsPerProject = 2;
            l.AllowNetwork = false;
        });
        var stored = new ProjectSettings
        {
            Routing = new RoutingSettings
            {
                AllowedClis = new() { "claude", "codex" },
                MaxTier = ModelTier.T4,
            },
            Quota = new QuotaSettings { MaxConcurrentRuns = 10 },
            Sandbox = new SandboxSettings { AllowNetwork = true },
        };

        var eff = svc.Resolve(stored);
        Assert.Equal(new[] { "claude" }, eff.AllowedClis);
        Assert.Equal(ModelTier.T2, eff.MaxTier);
        Assert.Equal(2, eff.MaxConcurrentRuns);
        Assert.False(eff.AllowNetwork);
    }

    [Fact]
    public void Resolve_ProjectValuesWinWhenTighter()
    {
        var svc = Service(l =>
        {
            l.MaxConcurrentRunsPerProject = 5;
            l.MaxTier = ModelTier.T4;
        });
        var eff = svc.Resolve(
            new ProjectSettings
            {
                Routing = new RoutingSettings
                {
                    MaxTier = ModelTier.T1,
                    AllowedModels = new() { "m" },
                },
                Quota = new QuotaSettings { MaxConcurrentRuns = 1, MaxRequestsPerDay = 7 },
                Review = new ReviewSettings { RequireIndependentReview = true },
            }
        );
        Assert.Equal(ModelTier.T1, eff.MaxTier);
        Assert.Equal(new[] { "m" }, eff.AllowedModels);
        Assert.Equal(1, eff.MaxConcurrentRuns);
        Assert.Equal(7, eff.MaxRequestsPerDay);
        Assert.True(eff.RequireIndependentReview);
    }

    [Fact]
    public void ResolveForRun_FailsClosedOnCorruptSettings()
    {
        var svc = Service();
        Assert.Throws<ProjectConfigurationException>(() => svc.ResolveForRun("{ broken"));
        Assert.Throws<ProjectConfigurationException>(() =>
            svc.ResolveForRun("{\"schemaVersion\":7}")
        );

        var (settings, effective, error) = svc.TryResolve("{ broken");
        Assert.Null(settings);
        Assert.NotNull(error);
        Assert.NotNull(effective);
    }
}
