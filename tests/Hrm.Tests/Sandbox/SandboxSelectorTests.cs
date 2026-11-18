using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;

namespace Hrm.Tests.Sandbox;

public class SandboxSelectorTests
{
    private static FakeBackend Docker(bool available = true) =>
        new(
            SandboxBackendNames.Docker,
            available,
            capabilities: SandboxCapabilities.FilesystemIsolation
        );

    private static FakeBackend Job(bool available = true) =>
        new(SandboxBackendNames.JobObject, available);

    private static FakeBackend None() => new(SandboxBackendNames.None, unsandboxed: true);

    [Fact]
    public async Task Auto_PicksFirstAvailableByPriority()
    {
        var docker = Docker(available: false);
        var job = Job();
        var selector = SandboxTestHelpers.Selector(
            new SandboxOptions(),
            "Production",
            docker,
            job,
            None()
        );

        var selection = await selector.SelectAsync(CancellationToken.None);

        Assert.Same(job, selection.Backend);
        Assert.Contains(selection.Skipped, s => s.StartsWith("Docker"));
    }

    [Fact]
    public async Task Auto_RespectsConfiguredPriorityOrder()
    {
        var docker = Docker();
        var job = Job();
        var options = new SandboxOptions { Priority = { "JobObject", "Docker" } };

        var selection = await SandboxTestHelpers
            .Selector(options, "Production", docker, job)
            .SelectAsync(CancellationToken.None);

        Assert.Same(job, selection.Backend);
    }

    [Fact]
    public async Task ExplicitBackend_NeverFallsBackToAnother()
    {
        var options = new SandboxOptions { Backend = "Docker" };
        var selector = SandboxTestHelpers.Selector(
            options,
            "Production",
            Docker(available: false),
            Job()
        );

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            selector.SelectAsync(CancellationToken.None)
        );

        Assert.Contains("Docker", ex.Message);
        Assert.IsAssignableFrom<InvalidOperationException>(ex);
    }

    [Fact]
    public async Task Production_RejectsNoSandbox_WhenExplicitlyConfigured()
    {
        var options = new SandboxOptions { Backend = "None" };
        var selector = SandboxTestHelpers.Selector(options, "Production", None());

        var ex = await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            selector.SelectAsync(CancellationToken.None)
        );

        Assert.Contains("production", ex.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Production")]
    [InlineData("production")]
    public async Task UnsetOrProductionEnvironment_CountsAsProduction(string? environment)
    {
        var options = new SandboxOptions { Backend = "None", AllowNoSandbox = true };
        var selector = SandboxTestHelpers.Selector(options, environment!, None());

        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            selector.SelectAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task Production_AutoWithAllowNoSandbox_NeverFallsToNoSandbox()
    {
        var options = new SandboxOptions { AllowNoSandbox = true };
        var selector = SandboxTestHelpers.Selector(
            options,
            "Production",
            Docker(available: false),
            None()
        );

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            selector.SelectAsync(CancellationToken.None)
        );

        Assert.Contains("production", ex.Message);
    }

    [Fact]
    public async Task Development_NoSandbox_NeedsExplicitConsent()
    {
        var withoutConsent = SandboxTestHelpers.Selector(
            new SandboxOptions(),
            "Development",
            Docker(available: false),
            None()
        );
        await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            withoutConsent.SelectAsync(CancellationToken.None)
        );

        var allowed = SandboxTestHelpers.Selector(
            new SandboxOptions { AllowNoSandbox = true },
            "Development",
            Docker(available: false),
            None()
        );
        var selection = await allowed.SelectAsync(CancellationToken.None);
        Assert.True(selection.Backend.IsUnsandboxed);

        var explicitNone = SandboxTestHelpers.Selector(
            new SandboxOptions { Backend = "None" },
            "Development",
            None()
        );
        Assert.True((await explicitNone.SelectAsync(CancellationToken.None)).Backend.IsUnsandboxed);
    }

    [Fact]
    public async Task Development_PrefersRealSandboxOverNoSandbox()
    {
        var docker = Docker();
        var selector = SandboxTestHelpers.Selector(
            new SandboxOptions { AllowNoSandbox = true },
            "Development",
            docker,
            None()
        );

        Assert.Same(docker, (await selector.SelectAsync(CancellationToken.None)).Backend);
    }

    [Fact]
    public async Task NothingAvailable_ExplainsEachSkippedBackend()
    {
        var selector = SandboxTestHelpers.Selector(
            new SandboxOptions(),
            "Production",
            Docker(available: false),
            Job(available: false)
        );

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            selector.SelectAsync(CancellationToken.None)
        );

        Assert.Contains("Docker: fake unavailable", ex.Message);
        Assert.Contains("JobObject: fake unavailable", ex.Message);
        Assert.Contains("Bubblewrap", ex.Message);
    }

    [Fact]
    public async Task AvailabilityIsCached_AndCacheCanBeInvalidated()
    {
        var docker = Docker();
        var selector = SandboxTestHelpers.Selector(new SandboxOptions(), "Production", docker);

        await selector.SelectAsync(CancellationToken.None);
        await selector.SelectAsync(CancellationToken.None);
        Assert.Equal(1, docker.CheckCount);

        selector.InvalidateCache();
        await selector.SelectAsync(CancellationToken.None);
        Assert.Equal(2, docker.CheckCount);
    }

    [Fact]
    public async Task ThrowingAvailabilityCheck_IsTreatedAsUnavailable()
    {
        var broken = new ThrowingBackend();
        var job = Job();
        var selector = SandboxTestHelpers.Selector(
            new SandboxOptions { Priority = { "Docker", "JobObject" } },
            "Production",
            broken,
            job
        );

        var selection = await selector.SelectAsync(CancellationToken.None);

        Assert.Same(job, selection.Backend);
        Assert.Contains(selection.Skipped, s => s.Contains("boom"));
    }

    private sealed class ThrowingBackend : ISandboxBackend
    {
        public string Name => SandboxBackendNames.Docker;

        public bool IsUnsandboxed => false;

        public string Limitations => string.Empty;

        public Task<SandboxAvailability> CheckAvailabilityAsync(CancellationToken ct) =>
            throw new InvalidOperationException("boom");

        public ISandbox Create() => throw new NotSupportedException();
    }
}

