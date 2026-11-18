using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Application.Features.Projects;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Tasks;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Hrm.Infrastructure.Repositories;
using Hrm.Infrastructure.Routing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using AppWorkspace = Hrm.Application.Abstractions.Workspace.Workspace;

namespace Hrm.Tests.Tenancy;

/// <summary>Plan 015 phase 4: hai project cấu hình khác nhau → router/executor hành xử khác nhau đúng như cấu hình.</summary>
public class ProjectPolicyRoutingTests
{
    private sealed class FixedTriage : IComplexityTriage
    {
        private readonly ModelTier _tier;

        public FixedTriage(ModelTier tier) => _tier = tier;

        public Task<TriageResult?> TriageAsync(RoutingInput input, CancellationToken ct) =>
            Task.FromResult<TriageResult?>(
                new TriageResult(3, _tier, "low", false, 0.95, new[] { "fixed" })
            );
    }

    private static ModelRouter Router(ModelTier triageTier, Action<RoutingOptions>? cfg = null)
    {
        var o = new RoutingOptions();
        o.Tiers[ModelTier.T0] = new TierOptions
        {
            Cli = "claude",
            Model = "m-haiku",
            TimeoutMinutes = 5,
        };
        o.Tiers[ModelTier.T1] = new TierOptions
        {
            Cli = "claude",
            Model = "m-haiku",
            TimeoutMinutes = 5,
        };
        o.Tiers[ModelTier.T2] = new TierOptions
        {
            Cli = "claude",
            Model = "m-sonnet",
            TimeoutMinutes = 15,
        };
        o.Tiers[ModelTier.T3] = new TierOptions
        {
            Cli = "codex",
            Model = "m-gpt",
            TimeoutMinutes = 30,
        };
        o.Tiers[ModelTier.T4] = new TierOptions
        {
            Cli = "claude",
            Model = "m-opus",
            TimeoutMinutes = 45,
        };
        cfg?.Invoke(o);
        var opts = Options.Create(o);
        return new ModelRouter(new FixedTriage(triageTier), new RuleBasedGuard(opts), opts);
    }

    private static RoutingInput Input(ProjectRoutingPolicy? policy) =>
        new("Add endpoint", "Simple change", new[] { "src/Hrm.Api/A.cs" }, Policy: policy);

    [Fact]
    public async Task NoPolicy_BehavesAsBefore()
    {
        var d = await Router(ModelTier.T3).RouteAsync(Input(null), default);
        Assert.Equal(ModelTier.T3, d.Tier);
        Assert.Equal("m-gpt", d.Model);
        Assert.Null(d.Policy);
    }

    [Fact]
    public async Task TwoProjects_SameRequest_DifferentBehavior()
    {
        var router = Router(ModelTier.T3);
        var svc = new ProjectSettingsService(Options.Create(new TenancyOptions()));

        var cheap = svc.Resolve(
            new ProjectSettings { Routing = new RoutingSettings { MaxTier = ModelTier.T2 } }
        );
        var claudeOnly = svc.Resolve(
            new ProjectSettings
            {
                Routing = new RoutingSettings { AllowedClis = new() { "claude" } },
            }
        );
        var unrestricted = svc.Resolve(null);

        var a = await router.RouteAsync(Input(cheap.ToRoutingPolicy()), default);
        var b = await router.RouteAsync(Input(claudeOnly.ToRoutingPolicy()), default);
        var c = await router.RouteAsync(Input(unrestricted.ToRoutingPolicy()), default);

        Assert.Equal((ModelTier.T2, "m-sonnet"), (a.Tier, a.Model)); // bị hạ trần tier
        Assert.Equal((ModelTier.T4, "m-opus"), (b.Tier, b.Model)); // T3 là codex → bị loại, chọn T4 (gần nhất, cao hơn)
        Assert.Equal((ModelTier.T3, "m-gpt"), (c.Tier, c.Model)); // không ràng buộc
        Assert.Contains(a.Reasons, r => r.Contains("project policy"));
        Assert.Contains(b.Reasons, r => r.Contains("project policy"));
        Assert.Equal(RoutingSource.Rule, a.Source);
    }

    [Fact]
    public async Task AllowedModels_PicksNearestAllowedTier()
    {
        var router = Router(ModelTier.T3);
        var policy = new ProjectRoutingPolicy(null, new[] { "m-haiku" }, null);
        var d = await router.RouteAsync(Input(policy), default);
        Assert.Equal("m-haiku", d.Model);
        Assert.Equal(ModelTier.T1, d.Tier); // gần nhất xuống từ T3 là T1 (T2 là sonnet, không được phép)
    }

