using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Features.WorkRequests.Lifecycle;
using Hrm.Domain.Tasks;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Routing;
using Hrm.Infrastructure.Validation;
using Hrm.Infrastructure.Workspace;
using Hrm.Tests.Workspace;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Execution;

/// <summary>
/// Plan 002 phase 3/4 end to end: real router (rules + LLM triage with a fake model), real git worktrees,
/// real validator, EF (in-memory) repository and routing log, fake AI CLI chosen per model.
/// </summary>
public class RoutingEscalationTests : IDisposable
{
    private const string Haiku = "claude-haiku-5-5";
    private const string Sonnet = "claude-sonnet-5-5";
    private const string Opus = "claude-opus-5-5";
    private const string Fable = "claude-fable-5-1";

    private readonly TempDir _tmp = new();
    private readonly string _origin;
    private readonly AppDbContext _db;
    private readonly WorkRepository _repo;
    private readonly EfRoutingDecisionLog _log;
    private readonly WorkspaceOptions _wsOptions;
    private readonly GitWorkspaceProvisioner _provisioner;

    public RoutingEscalationTests()
    {
        _origin = _tmp.Sub("origin");
        GitTestHelper.CreateRepo(_origin);
        _wsOptions = new WorkspaceOptions { RootPath = _tmp.Sub("ws"), AllowFileRepos = true };
        _provisioner = new GitWorkspaceProvisioner(Options.Create(_wsOptions));
        _db = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        _repo = new WorkRepository(_db);
        _log = new EfRoutingDecisionLog(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _tmp.Dispose();
    }

    // ---- fakes ----
    private sealed class FakeTriageModel : ITriageModel
    {
        private readonly Func<string> _reply;

        public FakeTriageModel(Func<string> reply) => _reply = reply;

        public Task<string> CompleteAsync(string prompt, CancellationToken ct) =>
            Task.FromResult(_reply());
    }

    private sealed class RecordingRunner : IAiCliRunner
    {
        private readonly Func<AiCliRequest, AiCliResult> _behavior;

        public RecordingRunner(Func<AiCliRequest, AiCliResult> behavior) => _behavior = behavior;

        public List<AiCliRequest> Requests { get; } = new();

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(_behavior(request));
        }
    }

    private sealed class BlockingRunner : IAiCliRunner
    {
        public TaskCompletionSource Started { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("unreachable");
        }
    }

    private sealed class ThrowingLog : IRoutingDecisionLog
    {
        public Task AddAsync(RoutingDecisionLog entry, CancellationToken ct) =>
            throw new InvalidOperationException("table missing");

        public Task UpdateAsync(RoutingDecisionLog entry, CancellationToken ct) =>
            throw new InvalidOperationException("table missing");

        public Task<IReadOnlyList<RoutingDecisionLog>> ListAsync(
            DateTime? sinceUtc,
            int take,
            CancellationToken ct
        ) => throw new InvalidOperationException();
    }

    // ---- helpers ----
    private static string TriageJson(string tier, double confidence = 0.9, int complexity = 3) =>
        $"{{\"complexity\":{complexity},\"tier\":\"{tier}\",\"risk\":\"low\",\"needs_design\":false,\"confidence\":{confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"reasons\":[\"r\"]}}";

    private CliWorkRequestExecutor Executor(
        IAiCliRunner runner,
        Func<string> triageReply,
        IRoutingDecisionLog? log = null
    )
    {
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(
            new LlmComplexityTriage(new FakeTriageModel(triageReply), opts),
            new RuleBasedGuard(opts),
            opts
        );
        return new CliWorkRequestExecutor(
            router,
            _provisioner,
            runner,
            new RunResultValidator(Options.Create(_wsOptions)),
            _repo,
            NullLogger<CliWorkRequestExecutor>.Instance,
            log ?? _log
        );
    }