public class SandboxStartupGuardTests
{
    private static SandboxStartupGuard Guard(
        SandboxOptions options,
        string environment,
        ListLogger<SandboxStartupGuard> logger,
        params ISandboxBackend[] backends
    ) => new(SandboxTestHelpers.Selector(options, environment, backends), logger);

    [Fact]
    public async Task Production_WithNoSandboxOnly_RefusesToStart()
    {
        var guard = Guard(
            new SandboxOptions { Backend = "None" },
            "Production",
            new ListLogger<SandboxStartupGuard>(),
            new FakeBackend(SandboxBackendNames.None, unsandboxed: true)
        );

        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            guard.EnsureAsync(CancellationToken.None)
        );
    }

    [Fact]
    public async Task Development_NoSandbox_StartsButWarnsLoudly()
    {
        var logger = new ListLogger<SandboxStartupGuard>();
        var guard = Guard(
            new SandboxOptions { Backend = "None" },
            "Development",
            logger,
            new FakeBackend(SandboxBackendNames.None, unsandboxed: true)
        );

        var selection = await guard.EnsureAsync(CancellationToken.None);

        Assert.True(selection.Backend.IsUnsandboxed);
        Assert.Contains("Warning", logger.All);
        Assert.Contains("SANDBOX TẮT", logger.All);
    }

    [Fact]
    public async Task WeakBackend_LogsWhichGuaranteesAreMissing()
    {
        var logger = new ListLogger<SandboxStartupGuard>();
        var guard = Guard(
            new SandboxOptions { Backend = "JobObject" },
            "Production",
            logger,
            new FakeBackend(
                SandboxBackendNames.JobObject,
                capabilities: SandboxCapabilities.ProcessLimit
            )
        );

        await guard.EnsureAsync(CancellationToken.None);

        Assert.Contains("FilesystemIsolation", logger.All);
        Assert.Contains("NetworkAllowlist", logger.All);
    }

    [Fact]
    public async Task NothingAvailable_RefusesToStart()
    {
        var guard = Guard(
            new SandboxOptions(),
            "Production",
            new ListLogger<SandboxStartupGuard>(),
            new FakeBackend(SandboxBackendNames.Docker, available: false)
        );

        await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            guard.EnsureAsync(CancellationToken.None)
        );
    }

    [Fact]
    public void Missing_ListsCapabilitiesNotProvided()
    {
        var missing = SandboxStartupGuard.Missing(
            SandboxCapabilities.FilesystemIsolation | SandboxCapabilities.MemoryLimit
        );

        Assert.DoesNotContain(SandboxCapabilities.FilesystemIsolation, missing);
        Assert.Contains(SandboxCapabilities.NetworkAllowlist, missing);
        Assert.Contains(SandboxCapabilities.ProcessLimit, missing);
    }
}
