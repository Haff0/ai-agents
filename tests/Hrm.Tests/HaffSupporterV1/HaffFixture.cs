using System.Net;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Chat;
using Hrm.Infrastructure.Chat;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Tenancy;
using Hrm.Tests.Workspace;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Hrm.Tests.HaffSupporterV1;

public sealed class HaffFixture : TenancyApiFactory
{
    private readonly bool _cliBackend;
    private readonly bool _slack;
    private readonly TempDir _temp = new();
    private readonly string _key = Convert.ToBase64String(
        System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)
    );

    public HaffFixture(bool cliBackend = false, bool slack = false)
    {
        _cliBackend = cliBackend;
        _slack = slack;
        if (slack)
        {
            Environment.SetEnvironmentVariable(SlackTokenEnv, "xoxb-test-only-token-0001");
            Environment.SetEnvironmentVariable(SlackSecretEnv, "test-only-signing-secret");
        }
        CliAvailability.Report([
            new(
                "claude",
                "claude",
                true,
                AiCliAdapterHelpers.VerifiedClaudeVersion + " [sandbox]",
                null
            ),
        ]);
        Rocket.CurrentUtc = () => Clock.GetUtcNow().UtcDateTime;
    }

    public const string SlackTokenEnv = "HAFF_TEST_SLACK_TOKEN";
    public const string SlackSecretEnv = "HAFF_TEST_SLACK_SECRET";
    public const string SlackSigningSecret = "test-only-signing-secret";

    public ManualClock Clock { get; } = new();
    public Hrm.Tests.HaffChannels.FakeSlackApi SlackApi { get; } = new();
    public FakeRocket Rocket { get; } = new();
    public FakeResponder Responder { get; } = new();
    public FakeChatCliRunner CliRunner { get; } = new();
    public CliAvailabilityRegistry CliAvailability { get; } = new();

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraConfig() =>
        new Dictionary<string, string?>
        {
            ["Auth:ApiKeys:0:Scopes:6"] = "admin",
            ["Auth:ApiKeys:4:Scopes:6"] = "admin",
            ["ApiContract:CursorKeyRingPath"] = _temp.Sub("keys"),
            ["Notifications:PublicBaseUrl"] = "https://hrm.example.com",
            ["RocketChat:Enabled"] = "true",
            ["RocketChat:PilotAccepted"] = "true",
            ["RocketChat:CodeTasksEnabled"] = "true",
            ["RocketChat:ContentKey"] = _key,
            ["RocketChat:AiConnection"] = "haff-test",
            ["RocketChat:DailyBudgetUsd"] = "1",
            ["RocketChat:MaxTurnUsd"] = "0.1",
            ["RocketChat:Connections:0:Id"] = "personal",
            ["RocketChat:Connections:0:TenantId"] = TenantA.ToString(),
            ["RocketChat:Connections:0:BaseUrl"] = "https://rocket.example.com/",
            ["RocketChat:Connections:0:AllowedOrigin"] = "https://rocket.example.com",
            ["RocketChat:Connections:0:UserId"] = "owner",
            ["RocketChat:Connections:0:TokenEnv"] = "HAFF_TEST_ONLY_TOKEN",
            ["RocketChat:Connections:0:VerifiedVersion"] = "7.10.0",
            ["RocketChat:Connections:0:CapabilityEvidence"] = "test-only-fake-not-live",
            ["RocketChat:Connections:0:CapabilitiesVerified"] = "true",
            ["RocketChat:Connections:0:RoomIds:0"] = "room",
            ["RocketChat:Connections:0:RoomIds:1"] = "room2",
            ["AiConnections:haff-test:Kind"] = _cliBackend ? "Cli" : "Http",
            ["AiConnections:haff-test:Cli"] = "claude",
            ["AiConnections:haff-test:TextOnly"] = "true",
            ["AiConnections:haff-test:Provider"] = "openai-compatible",
            ["AiConnections:haff-test:BaseUrl"] = "https://provider.example.com/v1",
            ["AiConnections:haff-test:Model"] = "fake-priced-model",
        }
            .Concat(
                _cliBackend
                    ? new Dictionary<string, string?>
                    {
                        ["RocketChat:AllowCliBackend"] = "true",
                        ["RocketChat:Cli:AllowedClis:0"] = "claude",
                        ["RocketChat:Cli:RequireSandbox"] = "true",
                        ["Sandbox:Backend"] = "Docker",
                        ["Pricing:Billing:claude"] = "Subscription",
                    }
                    : []
            )
            .Concat(
                _slack
                    ? new Dictionary<string, string?>
                    {
                        ["Slack:Enabled"] = "true",
                        ["Slack:Connections:0:Id"] = "slack-main",
                        ["Slack:Connections:0:TenantId"] = TenantA.ToString(),
                        ["Slack:Connections:0:TeamId"] = "T0TEAM",
                        ["Slack:Connections:0:BotUserId"] = "U0BOT",
                        ["Slack:Connections:0:BotTokenEnv"] = SlackTokenEnv,
                        ["Slack:Connections:0:SigningSecretEnv"] = SlackSecretEnv,
                        ["Slack:Connections:0:Transport"] = "Push",
                        ["Slack:Connections:0:CapabilitiesVerified"] = "true",
                        ["Slack:Connections:0:CapabilityEvidence"] = "test-only-fake-not-live",
                        ["Slack:Connections:0:ChannelIds:0"] = "C0ROOM",
                    }
                    : []
            );

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(s =>
        {
            s.RemoveAll<TimeProvider>();
            s.AddSingleton<TimeProvider>(Clock);
            s.RemoveAll<IRocketChatClient>();
            s.AddSingleton<IRocketChatClient>(Rocket);
            if (_slack)
                s.AddHttpClient(Hrm.Infrastructure.Chat.Slack.SlackChannelAdapter.ClientName)
                    .ConfigurePrimaryHttpMessageHandler(() => SlackApi);
            if (_cliBackend)
            {
                s.RemoveAll<IAiCliRunner>();
                s.AddSingleton<IAiCliRunner>(CliRunner);
                s.RemoveAll<ICliAvailability>();
                s.AddSingleton<ICliAvailability>(CliAvailability);
                s.RemoveAll<Hrm.Application.Abstractions.Sandbox.ISandboxBackend>();
                s.AddSingleton<Hrm.Application.Abstractions.Sandbox.ISandboxBackend>(
                    new Hrm.Tests.Sandbox.FakeBackend(
                        "Docker",
                        capabilities: Hrm.Application
                            .Abstractions
                            .Sandbox
                            .SandboxCapabilities
                            .FilesystemIsolation
                            | Hrm.Application
                                .Abstractions
                                .Sandbox
                                .SandboxCapabilities
                                .EnvironmentIsolation
                    )
                );
            }
            else
            {
                s.RemoveAll<ISupporterResponder>();
                s.AddSingleton<ISupporterResponder>(Responder);
            }
        });
    }

    public IServiceScope Scope(Guid? tenant = null, string subject = Alice)
    {
        var scope = Services.CreateScope();
        scope
            .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
            .SetTenant(
                tenant ?? TenantA,
                subject,
                ["admin", "project:read", "project:write", "work:read", "work:write"]
            );
        return scope;
    }

    public HttpClient Client(string? subject = Alice)
    {
        var c = CreateClient(
            new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }
        );
        if (subject is not null)
            c.DefaultRequestHeaders.Add("X-Api-Key", KeyOf(subject));
        return c;
    }

    public async Task<Guid> BindingAsync(Guid? project = null)
    {
        using var scope = Scope();
        var service = scope.ServiceProvider.GetRequiredService<ChatAdminService>();
        var b = await service.CreateAsync("personal", "room", "c", project, default);
        await service.GrantAsync(
            b.Id,
            "owner",
            Alice,
            true,
            project.HasValue,
            project.HasValue,
            default
        );
        await service.GrantAsync(
            b.Id,
            "friend",
            Bob,
            true,
            project.HasValue,
            project.HasValue,
            default
        );
        await service.ControlAsync(b.Id, false, false, default);
        return b.Id;
    }

    public RocketMessage Message(
        string text = "Hey Haff, giúp mình",
        string id = "m1",
        string actor = "owner",
        string root = "root",
        string room = "room"
    )
    {
        Clock.Advance(TimeSpan.FromSeconds(1));
        var now = Clock.GetUtcNow().UtcDateTime;
        var m = new RocketMessage(id, room, root, actor, text, now, now);
        Rocket.Messages.Add(m);
        return m;
    }

    public async Task<bool> CycleAsync(Guid binding, bool expectSuccess = true)
    {
        Clock.Advance(TimeSpan.FromSeconds(6));
        using var scope = Scope();
        var result = await scope
            .ServiceProvider.GetRequiredService<ChatOrchestrator>()
            .RunAsync(binding, default);
        if (expectSuccess)
        {
            var error = await scope
                .ServiceProvider.GetRequiredService<AppDbContext>()
                .Set<ChatBinding>()
                .AsNoTracking()
                .Where(x => x.Id == binding)
                .Select(x => x.LastError)
                .SingleAsync();
            Assert.True(result, error);
        }
        return result;
    }

    public async Task<List<ChatTurn>> TurnsAsync()
    {
        using var s = Scope();
        return await s
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatTurn>()
            .AsNoTracking()
            .OrderBy(x => x.MessageId)
            .ToListAsync();
    }

    public async Task<List<ChatReply>> RepliesAsync()
    {
        using var s = Scope();
        return await s
            .ServiceProvider.GetRequiredService<AppDbContext>()
            .Set<ChatReply>()
            .AsNoTracking()
            .OrderBy(x => x.Part)
            .ToListAsync();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _temp.Dispose();
    }
}

public sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow.AddHours(-1);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan span) => _now += span;
}

public sealed class FakeResponder : ISupporterResponder
{
    public int Calls { get; private set; }
    public string Text { get; set; } = "Câu trả lời an toàn.";
    public Func<Task>? During { get; set; }
    public Exception? Failure { get; set; }
    public List<SupporterInput> Inputs { get; } = [];

    public async Task<SupporterAnswer> RespondAsync(SupporterInput input, CancellationToken ct)
    {
        Calls++;
        Inputs.Add(input);
        if (During is not null)
            await During();
        if (Failure is not null)
            throw Failure;
        return new(Text, 0.01m, 100, 10, "test-model", new string('a', 64));
    }
}

public sealed class FakeRocket : IRocketChatClient
{
    public Func<DateTime> CurrentUtc { get; set; } = () => DateTime.UtcNow;
    public List<RocketMessage> Messages { get; } = [];
    public List<string> Members { get; } = ["owner", "friend"];
    public Dictionary<string, RocketMessage> Sent { get; } = new();
    public int SendCalls { get; private set; }
    public int Reads { get; private set; }
    public bool TimeoutAfterSend { get; set; }
    public bool TimeoutBeforeSend { get; set; }
    public int? RejectSend { get; set; }
    public Exception? ReadFailure { get; set; }