    [Fact]
    public async Task PolicyThatAllowsNothing_Throws()
    {
        var router = Router(ModelTier.T2);
        var policy = new ProjectRoutingPolicy(new[] { "gemini" }, null, null);
        await Assert.ThrowsAsync<RoutingPolicyException>(() =>
            router.RouteAsync(Input(policy), default)
        );

        // MaxTier thấp hơn mọi model được phép.
        var low = new ProjectRoutingPolicy(null, new[] { "m-opus" }, ModelTier.T2);
        await Assert.ThrowsAsync<RoutingPolicyException>(() =>
            router.RouteAsync(Input(low), default)
        );
    }

    [Fact]
    public async Task Escalate_RespectsProjectPolicy()
    {
        var router = Router(ModelTier.T1);
        var capped = await router.RouteAsync(
            Input(new ProjectRoutingPolicy(null, null, ModelTier.T2)),
            default
        );
        Assert.Equal(ModelTier.T1, capped.Tier);

        var up = router.Escalate(capped);
        Assert.Equal(ModelTier.T2, up!.Tier);
        Assert.Same(capped.Policy, up.Policy);
        Assert.Null(router.Escalate(up)); // T3 vượt MaxTier của project

        // Có danh sách model: bỏ qua tier không được phép khi leo thang.
        var claudeOnly = await router.RouteAsync(
            Input(new ProjectRoutingPolicy(new[] { "claude" }, null, null)),
            default
        );
        var step = router.Escalate(claudeOnly);
        Assert.Equal(ModelTier.T2, step!.Tier);
        var skipCodex = router.Escalate(step);
        Assert.Equal(ModelTier.T4, skipCodex!.Tier);
    }

    // ---- Executor đọc chính sách từ cấu hình project ----
    private sealed class CapturingRouter : IModelRouter
    {
        public List<ProjectRoutingPolicy?> Policies { get; } = new();

        public Task<RoutingDecision> RouteAsync(RoutingInput input, CancellationToken ct)
        {
            Policies.Add(input.Policy);
            throw new InvalidOperationException("stop after routing");
        }

        public RoutingDecision? Escalate(RoutingDecision current) => null;
    }

    private sealed class ThrowingProvisioner : IWorkspaceProvisioner
    {
        public bool Called { get; private set; }

        public Task<AppWorkspace> ProvisionAsync(
            WorkspaceRequest request,
            CancellationToken cancellationToken
        )
        {
            Called = true;
            throw new InvalidOperationException("should not provision");
        }

        public Task CleanupAsync(AppWorkspace workspace, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class NoRunner : IAiCliRunner
    {
        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct) =>
            throw new InvalidOperationException();
    }

    private sealed class NoValidator : IRunResultValidator
    {
        public Task<ValidationReport> ValidateAsync(
            RunValidationInput input,
            CancellationToken cancellationToken
        ) => throw new InvalidOperationException();
    }

    private static async Task<(
        CliWorkRequestExecutor Executor,
        WorkRepository Repo,
        Guid Tenant,
        ProjectRepository Projects,
        AppDbContext Db
    )> BuildAsync(
        IModelRouter router,
        IWorkspaceProvisioner provisioner,
        Action<SystemLimitsOptions>? limits = null,
        IAiCliRunner? runner = null
    )
    {
        var tenant = Guid.NewGuid();
        var ctx = TenancyPersistenceTests.TenantCtx(tenant, "owner");
        var db = TenancyPersistenceTests.NewDb(Guid.NewGuid().ToString(), ctx);
        var provisioning = new TenantProvisioner(db, new TenantProvisioningCache());
        var projects = new ProjectRepository(db, ctx, provisioning);
        await provisioning.EnsureAsync(tenant, default);

        var o = new TenancyOptions();
        limits?.Invoke(o.Limits);
        var policies = new ProjectPolicyProvider(
            projects,
            new ProjectSettingsService(Options.Create(o))
        );
        var repo = new WorkRepository(db);
        var exec = new CliWorkRequestExecutor(
            router,
            provisioner,
            runner ?? new NoRunner(),
            new NoValidator(),
            repo,
            NullLogger<CliWorkRequestExecutor>.Instance,
            policies: policies
        );
        return (exec, repo, tenant, projects, db);
    }

    private static async Task<WorkRequest> RequestForAsync(
        WorkRepository repo,
        Guid tenant,
        Guid project
    )
    {
        var w = new WorkRequest(
            Guid.NewGuid(),
            tenant,
            project,
            "t",
            "d",
            "https://example.com/r.git",
            "main",
            null
        );
        await repo.AddAsync(w, default);
        return w;
    }