    private async Task<WorkRequest> NewRequestAsync(
        string title = "Add B",
        string description = "Create class B"
    )
    {
        var w = new WorkRequest(
            Guid.NewGuid(),
            title,
            description,
            GitTestHelper.FileUrl(_origin),
            "main",
            null
        );
        await _repo.AddAsync(w, default);
        return w;
    }

    private async Task<WorkRequestStatus?> RunAsync(WorkRequest w, CliWorkRequestExecutor ex) =>
        await new RunWorkRequestHandler(_repo, new RunCancellationRegistry()).HandleAsync(
            w.Id,
            (req, ct) => ex.ExecuteAsync(req, null, ct),
            CancellationToken.None
        );

    private async Task<List<RoutingDecisionLog>> LogsAsync(Guid workRequestId) =>
        (await _db.RoutingDecisionLogs.Where(x => x.WorkRequestId == workRequestId).ToListAsync())
            .OrderBy(x => x.EscalationIndex)
            .ToList();

    private static string ExtractPackageId(string prompt)
    {
        var line = prompt
            .Split('\n')
            .First(l => l.StartsWith("Package id: ", StringComparison.Ordinal));
        return line["Package id: ".Length..].Trim();
    }

    private static string ResultJson(
        string packageId,
        string status = "completed",
        string blockers = ""
    ) =>
        $$"""
            {
              "schema_version": "1.0",
              "package_id": "{{packageId}}",
              "status": "{{status}}",
              "summary": "implemented the thing",
              "files_changed": [{ "path": "src/b.cs", "change": "added" }],
              "verification": [{ "command": "dotnet build", "exit_code": 0, "passed": true }],
              "acceptance": [{ "criterion": "c", "met": true, "evidence": "e" }],
              "model": { "cli": "claude", "name": "m", "tier": "T2" },
              "blockers": [{{blockers}}],
              "followups": [],
              "usage": { "duration_ms": 1, "input_tokens": 2, "output_tokens": 3 }
            }
            """;

    /// <summary>A good agent: adds src/b.cs, commits, writes the four artifacts. <paramref name="resultOverride"/> corrupts the contract.</summary>
    private static AiCliResult Agent(
        AiCliRequest req,
        string? resultOverride = null,
        string? status = null,
        string blockers = ""
    )
    {
        var dir = req.WorkDir;
        var pkg = ExtractPackageId(req.Prompt);
        var baseCommit = GitTestHelper.Git(dir, "rev-parse", "HEAD").Trim();
        File.WriteAllText(Path.Combine(dir, "src", "b.cs"), "class B {}\n");
        GitTestHelper.Git(dir, "add", "-A");
        GitTestHelper.Git(dir, "commit", "-m", "feat: work");
        var ai = Path.Combine(dir, ".ai-run");
        Directory.CreateDirectory(ai);
        File.WriteAllText(
            Path.Combine(ai, "result.json"),
            resultOverride ?? ResultJson(pkg, status ?? "completed", blockers)
        );
        File.WriteAllText(Path.Combine(ai, "report.md"), "report");
        File.WriteAllText(Path.Combine(ai, "verify.log"), "log");
        File.WriteAllText(
            Path.Combine(ai, "changes.patch"),
            GitTestHelper.Git(dir, "diff", baseCommit, "HEAD")
        );
        return Ok();
    }

    private static AiCliResult Ok() => new(0, "", "", false, TimeSpan.FromMilliseconds(5), false);

    private static AiCliResult BadContract(AiCliRequest req) =>
        Agent(req, resultOverride: "{ not json");

    // ---- escalation ----
    [Fact]
    public async Task ContractFailure_EscalatesOnceToNextTier_ThenSucceeds()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(r => r.Model == Haiku ? BadContract(r) : Agent(r));

        var status = await RunAsync(w, Executor(runner, () => TriageJson("T1")));

