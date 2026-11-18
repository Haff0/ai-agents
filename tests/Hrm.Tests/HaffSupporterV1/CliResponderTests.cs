using System.Net.Http.Json;
using System.Text.Json;
using ConnectAI.Http;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Cost;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.Security;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Security;
using Hrm.Tests.Sandbox;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class CliResponderTests
{
    [Fact]
    public async Task ConfiguredCli_UsesRealClientWithFakeRunnerAndSubscriptionBudgetReservation()
    {
        using var fixture = new HaffFixture(cliBackend: true);
        var id = await fixture.BindingAsync();
        fixture.Message();
        await fixture.CycleAsync(id);
        var turn = Assert.Single(await fixture.TurnsAsync());
        Assert.Equal(ChatTurnStatus.Completed, turn.Status);
        Assert.Null(turn.CostUsd);
        Assert.Equal(0.1m, turn.ReservedUsd);
        Assert.Equal(1, fixture.CliRunner.Calls);
        Assert.Equal(AiCliToolPolicy.NoTools, fixture.CliRunner.LastRequest!.ToolPolicy);
        Assert.False(Directory.Exists(fixture.CliRunner.LastRequest.WorkDir));
        Assert.Equal(0, fixture.Responder.Calls);
    }

    [Theory]
    [InlineData("exit")]
    [InlineData("timeout")]
    [InlineData("provider")]
    [InlineData("unavailable")]
    public async Task CliFailure_LeavesUnknownWithoutRetryAndWithoutStderr(string failure)
    {
        using var fixture = new HaffFixture(cliBackend: true);
        var id = await fixture.BindingAsync();
        fixture.CliRunner.Result = new(
            failure == "timeout" ? -1 : 1,
            "",
            "fake-cli-secret https://login.invalid",
            failure == "timeout",
            TimeSpan.Zero,
            false
        )
        {
            ProviderFailure = failure == "provider" ? new(AiProviderFailureKind.AuthExpired) : null,
        };
        if (failure == "unavailable")
            fixture.CliAvailability.Report([new("claude", "claude", false, null, "not installed")]);
        fixture.Message();
        await fixture.CycleAsync(id);
        await fixture.CycleAsync(id);
        var turn = Assert.Single(await fixture.TurnsAsync());
        Assert.Equal(ChatTurnStatus.Unknown, turn.Status);
        Assert.Equal(failure == "unavailable" ? 0 : 1, fixture.CliRunner.Calls);
        if (failure == "unavailable")
            Assert.Equal("chat.cli_backend_unavailable", turn.ErrorCode);
        Assert.DoesNotContain("fake-cli-secret", turn.ErrorCode!);
        Assert.All(
            fixture.Rocket.Sent.Values,
            m =>
            {
                Assert.DoesNotContain("fake-cli-secret", m.Text);
                Assert.DoesNotContain("login.invalid", m.Text);
            }
        );
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Subscription_StillHonoursDailyBudgetAndRequestsPerWindow(bool budget)
    {
        using var fixture = new HaffFixture(cliBackend: true);
        var id = await fixture.BindingAsync();
        using (var scope = fixture.Scope())
        {
            var options = scope
                .ServiceProvider.GetRequiredService<IOptions<RocketChatOptions>>()
                .Value;
            if (budget)
                options.DailyBudgetUsd = options.MaxTurnUsd;
            else
                options.RequestsPerWindow = 1;
        }
        fixture.Message(id: "one");
        await fixture.CycleAsync(id);
        fixture.Message(id: "two");
        await fixture.CycleAsync(id);
        Assert.Equal(1, fixture.CliRunner.Calls);
        Assert.Contains(await fixture.TurnsAsync(), t => t.Status == ChatTurnStatus.Blocked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Health_ReportsOnlyBackendMetadata(bool cli)
    {
        using var fixture = new HaffFixture(cliBackend: cli);
        using var client = fixture.Client();
        var health = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/integrations/rocket-chat/health"
        );
        Assert.Equal(cli ? "cli" : "http", health.GetProperty("backend").GetString());
        var json = health.GetRawText();
        Assert.DoesNotContain("ContentKey", json);
        Assert.DoesNotContain("Executable", json);
        Assert.DoesNotContain("Token", json);
    }

    [Theory]
    [InlineData("AllowCliBackend", "AllowCliBackend")]
    [InlineData("TextOnly", "TextOnly")]
    [InlineData("AllowedClis", "AllowedClis")]
    [InlineData("RequireSandbox", "RequireSandbox")]
    [InlineData("Sandbox", "isolation")]
    [InlineData("Timeout", "TimeoutSeconds")]
    [InlineData("ExtraArgs", "ExtraArgs")]
    [InlineData("VersionArgs", "VersionArgs")]
    public void MissingSafetyLatch_FailsOptionsStartupValidation(string missing, string expected)
    {
        var values = ValidConfiguration();
        switch (missing)
        {
            case "AllowCliBackend":
                values["RocketChat:AllowCliBackend"] = "false";
                break;
            case "TextOnly":
                values["AiConnections:chat:TextOnly"] = "false";
                break;
            case "AllowedClis":
                values["RocketChat:Cli:AllowedClis:0"] = "codex";
                break;
            case "RequireSandbox":
                values["RocketChat:Cli:RequireSandbox"] = "false";
                break;
            case "Sandbox":
                values["Sandbox:Backend"] = "None";
                break;
            case "Timeout":
                values["AiConnections:chat:TimeoutSeconds"] = "1";
                break;
            case "ExtraArgs":
                values["AiCli:Providers:claude:ExtraArgs:0"] = "--tools";
                break;
            case "VersionArgs":
                values["AiCli:Providers:claude:VersionArgs:0"] = "--help";
                break;
        }
        var config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var options = config.GetSection("RocketChat").Get<RocketChatOptions>()!;
        var result = new ChatOptionsValidator(config).Validate(null, options);
        Assert.True(result.Failed);
        Assert.Contains(expected, result.FailureMessage);
    }

    [Fact]
    public void FullyConfiguredCli_PassesValidator()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(ValidConfiguration()).Build();
        Assert.True(
            new ChatOptionsValidator(config)
                .Validate(null, config.GetSection("RocketChat").Get<RocketChatOptions>()!)
                .Succeeded
        );
    }

    [Fact]
    public async Task PerToken_UnpricedModelIsRejectedBeforeRunner()
    {
        using var harness = new Harness(subscription: false);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Responder.RespondAsync(new("hi", [], null), default)
        );
        Assert.Equal("chat.price_required", error.Message);
        Assert.Equal(0, harness.Runner.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PerToken_RequiresSufficientReservationBeforeSingleInvocation(bool overBudget)
    {
        using var harness = new Harness(subscription: false);
        harness.Pricing.Models["m"] = new() { InputPer1M = 1, OutputPer1M = 2 };
        if (overBudget)
            harness.Settings.MaxTurnUsd = 0.000001m;
        if (overBudget)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                harness.Responder.RespondAsync(new("hi", [], null), default)
            );
            Assert.Equal(0, harness.Runner.Calls);
        }
        else
        {
            var answer = await harness.Responder.RespondAsync(new("hi", [], null), default);
            Assert.Equal(1, harness.Runner.Calls);
            Assert.NotNull(answer.CostUsd);
            Assert.Equal(64, answer.PromptHash.Length);
        }
    }

    [Fact]
    public async Task InternalTimeout_AndStderrStayOutOfConfiguredResponderLog()
    {
        using var harness = new Harness();
        harness.Settings.TimeoutSeconds = 1;
        harness.Runner.During = async ct =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return harness.Runner.Result;
        };
        var error = await Assert.ThrowsAsync<AiProviderException>(() =>
            harness.Configured.RespondAsync(new("hi", [], null), default)
        );
        Assert.Equal("chat.cli_timeout", error.Message);
        Assert.Equal(1, harness.Runner.Calls);
        harness.Runner.During = null;
        harness.Runner.Result = new(
            1,
            "",
            "fake-cli-secret https://login.invalid",
            false,
            TimeSpan.Zero,
            false
        );
        await Assert.ThrowsAsync<AiProviderException>(() =>
            harness.Configured.RespondAsync(new("hi", [], null), default)
        );
        Assert.DoesNotContain("fake-cli-secret", harness.Logger.All);
        Assert.DoesNotContain("login.invalid", harness.Logger.All);
        Assert.Contains("cli", harness.Logger.All);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnprobedOrChangedVersion_IsUnavailableBeforeRunner(bool probed)
    {
        using var harness = new Harness(probe: probed);
        if (probed)
            harness.Availability.Report([
                new("claude", "claude", true, "2.1.999 (Claude Code) [sandbox]", null),
            ]);
        await Assert.ThrowsAsync<ChatCliBackendUnavailableException>(() =>
            harness.Responder.RespondAsync(new("hi", [], null), default)
        );
        Assert.Equal(0, harness.Runner.Calls);
    }

    [Fact]
    public async Task StartupChecksActualIsolationCapabilities()
    {
        using var harness = new Harness();
        harness.Backend.Availability = new(true, "fake", SandboxCapabilities.EnvironmentIsolation);
        var startup = new ChatCliStartupCheck(
            Options.Create(harness.Settings),
            Options.Create(harness.Connections),
            harness.Guard,
            NullLogger<ChatCliStartupCheck>.Instance
        );
        var error = await Assert.ThrowsAsync<OptionsValidationException>(() =>
            startup.StartAsync(default)
        );
        Assert.Contains("FilesystemIsolation", error.Message);
        Assert.Equal(0, harness.Runner.Calls);
    }

    private static Dictionary<string, string?> ValidConfiguration()
    {
        var profile = TriggerAndBoundaryTests.Profile();
        return new()
        {
            ["RocketChat:Enabled"] = "true",
            ["RocketChat:AllowCliBackend"] = "true",
            ["RocketChat:AiConnection"] = "chat",
            ["RocketChat:ContentKey"] = Convert.ToBase64String(new byte[32]),
            ["RocketChat:DailyBudgetUsd"] = "1",
            ["RocketChat:MaxTurnUsd"] = "0.1",
            ["RocketChat:Cli:AllowedClis:0"] = "claude",
            ["RocketChat:Cli:RequireSandbox"] = "true",
            ["RocketChat:Connections:0:Id"] = profile.Id,
            ["RocketChat:Connections:0:TenantId"] = profile.TenantId.ToString(),
            ["RocketChat:Connections:0:BaseUrl"] = profile.BaseUrl,
            ["RocketChat:Connections:0:AllowedOrigin"] = profile.AllowedOrigin,
            ["RocketChat:Connections:0:UserId"] = profile.UserId,
            ["RocketChat:Connections:0:TokenEnv"] = profile.TokenEnv,
            ["RocketChat:Connections:0:VerifiedVersion"] = profile.VerifiedVersion,
            ["RocketChat:Connections:0:CapabilityEvidence"] = profile.CapabilityEvidence,
            ["RocketChat:Connections:0:CapabilitiesVerified"] = "true",
            ["RocketChat:Connections:0:RoomIds:0"] = "room",
            ["AiConnections:chat:Kind"] = "Cli",
            ["AiConnections:chat:Cli"] = "claude",
            ["AiConnections:chat:Model"] = "m",
            ["AiConnections:chat:TextOnly"] = "true",
            ["AiConnections:chat:TimeoutSeconds"] = "60",
            ["AiCli:Providers:claude:Executable"] = "claude",
            ["Sandbox:Backend"] = "Docker",
        };
    }

    private sealed class Harness : IDisposable
    {
        public RocketChatOptions Settings { get; } =
            new()
            {
                Enabled = true,
                AllowCliBackend = true,
                AiConnection = "chat",
                MaxTurnUsd = 0.1m,
                DailyBudgetUsd = 1,
                Cli = new() { AllowedClis = ["claude"] },
            };
        public AiConnectionsOptions Connections { get; } = new();
        public FakeChatCliRunner Runner { get; } = new();
        public CliAvailabilityRegistry Availability { get; } = new();
        public FakeBackend Backend { get; } =
            new(
                "Docker",
                capabilities: SandboxCapabilities.FilesystemIsolation
                    | SandboxCapabilities.EnvironmentIsolation
            );
        public ChatCliBackendGuard Guard { get; }
        public CliSupporterResponder Responder { get; }
        public ConfiguredSupporterResponder Configured { get; }
        public ListLogger<ConfiguredSupporterResponder> Logger { get; } = new();
        public PricingOptions Pricing { get; } = new();
        private readonly ProviderGate _gate;

        public Harness(bool subscription = true, bool probe = true)
        {
            Connections.Connections["chat"] = new()
            {
                Kind = AiConnectionKind.Cli,
                Cli = "claude",
                TextOnly = true,
                Model = "m",
                TimeoutSeconds = 60,
            };
            var cli = new AiCliOptions();
            cli.Providers["claude"] = new();
            var sandbox = new SandboxOptions { Backend = "Docker", AvailabilityCacheSeconds = 0 };
            if (probe)
                Availability.Report([
                    new(
                        "claude",
                        "claude",
                        true,
                        AiCliAdapterHelpers.VerifiedClaudeVersion + " [sandbox]",
                        null
                    ),
                ]);
            Guard = new(
                Options.Create(Settings),
                Options.Create(Connections),
                Options.Create(cli),
                new StaticOptionsMonitor<SandboxOptions>(sandbox),
                SandboxTestHelpers.Selector(sandbox, "Development", Backend),
                Availability
            );
            var pricing = Pricing;
            if (subscription)
                pricing.Billing["claude"] = CliBilling.Subscription;
            var prices = new CostCalculator(
                Options.Create(pricing),
                Options.Create(new CostOptions())
            );
            var safety = new ChatSafety(
                new DefaultOutputRedactor(),
                new RegexSecretScanner(Options.Create(new SecretScanOptions())),
                Options.Create(Settings)
            );
            var factory = new AiConnectionFactory(
                Options.Create(Connections),
                new ConfigurationBuilder().Build(),
                new UnusedHttpFactory(),
                new BasicAiTextFilter(),
                new CliConnectionClientFactory(
                    Runner,
                    [new ConnectAI.Cli.Usage.ClaudeUsageParser()]
                )
            );
            _gate = new(
                new ProviderPolicyRegistry(Options.Create(new ProviderResilienceOptions())),
                TimeProvider.System
            );
            Responder = new(
                Options.Create(Settings),
                Guard,
                factory,
                AgentPrompts.Default,
                safety,
                prices,
                _gate
            );
            Configured = new(
                Options.Create(Settings),
                Options.Create(Connections),
                new HttpSupporterResponder(
                    Options.Create(Settings),
                    Options.Create(Connections),
                    factory,
                    AgentPrompts.Default,
                    safety,
                    prices,
                    _gate
                ),
                Responder,
                Logger
            );
        }

        public void Dispose() => _gate.Dispose();
    }

    private sealed class UnusedHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("CLI must not use HTTP");
    }
}

public sealed class FakeChatCliRunner : IAiCliRunner
{
    public int Calls { get; private set; }
    public AiCliRequest? LastRequest { get; private set; }
    public Func<CancellationToken, Task<AiCliResult>>? During { get; set; }
    public AiCliResult Result { get; set; } =
        new(
            0,
            "{\"result\":\"Câu trả lời CLI.\",\"total_cost_usd\":99,\"usage\":{\"input_tokens\":100,\"output_tokens\":10}}",
            "",
            false,
            TimeSpan.Zero,
            false
        );

    public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
    {
        Calls++;
        LastRequest = request;
        Assert.Empty(Directory.EnumerateFileSystemEntries(request.WorkDir));
        Assert.Equal(AiCliToolPolicy.NoTools, request.ToolPolicy);
        Assert.Null(request.Env);
        Assert.Null(request.AllowedTools);
        return During is null ? Task.FromResult(Result) : During(ct);
    }
}
