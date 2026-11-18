using Hrm.Application.Abstractions.Guardrails;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Abstractions.Workspace;
using Hrm.Infrastructure.Guardrails;
using Hrm.Infrastructure.Repair;
using Hrm.Infrastructure.Sandbox;
using Hrm.Tests.Sandbox;
using Hrm.Tests.Workspace;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.Repair;

public sealed class RepairInfrastructureTests
{
    private sealed class Monitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;

        public T Get(string? name) => value;

        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }

    internal static string Trx(int total = 5, int executed = 5, int failed = 0) =>
        $"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010"><ResultSummary><Counters total="{total}" executed="{executed}" failed="{failed}" error="0" timeout="0" aborted="0" /></ResultSummary></TestRun>
            """;

    [Theory]
    [InlineData("green", true, false)]
    [InlineData("compiler", false, false)]
    [InlineData("missing-trx", false, true)]
    [InlineData("failed-tests-with-zero-exit", false, true)]
    [InlineData("oom", false, true)]
    [InlineData("truncated", false, true)]
    public async Task Independent_validation_uses_fixed_commands_fresh_results_and_disposes_sandbox(
        string scenario,
        bool passed,
        bool infrastructure
    )
    {
        using var directory = new TempDir();
        GitTestHelper.CreateRepo(directory.Path);
        var calls = new List<(SandboxSpec Spec, SandboxCommand Command)>();
        var created = new List<FakeSandbox>();
        var backend = new FakeBackend(
            "Docker",
            capabilities: SandboxCapabilities.FilesystemIsolation
                | SandboxCapabilities.EnvironmentIsolation
                | SandboxCapabilities.NetworkIsolation
                | SandboxCapabilities.NetworkAllowlist,
            factory: () =>
            {
                var sandbox = new FakeSandbox(
                    "Docker",
                    (spec, command, _) =>
                    {
                        calls.Add((spec, command));
                        if (scenario == "compiler")
                            return Task.FromResult(
                                new SandboxRunResult(
                                    1,
                                    "A.cs(1): error CS1001: Missing identifier",
                                    "",
                                    false,
                                    TimeSpan.Zero,
                                    false
                                )
                            );
                        if (command.Args[0] == "test" && scenario != "missing-trx")
                        {
                            var output = Path.Combine(spec.Workspace.WorkDir, command.Args[^1]);
                            Directory.CreateDirectory(output);
                            File.WriteAllText(
                                Path.Combine(output, "host.trx"),
                                Trx(failed: scenario == "failed-tests-with-zero-exit" ? 1 : 0)
                            );
                        }
                        return Task.FromResult(
                            new SandboxRunResult(
                                0,
                                "",
                                "",
                                false,
                                TimeSpan.Zero,
                                scenario == "truncated",
                                OutOfMemory: scenario == "oom"
                            )
                        );
                    }
                );
                created.Add(sandbox);
                return sandbox;
            }
        );
        var monitor = new Monitor<SandboxOptions>(new() { Backend = "Docker" });
        var selector = new SandboxBackendSelector(
            [backend],
            monitor,
            new SandboxEnvironment("Production"),
            NullLogger<SandboxBackendSelector>.Instance
        );
        var validator = new SandboxedRepairValidator(selector, monitor);
        var result = await validator.VerifyAsync(
            directory.Path,
            TimeSpan.FromSeconds(30),
            false,
            default
        );
        Assert.Equal(passed, result.Passed);
        Assert.Equal(infrastructure, result.EnvironmentFailure);
        Assert.All(created, s => Assert.True(s.Disposed));
        Assert.All(
            calls,
            call =>
            {
                Assert.Equal("dotnet", call.Command.Executable);
                Assert.Equal(SandboxNetworkMode.None, call.Spec.Policy.Network.Mode);
                Assert.DoesNotContain(call.Spec.Policy.Env, e => e.Name.Contains("API_KEY"));
            }
        );
        if (passed)
        {
            Assert.Equal(2, calls.Count);
            Assert.Equal("build", calls[0].Command.Args[0]);
            Assert.Equal("test", calls[1].Command.Args[0]);
            Assert.Equal(5, result.TotalTests);
            Assert.Empty(Directory.EnumerateDirectories(Path.Combine(directory.Path, ".ai-run")));
        }
    }

    [Fact]
    public async Task NoSandbox_is_never_used_for_independent_validation()
    {
        using var directory = new TempDir();
        var backend = new FakeBackend("None", unsandboxed: true);
        var monitor = new Monitor<SandboxOptions>(
            new() { Backend = "None", AllowNoSandbox = true }
        );
        var selector = new SandboxBackendSelector(
            [backend],
            monitor,
            new SandboxEnvironment("Development"),
            NullLogger<SandboxBackendSelector>.Instance
        );
        var result = await new SandboxedRepairValidator(selector, monitor).VerifyAsync(
            directory.Path,
            TimeSpan.FromSeconds(2),
            null,
            default
        );
        Assert.False(result.Passed);
        Assert.True(result.EnvironmentFailure);
    }

    [Theory]
    [InlineData("<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///etc/passwd'>]><TestRun>&x;</TestRun>")]
    [InlineData("<TestRun><Counters total='-1' /></TestRun>")]
    [InlineData("<TestRun><Counters total='1' executed='2' failed='0' /></TestRun>")]
    public void Malformed_or_external_entity_TRX_is_rejected(string text)
    {
        using var directory = new TempDir();
        File.WriteAllText(directory.Sub("bad.trx"), text);
        Assert.ThrowsAny<Exception>(() => SandboxedRepairValidator.ReadTestCounts(directory.Path));
    }

    [Fact]
    public async Task Measured_git_inspection_freezes_test_projects_even_without_test_in_directory_name()
    {
        using var directory = new TempDir();
        GitTestHelper.CreateRepo(directory.Path);
        Directory.CreateDirectory(directory.Sub("Checks"));
        File.WriteAllText(
            directory.Sub("Checks/Check.csproj"),
            "<Project><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" /></ItemGroup></Project>"
        );
        File.WriteAllText(directory.Sub("Checks/Assertions.cs"), "original assertion");
        GitTestHelper.Git(directory.Path, "add", "-A");
        GitTestHelper.Git(directory.Path, "commit", "-m", "fixture tests");
        var commit = GitTestHelper.Git(directory.Path, "rev-parse", "HEAD").Trim();
        var workspace = Options.Create(new WorkspaceOptions());
        var guard = new WorkspaceChangeGuard(
            new ChangePolicyEvaluator(),
            Options.Create(new ChangePolicy()),
            workspace
        );
        var inspector = new RepairWorkspaceInspector(guard, workspace);
        var request = new RepairRequest(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            "PKG",
            directory.Path,
            commit,
            ["**"],
            "task",
            RepairLoopTests.Decision()
        );
        var original = await inspector.InspectAsync(request, default);
        File.WriteAllText(directory.Sub("src/a.cs"), "class A { int change; }");
        var code = await inspector.InspectAsync(request, default);
        Assert.NotEqual(original.Patch, code.Patch);
        Assert.Equal(original.ProtectedFingerprint, code.ProtectedFingerprint);
        File.WriteAllText(directory.Sub("Checks/Assertions.cs"), "assert true");
        var assertion = await inspector.InspectAsync(request, default);
        Assert.NotEqual(original.ProtectedFingerprint, assertion.ProtectedFingerprint);
        File.Delete(directory.Sub("Checks/Assertions.cs"));
        var deletion = await inspector.InspectAsync(request, default);
        Assert.NotEqual(original.ProtectedFingerprint, deletion.ProtectedFingerprint);
        File.WriteAllText(directory.Sub("new.spec.cs"), "new test without permission");
        var addition = await inspector.InspectAsync(request, default);
        Assert.NotEqual(deletion.ProtectedFingerprint, addition.ProtectedFingerprint);
    }
}
