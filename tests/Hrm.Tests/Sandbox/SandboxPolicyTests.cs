using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Routing;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Sandbox;

public class SandboxPolicyTests
{
    private static SandboxPolicy Resolve(
        SandboxOptions? options = null,
        string cli = "claude",
        ModelTier? tier = null,
        bool sensitive = false,
        TimeSpan? timeout = null,
        SandboxEnvVar[]? env = null
    ) =>
        SandboxPolicyResolver.Resolve(
            options ?? new SandboxOptions(),
            new SandboxPolicyInput(
                cli,
                new SandboxHint(tier, sensitive),
                timeout ?? TimeSpan.FromMinutes(5),
                env ?? Array.Empty<SandboxEnvVar>()
            )
        );

    [Theory]
    [InlineData(ModelTier.T0, 1, 2048)]
    [InlineData(ModelTier.T1, 1, 2048)]
    [InlineData(ModelTier.T2, 2, 4096)]
    [InlineData(ModelTier.T3, 4, 8192)]
    [InlineData(ModelTier.T4, 4, 8192)]
    public void TierMapsToResourceLimits(ModelTier tier, double cpu, int memoryMb)
    {
        var policy = Resolve(tier: tier);

        Assert.Equal(cpu, policy.Cpu);
        Assert.Equal(memoryMb, policy.MemoryMb);
        Assert.Equal(SandboxPolicyResolver.StandardProfile, policy.Profile);
    }

    [Fact]
    public void MissingHint_FallsBackToT1Limits()
    {
        var policy = SandboxPolicyResolver.Resolve(
            new SandboxOptions(),
            new SandboxPolicyInput(
                "claude",
                null,
                TimeSpan.FromSeconds(30),
                Array.Empty<SandboxEnvVar>()
            )
        );

        Assert.Equal(1, policy.Cpu);
        Assert.Equal(2048, policy.MemoryMb);
    }

    [Fact]
    public void TimeoutIsRoundedUpToWholeSeconds()
    {
        Assert.Equal(301, Resolve(timeout: TimeSpan.FromSeconds(300.2)).TimeoutSec);
        Assert.Equal(900, Resolve(timeout: TimeSpan.FromMinutes(15)).TimeoutSec);
    }

    [Fact]
    public void DefaultNetwork_IsProviderDomainOnly()
    {
        var policy = Resolve(cli: "claude");

        Assert.Equal(SandboxNetworkMode.Allowlist, policy.Network.Mode);
        Assert.Equal(new[] { "api.anthropic.com" }, policy.Network.AllowedDomains);
    }

    [Theory]
    [InlineData(false, SandboxNetworkMode.None)]
    [InlineData(true, SandboxNetworkMode.Allowlist)]
    public void ProjectNetworkPolicy_OverridesProviderAllowlist(
        bool allow,
        SandboxNetworkMode expected
    )
    {
        var options = new SandboxOptions { ExtraAllowedDomains = { "api.nuget.org" } };
        var policy = SandboxPolicyResolver.Resolve(
            options,
            new SandboxPolicyInput(
                "claude",
                new SandboxHint(AllowNetwork: allow),
                TimeSpan.FromMinutes(5),
                Array.Empty<SandboxEnvVar>()
            )
        );

        Assert.Equal(expected, policy.Network.Mode);
        if (!allow)
            Assert.Empty(policy.Network.AllowedDomains);
        else
            Assert.Contains("api.anthropic.com", policy.Network.AllowedDomains);
    }

    [Fact]
    public void UnknownCli_HasNoNetwork()
    {
        var options = new SandboxOptions { ExtraAllowedDomains = { "api.nuget.org" } };

        var policy = Resolve(options, cli: "mystery-cli");

        Assert.Equal(SandboxNetworkMode.None, policy.Network.Mode);
        Assert.Empty(policy.Network.AllowedDomains);
    }

    [Fact]
    public void StandardProfile_AddsExtraDomainsAndMounts()
    {
        var options = new SandboxOptions
        {
            ExtraAllowedDomains = { "API.nuget.org" },
            ReadOnlyMounts =
            {
                new SandboxMountOptions { HostPath = "/var/cache/nuget", ContainerPath = "/nuget" },
            },
        };

        var policy = Resolve(options);

        Assert.Equal(new[] { "api.anthropic.com", "api.nuget.org" }, policy.Network.AllowedDomains);
        var mount = Assert.Single(policy.ReadOnlyMounts);
        Assert.True(mount.ReadOnly);
        Assert.Equal("/nuget", mount.ContainerPath);
    }