    [Fact]
    public async Task Executor_PassesEachProjectsOwnPolicyToTheRouter()
    {
        var router = new CapturingRouter();
        var (exec, repo, tenant, projects, _) = await BuildAsync(router, new ThrowingProvisioner());

        var strict = Project.Create(
            Guid.NewGuid(),
            tenant,
            "strict",
            settingsJson: ProjectSettingsCodec.Serialize(
                new ProjectSettings
                {
                    Routing = new RoutingSettings
                    {
                        AllowedClis = new() { "claude" },
                        MaxTier = ModelTier.T1,
                    },
                }
            )
        );
        var open = Project.Create(Guid.NewGuid(), tenant, "open");
        await projects.AddAsync(strict, null, default);
        await projects.AddAsync(open, null, default);

        foreach (var p in new[] { strict, open })
        {
            var w = await RequestForAsync(repo, tenant, p.Id);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                exec.ExecuteAsync(w, null, default)
            );
        }

        Assert.Equal(2, router.Policies.Count);
        Assert.Equal(ModelTier.T1, router.Policies[0]!.MaxTier);
        Assert.Equal(new[] { "claude" }, router.Policies[0]!.AllowedClis);
        Assert.Equal(ModelTier.T4, router.Policies[1]!.MaxTier); // kế thừa trần hệ thống
        Assert.Null(router.Policies[1]!.AllowedClis);
    }

