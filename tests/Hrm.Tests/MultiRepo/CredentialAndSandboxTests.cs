using System.Diagnostics;
using System.Net;
using System.Reflection;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.MultiRepo;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Dispatch;
using Hrm.Infrastructure.MultiRepo;
using Hrm.Infrastructure.Sandbox;
using Hrm.Tests.Sandbox;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.MultiRepo;

[Collection("WorkspaceLifecycle")]
public sealed class CredentialAndSandboxTests
{
    private const string VariableA = "HRM_PLAN037_TEST_TOKEN_A";
    private const string VariableB = "HRM_PLAN037_TEST_TOKEN_B";
    private static readonly string A = MultiRepoTestRig.Url("contracts");
    private static readonly string B = MultiRepoTestRig.Url("service");

    private static MultiRepoPolicy Policy() =>
        new()
        {
            Enabled = true,
            Repositories =
            [
                new()
                {
                    TenantId = DefaultIds.TenantId,
                    ProjectId = DefaultIds.ProjectId,
                    RepoUrl = A,
                    TokenVariable = VariableA,
                },
                new()
                {
                    TenantId = DefaultIds.TenantId,
                    ProjectId = DefaultIds.ProjectId,
                    RepoUrl = B,
                    TokenVariable = VariableB,
                },
            ],
        };

    private static MultiRepoAccess Access(HttpMessageHandler handler) =>
        new(Options.Create(Policy()), new Clients(handler), Options.Create(new WorkspaceOptions()));

    private static IDisposable Credentials()
    {
        var a = Environment.GetEnvironmentVariable(VariableA);
        var b = Environment.GetEnvironmentVariable(VariableB);
        Environment.SetEnvironmentVariable(VariableA, "fixture-token-a");
        Environment.SetEnvironmentVariable(VariableB, "fixture-token-b");
        return new Restore(() =>
        {
            Environment.SetEnvironmentVariable(VariableA, a);
            Environment.SetEnvironmentVariable(VariableB, b);
        });
    }

    [Fact]
    public async Task Each_bound_HTTP_host_uses_only_its_own_token_and_denies_cross_repo_calls()
    {
        using var tokens = Credentials();
        using var handler = new HttpProbe();
        var access = Access(handler);
        var first = access.Host(DefaultIds.TenantId, DefaultIds.ProjectId, A);
        await first.EnsureRepositoryAccessAsync(A, true, default);
        await access
            .Host(DefaultIds.TenantId, DefaultIds.ProjectId, B)
            .EnsureRepositoryAccessAsync(B, false, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            first.EnsureRepositoryAccessAsync(B, true, default)
        );
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(("/repos/acme/contracts", "fixture-token-a"), handler.Requests[0]);
        Assert.Equal(("/repos/acme/service", "fixture-token-b"), handler.Requests[1]);
    }