    [Fact]
    public void SensitiveArea_UsesStrictProfile_NoExtraDomains_NoMounts_TighterLimits()
    {
        var options = new SandboxOptions
        {
            ExtraAllowedDomains = { "api.nuget.org" },
            ReadOnlyMounts =
            {
                new SandboxMountOptions { HostPath = "/var/cache/nuget", ContainerPath = "/nuget" },
            },
        };

        var policy = Resolve(options, tier: ModelTier.T4, sensitive: true);

        Assert.Equal(SandboxPolicyResolver.StrictProfile, policy.Profile);
        Assert.Equal(new[] { "api.anthropic.com" }, policy.Network.AllowedDomains);
        Assert.Empty(policy.ReadOnlyMounts);
        Assert.Equal(options.StrictLimits.Cpu, policy.Cpu);
        Assert.Equal(options.StrictLimits.MemoryMb, policy.MemoryMb);
        Assert.Equal(options.StrictLimits.DiskMb, policy.DiskMb);
        Assert.Equal(options.StrictLimits.MaxProcesses, policy.MaxProcesses);
    }

    [Fact]
    public void StrictNeverLoosensLimitsOfLowTier()
    {
        var policy = Resolve(tier: ModelTier.T0, sensitive: true);

        Assert.Equal(1, policy.Cpu);
        Assert.Equal(2048, policy.MemoryMb);
    }

    [Fact]
    public void ConfiguredProviderDomains_ReplaceDefaultsPerCli()
    {
        var options = new SandboxOptions();
        options.ProviderDomains["claude"] = new List<string>
        {
            "bedrock-runtime.us-east-1.amazonaws.com",
        };

        var policy = Resolve(options);

        Assert.Equal(
            new[] { "bedrock-runtime.us-east-1.amazonaws.com" },
            policy.Network.AllowedDomains
        );
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("http://api.anthropic.com")]
    [InlineData("api.anthropic.com/path")]
    [InlineData("a b.com")]
    [InlineData("*.com.")]
    public void InvalidDomain_IsRejected(string domain)
    {
        Assert.Throws<ArgumentException>(() => SandboxNetworkPolicy.Allowlist(new[] { domain }));
    }

    [Fact]
    public void WildcardAndDuplicateDomains_AreNormalized()
    {
        var network = SandboxNetworkPolicy.Allowlist(
            new[] { "*.Example.com", "b.example.com", "b.example.com", " " }
        );

        Assert.Equal(new[] { "*.example.com", "b.example.com" }, network.AllowedDomains);
    }

    [Fact]
    public void EmptyAllowlist_BecomesNone()
    {
        Assert.Same(
            SandboxNetworkPolicy.None,
            SandboxNetworkPolicy.Allowlist(Array.Empty<string>())
        );
        Assert.Equal(SandboxNetworkMode.None, SandboxNetworkPolicy.None.Mode);
    }

    [Fact]
    public void Describe_AndToString_NeverContainSecretValues()
    {
        var env = new SandboxEnvVar("ANTHROPIC_API_KEY", "sk-ant-super-secret-value");

        var policy = Resolve(env: new[] { env });

        Assert.Contains("ANTHROPIC_API_KEY", policy.Describe());
        Assert.DoesNotContain("sk-ant-super-secret-value", policy.Describe());
        Assert.DoesNotContain("sk-ant-super-secret-value", env.ToString());
        Assert.DoesNotContain("sk-ant-super-secret-value", policy.ToString());
        Assert.Equal(new[] { "ANTHROPIC_API_KEY" }, policy.EnvNames);
    }

    [Theory]
    [InlineData(0, 1, 1, 1)]
    [InlineData(1, 0, 1, 1)]
    [InlineData(1, 1, 0, 1)]
    [InlineData(1, 1, 1, 0)]
    public void Validate_RejectsNonPositiveLimits(
        double cpu,
        int memoryMb,
        int maxProcesses,
        int diskMb
    )
    {
        var policy = new SandboxPolicy(
            "x",
            cpu,
            memoryMb,
            10,
            maxProcesses,
            diskMb,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );

        Assert.Throws<ArgumentOutOfRangeException>(policy.Validate);
    }

    [Fact]
    public void Options_EffectivePriority_DefaultsAndOverrides()
    {
        var options = new SandboxOptions();
        Assert.Equal(new[] { "Docker", "Bubblewrap", "JobObject" }, options.EffectivePriority);

        options.Priority.Add("JobObject");
        Assert.Equal(new[] { "JobObject" }, options.EffectivePriority);
    }

    [Fact]
    public void SensitiveAreaDetection_MatchesTheRoutingRuleReason()
    {
        // Hợp đồng giữa RuleBasedGuard (reason) và SandboxSensitivity: đổi câu chữ reason sẽ làm test này đỏ.
        var guard = new RuleBasedGuard(Options.Create(new RoutingOptions()));

        var sensitive = guard.Evaluate(
            new RoutingInput("Sửa luồng auth", "đổi token", new[] { "src/Auth/Login.cs" })
        );
        var ordinary = guard.Evaluate(
            new RoutingInput("Đổi màu nút", "chỉ CSS", new[] { "web/site.css" })
        );

        Assert.True(SandboxSensitivity.FromRoutingReasons(sensitive.Reasons));
        Assert.False(SandboxSensitivity.FromRoutingReasons(ordinary.Reasons));
        Assert.False(SandboxSensitivity.FromRoutingReasons(null));
    }
}