        Assert.Equal(WorkRequestStatus.Completed, status);
        Assert.Equal(new[] { Haiku, Sonnet }, runner.Requests.Select(r => r.Model).ToArray());
        var runs = await _repo.GetRunsAsync(w.Id, default);
        Assert.Equal(new[] { "T1", "T2" }, runs.Select(r => r.Tier).ToArray());
        Assert.Equal(
            new[] { AgentRunStatus.Failed, AgentRunStatus.Completed },
            runs.Select(r => r.Status).ToArray()
        );
        Assert.Equal(runs[0].PackageId, runs[1].PackageId);

        // the stronger model is told why the previous attempt failed, inside the data block
        var prompt = runner.Requests[1].Prompt;
        var begin = prompt.IndexOf("BEGIN DATA-", StringComparison.Ordinal);
        var end = prompt.IndexOf("END DATA-", StringComparison.Ordinal);
        var note = prompt.IndexOf("Previous attempt", StringComparison.Ordinal);
        Assert.InRange(note, begin, end);
        Assert.Contains("SCHEMA", prompt[note..end]);
        Assert.DoesNotContain("Previous attempt", runner.Requests[0].Prompt);

        var logs = await LogsAsync(w.Id);
        Assert.Equal(2, logs.Count);
        Assert.Equal(
            (0, "T1", RoutingOutcome.Failed, "ContractViolation"),
            (logs[0].EscalationIndex, logs[0].Tier, logs[0].Outcome, logs[0].FailureKind)
        );
        Assert.Equal(
            (1, "T2", RoutingOutcome.Succeeded, (string?)null),
            (logs[1].EscalationIndex, logs[1].Tier, logs[1].Outcome, logs[1].FailureKind)
        );
        Assert.Equal(runs[0].Id, logs[0].AgentRunId);
        Assert.Equal(runs[1].Id, logs[1].AgentRunId);
    }

    [Fact]
    public async Task Timeout_Escalates()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(r =>
            r.Model == Haiku
                ? new AiCliResult(-1, "", "", true, TimeSpan.FromMinutes(5), false)
                : Agent(r)
        );

        Assert.Equal(
            WorkRequestStatus.Completed,
            await RunAsync(w, Executor(runner, () => TriageJson("T1")))
        );
        Assert.Equal(TimeSpan.FromMinutes(5), runner.Requests[0].Timeout);
        Assert.Equal(TimeSpan.FromMinutes(15), runner.Requests[1].Timeout);
        Assert.Equal("Timeout", (await LogsAsync(w.Id))[0].FailureKind);
    }

    [Fact]
    public async Task ReportedFailed_Escalates()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(r =>
            r.Model == Haiku ? Agent(r, status: "failed") : Agent(r)
        );
        // status=failed with passing verification is accepted by the schema, so the executor sees a reported failure
        Assert.Equal(
            WorkRequestStatus.Completed,
            await RunAsync(w, Executor(runner, () => TriageJson("T1")))
        );
        Assert.Equal(2, runner.Requests.Count);
    }

    [Fact]
    public async Task RetryIsExactlyOne_ThenFailsForHuman()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(BadContract);

        var status = await RunAsync(w, Executor(runner, () => TriageJson("T1")));

        Assert.Equal(WorkRequestStatus.Failed, status);
        Assert.Equal(new[] { Haiku, Sonnet }, runner.Requests.Select(r => r.Model).ToArray()); // never a third run
        var summary = (await _repo.GetAsync(w.Id, default))!.Summary!;
        Assert.Contains("escalated once to T2", summary);
        Assert.Contains("human", summary);
        Assert.Equal(2, (await _repo.GetRunsAsync(w.Id, default)).Count);
        Assert.All(await LogsAsync(w.Id), l => Assert.Equal(RoutingOutcome.Failed, l.Outcome));
    }

    [Fact]
    public async Task T3_FailsToT4_ThenStops()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(BadContract);

        Assert.Equal(
            WorkRequestStatus.Failed,
            await RunAsync(w, Executor(runner, () => TriageJson("T3", complexity: 4)))
        );
        Assert.Equal(new[] { Opus, Fable }, runner.Requests.Select(r => r.Model).ToArray());
        Assert.Equal(TimeSpan.FromMinutes(45), runner.Requests[1].Timeout);
    }

    [Fact]
    public async Task AtHighestTier_NoEscalation_FailsForHuman()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(BadContract);

        var status = await RunAsync(w, Executor(runner, () => TriageJson("T4", complexity: 5)));

        Assert.Equal(WorkRequestStatus.Failed, status);
        Assert.Single(runner.Requests);
        Assert.Equal(Fable, runner.Requests[0].Model);
        var summary = (await _repo.GetAsync(w.Id, default))!.Summary!;
        Assert.Contains("highest tier T4", summary);
        Assert.Contains("human", summary);
    }

    [Fact]
    public async Task NonModelFailures_DoNotEscalate()
    {
        var exit = await NewRequestAsync();
        var exitRunner = new RecordingRunner(_ => new AiCliResult(
            1,
            "",
            "boom",
            false,
            TimeSpan.Zero,
            false
        ));
        Assert.Equal(
            WorkRequestStatus.Failed,
            await RunAsync(exit, Executor(exitRunner, () => TriageJson("T1")))
        );
        Assert.Single(exitRunner.Requests);

        var blocked = await NewRequestAsync();
        var blockedRunner = new RecordingRunner(r =>
            Agent(r, status: "blocked", blockers: "\"need credentials\"")
        );
        Assert.Equal(
            WorkRequestStatus.Failed,
            await RunAsync(blocked, Executor(blockedRunner, () => TriageJson("T1")))
        );
        Assert.Single(blockedRunner.Requests);
        Assert.Equal("ReportedBlocked", (await LogsAsync(blocked.Id)).Single().FailureKind);
    }

    // ---- routing guarantees ----
    [Theory]
    [InlineData("Fix auth bug in login", "T1")]
    [InlineData("Add a payment provider", "T2")]
    [InlineData("Rotate the secret used by the worker", "T4")]
    public async Task SensitiveWork_NeverRunsBelowT3(string title, string triageTier)
    {
        var w = await NewRequestAsync(title);
        var runner = new RecordingRunner(r => Agent(r));

        await RunAsync(w, Executor(runner, () => TriageJson(triageTier, 0.95)));

        var tier = Enum.Parse<ModelTier>((await _repo.GetRunsAsync(w.Id, default)).First().Tier);
        Assert.True(tier >= ModelTier.T3, $"ran at {tier}");
        Assert.True(Enum.Parse<ModelTier>((await LogsAsync(w.Id)).First().Tier) >= ModelTier.T3);
    }

    [Fact]
    public async Task SensitiveWork_NeverRunsBelowT3_WhenTriageFails()
    {
        var w = await NewRequestAsync("Update the payment webhook", "d");
        var runner = new RecordingRunner(r => Agent(r));

        await RunAsync(w, Executor(runner, () => "garbage"));

        Assert.Equal(Opus, runner.Requests[0].Model);
    }

    [Fact]
    public async Task EveryRun_HasRoutingDecisionWithSource()
    {
        var replies = new Queue<string>(new[] { TriageJson("T2"), "not json" });
        var ok = await NewRequestAsync();
        var fallback = await NewRequestAsync("Another task");
        var runner = new RecordingRunner(r => Agent(r));
        var ex = Executor(runner, () => replies.Dequeue());

        await RunAsync(ok, ex);
        await RunAsync(fallback, ex);

        foreach (var id in new[] { ok.Id, fallback.Id })
        {
            foreach (var run in await _repo.GetRunsAsync(id, default))
            {
                Assert.Contains(run.RoutingSource, new[] { "Rule", "Triage", "Fallback" });
                var log = Assert.Single(
                    await _db.RoutingDecisionLogs.Where(l => l.AgentRunId == run.Id).ToListAsync()
                );
                Assert.Equal(run.RoutingSource, log.Source);
                Assert.Equal(run.Tier, log.Tier);
                Assert.Equal(run.Model, log.Model);
                Assert.Equal(RoutingOutcome.Succeeded, log.Outcome);
                Assert.NotNull(log.CompletedUtc);
            }
        }

        var fb = Assert.Single(await LogsAsync(fallback.Id));
        Assert.Equal("Fallback", fb.Source);
        Assert.False(fb.TriageParsed);
        var tr = Assert.Single(await LogsAsync(ok.Id));
        Assert.Equal("Triage", tr.Source);
        Assert.True(tr.TriageParsed);
        Assert.Equal(3, tr.TriageComplexity);
        Assert.Equal("T2", tr.TriageTier);
        Assert.Equal(0.9, tr.TriageConfidence);
    }

    [Fact]
    public async Task TriageFailure_NeverBlocksPipeline()
    {
        foreach (
            var bad in new Func<string>[]
            {
                () => "",
                () => "{}",
                () => throw new InvalidOperationException("cli down"),
            }
        )
        {
            var w = await NewRequestAsync();
            var runner = new RecordingRunner(r => Agent(r));

            Assert.Equal(WorkRequestStatus.Completed, await RunAsync(w, Executor(runner, bad)));
            Assert.Equal(Sonnet, runner.Requests.Single().Model); // safe default T2
            Assert.Equal(
                "Fallback",
                (await _repo.GetRunsAsync(w.Id, default)).Single().RoutingSource
            );
        }
    }

    [Fact]
    public async Task RoutingLogFailure_NeverBlocksPipeline()
    {
        var w = await NewRequestAsync();
        var runner = new RecordingRunner(r => Agent(r));

        Assert.Equal(
            WorkRequestStatus.Completed,
            await RunAsync(w, Executor(runner, () => TriageJson("T2"), new ThrowingLog()))
        );
        Assert.Equal(
            AgentRunStatus.Completed,
            Assert.Single(await _repo.GetRunsAsync(w.Id, default)).Status
        );
    }

    [Fact]
    public async Task Cancellation_RecordsCancelledOutcome_AndDoesNotEscalate()
    {
        var w = await NewRequestAsync();
        var registry = new RunCancellationRegistry();
        var handler = new RunWorkRequestHandler(_repo, registry);
        var runner = new BlockingRunner();
        var ex = Executor(runner, () => TriageJson("T1"));

        var task = handler.HandleAsync(
            w.Id,
            (req, ct) => ex.ExecuteAsync(req, null, ct),
            CancellationToken.None
        );
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(registry.Cancel(w.Id));

        Assert.Equal(WorkRequestStatus.Cancelled, await task);
        var log = Assert.Single(await LogsAsync(w.Id));
        Assert.Equal(RoutingOutcome.Cancelled, log.Outcome);
        Assert.Single(await _repo.GetRunsAsync(w.Id, default));
    }

    [Fact]
    public async Task RoutingInput_DoesNotLeakWildcardScopeToTriage()
    {
        string? seen = null;
        var model = new CapturingModel(p => seen = p, TriageJson("T2"));
        var opts = Options.Create(new RoutingOptions());
        var router = new ModelRouter(
            new LlmComplexityTriage(model, opts),
            new RuleBasedGuard(opts),
            opts
        );
        var ex = new CliWorkRequestExecutor(
            router,
            _provisioner,
            new RecordingRunner(r => Agent(r)),
            new RunResultValidator(Options.Create(_wsOptions)),
            _repo,
            NullLogger<CliWorkRequestExecutor>.Instance,
            _log
        );

        await RunAsync(await NewRequestAsync(), ex);

        Assert.NotNull(seen);
        Assert.DoesNotContain("- **", seen);
    }

    private sealed class CapturingModel : ITriageModel
    {
        private readonly Action<string> _capture;
        private readonly string _reply;

        public CapturingModel(Action<string> capture, string reply)
        {
            _capture = capture;
            _reply = reply;
        }

        public Task<string> CompleteAsync(string prompt, CancellationToken ct)
        {
            _capture(prompt);
            return Task.FromResult(_reply);
        }
    }
}