    [Fact]
    public void Missing_repo_credential_cannot_fall_back_to_another_configured_repo()
    {
        using var tokens = Credentials();
        Environment.SetEnvironmentVariable(VariableB, null);
        using var handler = new HttpProbe();
        Assert.Throws<MultiRepoException>(() =>
            Access(handler).Enter(DefaultIds.TenantId, DefaultIds.ProjectId, B)
        );
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void One_secret_variable_cannot_bind_different_repository_identities()
    {
        var policy = Policy();
        policy.Repositories[1].TokenVariable = VariableA;
        Assert.Throws<MultiRepoException>(policy.Validate);
    }

    [Theory]
    [InlineData("acme/contracts", true)]
    [InlineData("acme/contracts.git", true)]
    [InlineData("acme/service", false)]
    public async Task Git_credential_protocol_returns_secret_only_for_exact_bound_repository(
        string path,
        bool allowed
    )
    {
        using var tokens = Credentials();
        using var handler = new HttpProbe();
        using var bound = Access(handler).Enter(DefaultIds.TenantId, DefaultIds.ProjectId, A);
        var info = new ProcessStartInfo("git")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        Configure(info, ["credential", "fill"]);
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.ArgumentList.Add("credential");
        info.ArgumentList.Add("fill");
        Assert.False(info.Environment.ContainsKey(VariableA));
        Assert.False(info.Environment.ContainsKey(VariableB));
        Assert.DoesNotContain("fixture-token", string.Join(' ', info.ArgumentList));
        using var process = Process.Start(info)!;
        await process.StandardInput.WriteAsync($"protocol=https\nhost=github.com\npath={path}\n\n");
        process.StandardInput.Close();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.Equal(allowed, process.ExitCode == 0);
        if (allowed)
            Assert.Contains("password=fixture-token-a", stdout);
        else
            Assert.DoesNotContain("fixture-token", stdout + stderr);
        Assert.DoesNotContain("fixture-token-b", stdout + stderr);
    }

    [Fact]
    public void Readonly_scope_rejects_push_before_starting_a_Git_process()
    {
        using var tokens = Credentials();
        using var handler = new HttpProbe();
        using var scope = Access(handler).Enter(DefaultIds.TenantId, DefaultIds.ProjectId, A, true);
        var exception = Assert.Throws<TargetInvocationException>(() =>
            Configure(new ProcessStartInfo("git"), ["push", "origin", "main"])
        );
        Assert.IsType<InvalidOperationException>(exception.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AI_execution_requires_all_three_isolation_capabilities_even_when_project_allows_network(
        bool unsandboxed
    )
    {
        using var temp = new TempDir();
        var sandbox = new SandboxOptions
        {
            Backend = unsandboxed ? SandboxBackendNames.None : SandboxBackendNames.Docker,
            AllowNoSandbox = true,
        };
        var backend = new FakeBackend(
            sandbox.Backend,
            unsandboxed: unsandboxed,
            capabilities: SandboxCapabilities.FilesystemIsolation
        );
        var runner = Runner(temp, sandbox, backend);
        using var repo = RepoInvocationContext.Enter(new(Guid.NewGuid(), "contracts"));
        await Assert.ThrowsAsync<SandboxPolicyViolationException>(() =>
            runner.RunAsync(Request(temp), default)
        );
        Assert.Empty(backend.Created);
    }

    [Fact]
    public async Task Repository_tokens_are_removed_even_if_provider_environment_whitelist_contains_them()
    {
        using var tokens = Credentials();
        using var temp = new TempDir();
        var sandbox = new SandboxOptions { Backend = SandboxBackendNames.Docker };
        var backend = new FakeBackend(
            sandbox.Backend,
            capabilities: SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.EnvironmentIsolation
                | SandboxCapabilities.NetworkIsolation
                | SandboxCapabilities.NetworkAllowlist
        );
        var runner = Runner(temp, sandbox, backend);
        using var repo = RepoInvocationContext.Enter(
            new(Guid.NewGuid(), "contracts", [VariableA, VariableB])
        );
        await runner.RunAsync(Request(temp), default);
        var actual = Assert.Single(backend.Created).Spec!;
        Assert.DoesNotContain(actual.Policy.Env, v => v.Name == VariableA || v.Name == VariableB);
    }

    [Fact]
    public async Task Custom_verification_refuses_a_backend_without_environment_isolation()
    {
        using var temp = new TempDir();
        var options = new SandboxOptions { Backend = SandboxBackendNames.Docker };
        var backend = new FakeBackend(
            options.Backend,
            capabilities: SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.NetworkIsolation
        );
        var verifier = new SandboxedIntegrationVerifier(
            SandboxTestHelpers.Selector(options, "Development", backend),
            new StaticOptionsMonitor<SandboxOptions>(options),
            Options.Create(new Hrm.Application.Abstractions.Dispatch.DispatchOptions()),
            NullLogger<SandboxedIntegrationVerifier>.Instance
        );
        using var policy = RepoVerificationContext.Enter(new(false, []));
        Assert.False(
            (
                await verifier.VerifyAsync(
                    temp.Path,
                    ["npm test"],
                    TimeSpan.FromMinutes(1),
                    default
                )
            ).Passed
        );
        Assert.Empty(backend.Created);
    }

    private static void Configure(ProcessStartInfo info, IReadOnlyList<string> args) =>
        typeof(MultiRepoAccess)
            .Assembly.GetType("Hrm.Infrastructure.MultiRepo.RepositoryGitCredentials")!
            .GetMethod("Configure", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [info, args]);

    private static SandboxedAiCliRunner Runner(
        TempDir temp,
        SandboxOptions sandbox,
        FakeBackend backend
    )
    {
        var cli = new AiCliOptions();
        cli.Providers["claude"] = new AiCliProviderOptions
        {
            EnvWhitelist = [VariableA, VariableB],
        };
        sandbox.ScratchRoot = temp.Sub("scratch");
        Directory.CreateDirectory(temp.Sub("runs/one"));
        File.WriteAllText(temp.Sub("runs/one/.git"), "");
        return new(
            new StaticOptionsMonitor<AiCliOptions>(cli),
            new StaticOptionsMonitor<SandboxOptions>(sandbox),
            Options.Create(new WorkspaceOptions { RootPath = temp.Path }),
            [new ClaudeCliAdapter()],
            SandboxTestHelpers.Selector(sandbox, "Development", backend),
            NullLogger<SandboxedAiCliRunner>.Instance
        );
    }

    private static AiCliRequest Request(TempDir temp) =>
        new(
            "claude",
            "m",
            "update contract",
            temp.Sub("runs/one"),
            TimeSpan.FromMinutes(1),
            ExecutionHints: new SandboxHint(
                Hrm.Application.Abstractions.Routing.ModelTier.T2,
                false,
                true
            )
        );

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class Clients(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    private sealed class HttpProbe : HttpMessageHandler
    {
        public List<(string Path, string Token)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken ct
        )
        {
            Requests.Add(
                (request.RequestUri!.AbsolutePath, request.Headers.Authorization!.Parameter!)
            );
            return Task.FromResult(
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{\"permissions\":{\"push\":true,\"pull\":true}}"),
                }
            );
        }
    }
}
