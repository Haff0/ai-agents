using System.Net;
using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Cli;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Tests.Workspace;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Cli;

/// <summary>
/// aitask -> API -> (worker simulation: same handlers the Worker runs) -> aitask, with a fake AI CLI and real git worktrees.
/// </summary>
public sealed class AitaskE2ETests : IClassFixture<AitaskE2ETests.Factory>, IDisposable
{
    private const string Key = "e2e-key";
    private static readonly TempDir Tmp = new();
    private static readonly string Origin = CreateOrigin();

    private static string CreateOrigin()
    {
        var path = Tmp.Sub("origin");
        GitTestHelper.CreateRepo(path);
        return path;
    }

    public sealed class Factory : WebApplicationFactory<AI_Tool_Management.Program>
    {
        protected override void ConfigureWebHost(
            Microsoft.AspNetCore.Hosting.IWebHostBuilder builder
        )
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
                foreach (
                    var d in s.Where(x =>
                            x.ServiceType == typeof(IAiCliRunner)
                            || x.ServiceType == typeof(IModelRouter)
                        )
                        .ToList()
                )
                    s.Remove(d);
                s.AddSingleton<IAiCliRunner, FakeAgentRunner>();
                s.AddSingleton<IModelRouter, FakeRouter>();
                // This fixture uses a synthetic repo without a .NET project. Independent sandbox validation
                // has its own repair tests; retain real CLI/HTTP/Git lifecycle and the repair orchestration here.
                s.AddSingleton<
                    Hrm.Application.Abstractions.Repair.IRepairValidator,
                    FakeIndependentValidation
                >();
            });
            builder.ConfigureAppConfiguration(
                (_, cfg) =>
                    cfg.AddInMemoryCollection(
                        new Dictionary<string, string?>
                        {
                            ["Auth:ApiKeys:0:Name"] = "e2e",
                            ["Auth:ApiKeys:0:KeyHash"] = Convert
                                .ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Key)))
                                .ToLowerInvariant(),
                            ["Auth:ApiKeys:0:Scopes:0"] = "work:read",
                            ["Auth:ApiKeys:0:Scopes:1"] = "work:write",
                            // Approval behavior is covered separately; these tests exercise the uninterrupted CLI lifecycle.
                            ["Approval:Enabled"] = "false",
                            ["Workspace:RootPath"] = Tmp.Sub("ws"),
                            ["Workspace:AllowFileRepos"] = "true",
                            // `--wait --poll 0.2` phát sinh số request phụ thuộc tốc độ máy; hạn mức mặc định 30/phút làm test chập chờn
                            // (429 → exit 1) khi cả bộ test chạy song song. Rate limit đã có test riêng ở HardeningTests.
                            ["RateLimit:PermitPerMinute"] = "100000",
                        }
                    )
            );
        }
    }

    private sealed class FakeRouter : IModelRouter
    {
        public Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult(
                new RoutingDecision(
                    ModelTier.T2,
                    RoutingSource.Rule,
                    "fake-model",
                    "fake",
                    Array.Empty<string>(),
                    null,
                    5
                )
            );

        public RoutingDecision? Escalate(RoutingDecision current) => null;
    }

    private sealed class FakeIndependentValidation
        : Hrm.Application.Abstractions.Repair.IRepairValidator
    {
        public Task<Hrm.Application.Abstractions.Repair.RepairVerification> VerifyAsync(
            string path,
            TimeSpan timeout,
            bool? network,
            CancellationToken ct
        ) =>
            Task.FromResult(
                new Hrm.Application.Abstractions.Repair.RepairVerification(
                    true,
                    "Synthetic fixture validation",
                    1
                )
            );
    }

    private sealed class FakeAgentRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            var dir = request.WorkDir;
            var pkg = request
                .Prompt.Split('\n')
                .First(l => l.StartsWith("Package id: ", StringComparison.Ordinal))[
                    "Package id: ".Length..
                ]
                .Trim();
            var baseCommit = GitTestHelper.Git(dir, "rev-parse", "HEAD").Trim();
            var fail = request.Prompt.Contains("MAKE-IT-FAIL", StringComparison.Ordinal);
            if (!fail)
            {
                File.WriteAllText(Path.Combine(dir, "src", "b.cs"), "class B {}\n");
                GitTestHelper.Git(dir, "add", "-A");
                GitTestHelper.Git(dir, "commit", "-m", "feat: b");
            }
            var ai = Path.Combine(dir, ".ai-run");
            Directory.CreateDirectory(ai);
            File.WriteAllText(
                Path.Combine(ai, "result.json"),
                fail
                    ? "not json"
                    : $$$"""
                    {"schema_version":"1.0","package_id":"{{{pkg}}}","status":"completed","summary":"added class B",
                     "files_changed":[{"path":"src/b.cs","change":"added"}],
                     "verification":[{"command":"dotnet build","exit_code":0,"passed":true}],
                     "acceptance":[{"criterion":"c","met":true,"evidence":"e"}],
                     "model":{"cli":"fake","name":"fake-model","tier":"T2"},"blockers":[],"followups":[],
                     "usage":{"duration_ms":1,"input_tokens":1,"output_tokens":1}}
                    """
            );
            File.WriteAllText(Path.Combine(ai, "report.md"), "r");
            File.WriteAllText(Path.Combine(ai, "verify.log"), "l");
            File.WriteAllText(
                Path.Combine(ai, "changes.patch"),
                GitTestHelper.Git(dir, "diff", baseCommit, "HEAD")
            );
            return Task.FromResult(
                new AiCliResult(0, "", "", false, TimeSpan.FromMilliseconds(1), false)
            );
        }
    }

    private readonly Factory _factory;

    public AitaskE2ETests(Factory factory) => _factory = factory;

    public void Dispose() { }

    private async Task<(int Code, string Out, string Err)> AitaskAsync(params string[] args)
    {
        var client = _factory.CreateClient();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var app = new AitaskApp(
            client,
            stdout,
            stderr,
            () => "prompt from stdin",
            name =>
                name switch
                {
                    "AITASK_URL" => "http://localhost/",
                    "AITASK_API_KEY" => Key,
                    _ => null,
                }
        );
        var code = await app.RunAsync(args, CancellationToken.None);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>What Hrm.Worker does for each WorkRequestCreatedEvent (handlers resolved from DI).</summary>
    private async Task ProcessQueuedAsync()
    {
        using var scope = _factory.Services.CreateScope();
        // Worker thật dựng context từ TenantId trong message; ở đây liệt kê ở chế độ hệ thống rồi chạy từng request đúng tenant của nó.
        scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().SetSystem();
        var repo = scope.ServiceProvider.GetRequiredService<IWorkRepository>();
        var (items, _) = await repo.ListAsync(WorkRequestStatus.Queued, 0, 50, default);
        foreach (var w in items)
        {
            using var inner = _factory.Services.CreateScope();
            inner
                .ServiceProvider.GetRequiredService<ITenantContextAccessor>()
                .UseMessageTenant(w.TenantId);
            var runner = inner.ServiceProvider.GetRequiredService<RunWorkRequestHandler>();
            var executor = inner.ServiceProvider.GetRequiredService<CliWorkRequestExecutor>();
            await runner.HandleAsync(
                w.Id,
                (req, ct) => executor.ExecuteAsync(req, null, ct),
                CancellationToken.None
            );
        }
    }

    [Fact]
    public async Task Submit_Status_Result_FullLifecycle()
    {
        var submit = await AitaskAsync(
            "submit",
            "Add class B",
            "--repo",
            GitTestHelper.FileUrl(Origin),
            "--branch",
            "main"
        );
        Assert.Equal(0, submit.Code);
        var id = submit.Out.Trim();
        Assert.True(Guid.TryParse(id, out _), submit.Out + submit.Err);

        var queued = await AitaskAsync("status", id);
        Assert.Equal(0, queued.Code);
        Assert.Contains("status: Queued", queued.Out);

        await ProcessQueuedAsync();

        var done = await AitaskAsync("status", id);
        Assert.Contains("status: Completed", done.Out);
        Assert.Contains("added class B", done.Out);

        var result = await AitaskAsync("result", id);
        Assert.Equal(ExitCodes.Ok, result.Code);
        Assert.Contains("status: Completed", result.Out);
        Assert.Contains("fake/fake-model", result.Out);
        Assert.Contains("src/b.cs", result.Out);
        Assert.Contains("pass  dotnet build", result.Out);

        var raw = await AitaskAsync("result", id, "--json");
        Assert.Contains("\"status\":\"Completed\"", raw.Out);
        Assert.Contains("\"repoUrl\"", raw.Out);
    }

    [Fact]
    public async Task Result_Out_SavesResultJsonOfTheRun()
    {
        var id = (
            await AitaskAsync("submit", "Add class B", "--repo", GitTestHelper.FileUrl(Origin))
        ).Out.Trim();
        await ProcessQueuedAsync();
        var file = Path.Combine(Tmp.Sub("out"), "result.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);

        var r = await AitaskAsync("result", id, "--out", file);

        Assert.Equal(ExitCodes.Ok, r.Code);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
        Assert.Equal("added class B", doc.RootElement.GetProperty("summary").GetString());
        Assert.Equal(
            $"WR-{Guid.Parse(id):N}",
            doc.RootElement.GetProperty("package_id").GetString()
        );
    }

    [Fact]
    public async Task List_ShowsRequests_FiltersByStatus_AndEmitsJson()
    {
        var id = (
            await AitaskAsync(
                "submit",
                "Listed request title",
                "--repo",
                GitTestHelper.FileUrl(Origin)
            )
        ).Out.Trim();

        var all = await AitaskAsync("list", "--take", "100");
        Assert.Equal(0, all.Code);
        Assert.Contains("ID", all.Out);
        Assert.Contains(id, all.Out);
        Assert.Contains("Listed request title", all.Out);

        var queued = await AitaskAsync("list", "--status", "Queued", "--json");
        using var doc = System.Text.Json.JsonDocument.Parse(queued.Out);
        Assert.Contains(
            doc.RootElement.GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetString() == id
        );
        Assert.All(
            doc.RootElement.GetProperty("items").EnumerateArray(),
            i => Assert.Equal("Queued", i.GetProperty("status").GetString())
        );

        await ProcessQueuedAsync(); // dọn hàng đợi để không ảnh hưởng test khác
    }

    [Fact]
    public async Task Cancel_QueuedRequest_BecomesCancelled_ThenRetryRequeuesIt()
    {
        var id = (
            await AitaskAsync("submit", "Add class B", "--repo", GitTestHelper.FileUrl(Origin))
        ).Out.Trim();

        var cancel = await AitaskAsync("cancel", id);
        Assert.Equal(ExitCodes.Ok, cancel.Code);
        Assert.Contains($"cancelling {id}", cancel.Out);

        var status = await AitaskAsync("status", id);
        Assert.Contains("status: Cancelled", status.Out);
        Assert.Equal(ExitCodes.Cancelled, (await AitaskAsync("result", id)).Code);

        // retry (append): chạy lại ngay trên request cũ.
        var again = await AitaskAsync("retry", id);
        Assert.Equal(ExitCodes.Ok, again.Code);
        Assert.Equal(id, again.Out.Trim()); // append: cùng request, chạy lại

        Assert.Contains("status: Queued", (await AitaskAsync("status", id)).Out);
        await ProcessQueuedAsync();
        Assert.Contains("status: Completed", (await AitaskAsync("status", id)).Out);
    }

    [Fact]
    public async Task Cancel_CompletedRequest_ReportsConflict()
    {
        var id = (
            await AitaskAsync("submit", "Add class B", "--repo", GitTestHelper.FileUrl(Origin))
        ).Out.Trim();
        await ProcessQueuedAsync();

        var cancel = await AitaskAsync("cancel", id);

        Assert.Equal(ExitCodes.Error, cancel.Code);
        Assert.Contains("conflict", cancel.Err);
        Assert.Contains("Completed", cancel.Err);
    }

    [Fact]
    public async Task Retry_NewMode_CreatesAnotherRequest_AndRejectsNonTerminalSource()
    {
        var failing = (
            await AitaskAsync(
                "submit",
                "MAKE-IT-FAIL please",
                "--repo",
                GitTestHelper.FileUrl(Origin)
            )
        ).Out.Trim();
        await ProcessQueuedAsync();
        Assert.Equal(ExitCodes.Failed, (await AitaskAsync("result", failing)).Code);

        var retry = await AitaskAsync("retry", failing, "--mode", "new");
        Assert.Equal(ExitCodes.Ok, retry.Code);
        var newId = retry.Out.Trim();
        Assert.True(Guid.TryParse(newId, out _), retry.Out + retry.Err);
        Assert.NotEqual(failing, newId);
        Assert.Contains("status: Queued", (await AitaskAsync("status", newId)).Out);

        var rejected = await AitaskAsync("retry", newId); // Queued: không retry được
        Assert.Equal(ExitCodes.Error, rejected.Code);
        Assert.Contains("conflict", rejected.Err);

        await ProcessQueuedAsync();
    }

    [Fact]
    public async Task Watch_FollowsRequestToCompletion_ThroughRealSse()
    {
        var id = (
            await AitaskAsync("submit", "Add class B", "--repo", GitTestHelper.FileUrl(Origin))
        ).Out.Trim();

        var watch = AitaskAsync("watch", id);
        await Task.Delay(300); // để watch nhận được trạng thái Queued trước khi worker chạy
        await ProcessQueuedAsync();
        var r = await watch;

        Assert.Equal(ExitCodes.Ok, r.Code);
        Assert.Contains("status: Queued", r.Out);
        Assert.Contains("status: Completed", r.Out);
        Assert.Contains("summary: added class B", r.Out);
    }

    [Fact]
    public async Task Watch_FailedRequest_ExitsWithFailedCode()
    {
        var id = (
            await AitaskAsync(
                "submit",
                "MAKE-IT-FAIL please",
                "--repo",
                GitTestHelper.FileUrl(Origin)
            )
        ).Out.Trim();
        await ProcessQueuedAsync();

        var r = await AitaskAsync("watch", id, "--json");

        Assert.Equal(ExitCodes.Failed, r.Code);
        Assert.Contains("\"status\":\"Failed\"", r.Out);
    }

    [Theory]
    [InlineData(false)] // luồng SSE
    [InlineData(true)] // polling
    public async Task SubmitWait_ReturnsWhenWorkerFinishes(bool poll)
    {
        using var stop = new CancellationTokenSource();
        var worker = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await ProcessQueuedAsync();
                await Task.Delay(200);
            }
        });

        var args = new List<string>
        {
            "submit",
            "Add class B",
            "--repo",
            GitTestHelper.FileUrl(Origin),
            "--wait",
            "--timeout",
            "120",
        };
        if (poll)
            args.AddRange(new[] { "--poll", "0.2" });
        var r = await AitaskAsync(args.ToArray());
        stop.Cancel();
        await worker;

        Assert.Equal(0, r.Code);
        Assert.Contains("status: Completed", r.Out);
        Assert.Contains("submitted ", r.Err);
    }

    [Fact]
    public async Task FailedRequest_ExitsWithFailedCode_AndReason()
    {
        var submit = await AitaskAsync(
            "submit",
            "MAKE-IT-FAIL please",
            "--repo",
            GitTestHelper.FileUrl(Origin)
        );
        var id = submit.Out.Trim();
        await ProcessQueuedAsync();

        var result = await AitaskAsync("result", id);
        Assert.Equal(ExitCodes.Failed, result.Code);
        Assert.Contains("status: Failed", result.Out);
        Assert.Contains("SCHEMA", result.Out);
    }

    [Fact]
    public async Task BadAuthAndUsage_ExitCodes()
    {
        var client = _factory.CreateClient();
        var app = new AitaskApp(
            client,
            new StringWriter(),
            new StringWriter(),
            () => null,
            name =>
                name switch
                {
                    "AITASK_URL" => "http://localhost/",
                    "AITASK_API_KEY" => "wrong",
                    _ => null,
                }
        );
        Assert.Equal(
            ExitCodes.Network,
            await app.RunAsync(new[] { "status", Guid.NewGuid().ToString() }, default)
        );

        Assert.Equal(ExitCodes.Usage, (await AitaskAsync("status", "not-a-guid")).Code);
        Assert.Equal(ExitCodes.Usage, (await AitaskAsync("bogus")).Code);
        Assert.Equal(
            ExitCodes.Error,
            (await AitaskAsync("status", Guid.NewGuid().ToString())).Code
        );
        Assert.Equal(ExitCodes.Usage, (await AitaskAsync("submit", "x", "--mode", "weird")).Code);
    }

    [Fact]
    public async Task Submit_ReadsPromptFromStdin_AndNeverPrintsKey()
    {
        var r = await AitaskAsync("submit", "-", "--repo", GitTestHelper.FileUrl(Origin), "--json");
        Assert.Equal(0, r.Code);
        Assert.DoesNotContain(Key, r.Out + r.Err);
        Assert.Contains("\"id\"", r.Out);
    }
}