    public Task VerifyIdentityAsync(RocketConnection c, CancellationToken ct) => Task.CompletedTask;

    public Task<IReadOnlyList<string>> MembersAsync(
        RocketConnection c,
        string room,
        string kind,
        CancellationToken ct
    ) => Task.FromResult<IReadOnlyList<string>>(Members.ToArray());

    public Task<RocketBatch> ReadAsync(
        RocketConnection c,
        string room,
        string kind,
        DateTime since,
        DateTime until,
        CancellationToken ct
    )
    {
        Reads++;
        if (ReadFailure is not null)
            throw ReadFailure;
        return Task.FromResult(
            new RocketBatch(
                Messages
                    .Concat(Sent.Values)
                    .Where(m => m.RoomId == room && m.UpdatedUtc >= since && m.UpdatedUtc <= until)
                    .ToArray()
            )
        );
    }

    public Task<IReadOnlyList<RocketMessage>> ThreadAsync(
        RocketConnection c,
        string room,
        string root,
        DateTime anchor,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<RocketMessage>>(
            Messages.Concat(Sent.Values).Where(m => m.RoomId == room && m.RootId == root).ToArray()
        );

    public Task<RocketMessage?> FindAsync(RocketConnection c, string id, CancellationToken ct) =>
        Task.FromResult(Sent.GetValueOrDefault(id) ?? Messages.FirstOrDefault(m => m.Id == id));

    public Task SendAsync(
        RocketConnection c,
        string room,
        string root,
        string id,
        string text,
        CancellationToken ct
    )
    {
        SendCalls++;
        if (RejectSend is { } status)
            throw new ChatTransportException(
                "rocket.http_" + status,
                status,
                TimeSpan.FromSeconds(10)
            );
        if (TimeoutBeforeSend)
            throw new ChatTransportException("rocket.timeout");
        Sent[id] = new(id, room, root, c.UserId, text, CurrentUtc(), CurrentUtc());
        if (TimeoutAfterSend)
            throw new ChatTransportException("rocket.timeout");
        return Task.CompletedTask;
    }
}