    [Fact]
    public async Task Executor_FailsRequestWhenProjectPolicyBlocksEveryModel()
    {
        var provisioner = new ThrowingProvisioner();
        var (exec, repo, tenant, projects, _) = await BuildAsync(Router(ModelTier.T2), provisioner);

        var p = Project.Create(
            Guid.NewGuid(),
            tenant,
            "gemini-only",
            settingsJson: ProjectSettingsCodec.Serialize(
                new ProjectSettings
                {
                    Routing = new RoutingSettings { AllowedClis = new() { "gemini" } },
                }
            )
        );
        await projects.AddAsync(p, null, default);
        var w = await RequestForAsync(repo, tenant, p.Id);

        var ex = await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
            exec.ExecuteAsync(w, null, default)
        );
        Assert.Contains("Project policy blocked the run", ex.Message);
        Assert.False(provisioner.Called);
        Assert.Empty(await repo.GetRunsAsync(w.Id, default));
    }

    [Fact]
    public async Task Executor_FailsClosedWhenProjectSettingsAreCorrupt_OrProjectMissing()
    {
        var provisioner = new ThrowingProvisioner();
        var (exec, repo, tenant, projects, _) = await BuildAsync(
            new CapturingRouter(),
            provisioner
        );

        var broken = Project.Create(Guid.NewGuid(), tenant, "broken", settingsJson: "{ not json");
        await projects.AddAsync(broken, null, default);

        var w1 = await RequestForAsync(repo, tenant, broken.Id);
        var ex1 = await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
            exec.ExecuteAsync(w1, null, default)
        );
        Assert.Contains("Project configuration blocked the run", ex1.Message);

        var w2 = await RequestForAsync(repo, tenant, Guid.NewGuid());
        var ex2 = await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
            exec.ExecuteAsync(w2, null, default)
        );
        Assert.Contains("Project configuration blocked the run", ex2.Message);
        Assert.False(provisioner.Called);
    }

    [Fact]
    public async Task Executor_NamespacesBranchAndWorkspaceByProject()
    {
        WorkspaceRequest? seen = null;
        var recording = new RecordingProvisioner(r => seen = r);
        var (exec, repo, tenant, projects, _) = await BuildAsync(Router(ModelTier.T2), recording);

        var p = Project.Create(Guid.NewGuid(), tenant, "ns");
        await projects.AddAsync(p, null, default);
        var w = await RequestForAsync(repo, tenant, p.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            exec.ExecuteAsync(w, null, default)
        );

        Assert.NotNull(seen);
        Assert.Equal($"ai/{p.Id.ToString("N")[..8]}/{w.Id:D}", seen!.BranchName);
        Assert.Equal(TenantNamespaces.WorkspaceSegment(tenant, p.Id), seen.Namespace);
        Assert.NotNull(seen.Namespace);
    }

    private sealed class CapturingRunner : IAiCliRunner
    {
        public List<bool?> AllowNetwork { get; } = new();

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            AllowNetwork.Add(request.Sandbox()?.AllowNetwork);
            throw new InvalidOperationException("stop at CLI");
        }
    }

    private sealed class UsableProvisioner : IWorkspaceProvisioner
    {
        public Task<AppWorkspace> ProvisionAsync(WorkspaceRequest request, CancellationToken ct) =>
            Task.FromResult(
                new AppWorkspace(
                    Path.GetTempPath(),
                    request.BranchName,
                    new string('a', 40),
                    Path.GetTempPath()
                )
            );

        public Task CleanupAsync(AppWorkspace workspace, CancellationToken ct) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task Executor_PassesNetworkCeilingToSandbox_ForDifferentProjects()
    {
        var runner = new CapturingRunner();
        var (exec, repo, tenant, projects, _) = await BuildAsync(
            Router(ModelTier.T2),
            new UsableProvisioner(),
            runner: runner
        );

        var restricted = Project.Create(
            Guid.NewGuid(),
            tenant,
            "offline",
            settingsJson: ProjectSettingsCodec.Serialize(
                new ProjectSettings { Sandbox = new SandboxSettings { AllowNetwork = false } }
            )
        );
        var normal = Project.Create(Guid.NewGuid(), tenant, "online");
        await projects.AddAsync(restricted, null, default);
        await projects.AddAsync(normal, null, default);

        foreach (var project in new[] { restricted, normal })
        {
            var request = await RequestForAsync(repo, tenant, project.Id);
            await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
                exec.ExecuteAsync(request, null, default)
            );
        }

        Assert.Equal(new bool?[] { false, true }, runner.AllowNetwork);
    }

    [Fact]
    public async Task Executor_ClampsProjectNetworkPolicyToSystemCeiling()
    {
        var runner = new CapturingRunner();
        var (exec, repo, tenant, projects, _) = await BuildAsync(
            Router(ModelTier.T2),
            new UsableProvisioner(),
            l => l.AllowNetwork = false,
            runner
        );

        var project = Project.Create(Guid.NewGuid(), tenant, "system-offline");
        await projects.AddAsync(project, null, default);
        var request = await RequestForAsync(repo, tenant, project.Id);

        await Assert.ThrowsAsync<WorkRequestExecutionException>(() =>
            exec.ExecuteAsync(request, null, default)
        );
        Assert.Equal(false, Assert.Single(runner.AllowNetwork));
    }

    private sealed class RecordingProvisioner : IWorkspaceProvisioner
    {
        private readonly Action<WorkspaceRequest> _onProvision;

        public RecordingProvisioner(Action<WorkspaceRequest> onProvision) =>
            _onProvision = onProvision;

        public Task<AppWorkspace> ProvisionAsync(
            WorkspaceRequest request,
            CancellationToken cancellationToken
        )
        {
            _onProvision(request);
            throw new InvalidOperationException("stop after provisioning request recorded");
        }

        public Task CleanupAsync(AppWorkspace workspace, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    [Fact]
    public void Namespaces_KeepDefaultNames_AndSeparateEverythingElse()
    {
        var t = Guid.NewGuid();
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var req = Guid.NewGuid();

        Assert.Equal(
            "csharp_code",
            TenantNamespaces.Collection("csharp_code", DefaultIds.TenantId, DefaultIds.ProjectId)
        );
        Assert.Null(TenantNamespaces.WorkspaceSegment(DefaultIds.TenantId, DefaultIds.ProjectId));
        Assert.Equal(
            $"ai/{req:D}",
            TenantNamespaces.BranchName(DefaultIds.ProjectId, DefaultIds.TenantId, req, 1)
        );
        Assert.Equal(
            $"ai/{req:D}-3",
            TenantNamespaces.BranchName(DefaultIds.ProjectId, DefaultIds.TenantId, req, 3)
        );

        Assert.NotEqual(
            TenantNamespaces.Collection("csharp_code", t, p1),
            TenantNamespaces.Collection("csharp_code", t, p2)
        );
        Assert.NotEqual(
            TenantNamespaces.WorkspaceSegment(t, p1),
            TenantNamespaces.WorkspaceSegment(t, p2)
        );
        Assert.NotEqual(
            TenantNamespaces.WorkspaceSegment(t, p1),
            TenantNamespaces.WorkspaceSegment(Guid.NewGuid(), p1)
        );
        // Cùng project id trên tenant mặc định vẫn là namespace riêng nếu không phải project mặc định.
        Assert.NotNull(TenantNamespaces.WorkspaceSegment(DefaultIds.TenantId, p1));
        Assert.Matches("^[0-9a-f-]+$", TenantNamespaces.WorkspaceSegment(t, p1)!);
    }
}
