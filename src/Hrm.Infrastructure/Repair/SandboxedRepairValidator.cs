using System.Diagnostics;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Hrm.Application.Abstractions.Repair;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Repair;

/// <summary>Host-owned argv and fresh TRX; never executes commands from result.json or agent logs.</summary>
public sealed class SandboxedRepairValidator(
    SandboxBackendSelector selector,
    IOptionsMonitor<SandboxOptions> options
) : IRepairValidator
{
    /// <summary>Trạng thái một lần kiểm chứng: sandbox đã chọn, thư mục TRX, đồng hồ, log và số test đọc được.</summary>
    private sealed class Validation
    {
        public required SandboxSelection Selection { get; init; }
        public required string WorkspacePath { get; init; }
        public required TimeSpan Timeout { get; init; }
        public required bool? AllowNetwork { get; init; }
        public required string Artifact { get; init; }
        public required string Folder { get; init; }
        public required Stopwatch Clock { get; init; }
        public string Results => Path.Combine(Artifact, Folder);
        public StringBuilder Log { get; } = new();
        public int? Total { get; set; }
        public int? Executed { get; set; }
    }

    public async Task<RepairVerification> VerifyAsync(
        string workspacePath,
        TimeSpan timeout,
        bool? allowNetwork,
        CancellationToken ct
    )
    {
        if (!Directory.Exists(workspacePath) || timeout <= TimeSpan.Zero)
            return new(false, "Workspace/timeout unavailable.", EnvironmentFailure: true);
        var clock = Stopwatch.StartNew();
        try
        {
            var selection = await selector.SelectAsync(ct);
            if (!HasRequiredIsolation(selection))
                return new(
                    false,
                    "A sandbox with filesystem/environment/network isolation is required.",
                    EnvironmentFailure: true
                );
            var artifact = Path.Combine(workspacePath, ".ai-run");
            if (new DirectoryInfo(artifact).LinkTarget is not null)
                return new(false, "Artifacts are symlinked.", EnvironmentFailure: true);
            var validation = new Validation
            {
                Selection = selection,
                WorkspacePath = workspacePath,
                Timeout = timeout,
                AllowNetwork = allowNetwork,
                Artifact = artifact,
                Folder = "repair-validation-" + Guid.NewGuid().ToString("N"),
                Clock = clock,
            };
            Directory.CreateDirectory(validation.Results);
            try
            {
                return await RunStepsAsync(validation, ct);
            }
            finally
            {
                DeleteResults(validation);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex
                    is InvalidOperationException
                        or IOException
                        or UnauthorizedAccessException
                        or XmlException
                        or OverflowException
            )
        {
            return new(false, "Validation sandbox/SDK/TRX unavailable.", EnvironmentFailure: true);
        }
    }

    private static bool HasRequiredIsolation(SandboxSelection selection) =>
        !selection.Backend.IsUnsandboxed
        && selection.Availability.Capabilities.HasFlag(SandboxCapabilities.FilesystemIsolation)
        && selection.Availability.Capabilities.HasFlag(SandboxCapabilities.EnvironmentIsolation)
        && selection.Availability.Capabilities.HasFlag(SandboxCapabilities.NetworkIsolation);

    /// <summary>Generated verification data is never a prompt artifact and cannot be reused as future evidence.</summary>
    private static void DeleteResults(Validation v)
    {
        if (
            new DirectoryInfo(v.Artifact).LinkTarget is null
            && new DirectoryInfo(v.Results).LinkTarget is null
            && Directory.Exists(v.Results)
        )
            Directory.Delete(v.Results, true);
    }

    /// <summary>Chạy lần lượt build rồi test; dừng ở bước đầu tiên thất bại.</summary>
    private async Task<RepairVerification> RunStepsAsync(Validation v, CancellationToken ct)
    {
        var steps = new[]
        {
            new[] { "build", "-c", "Release", "--no-incremental", "--nologo" },
            new[]
            {
                "test",
                "-c",
                "Release",
                "--no-build",
                "--filter",
                "Category!=Integration",
                "--logger",
                "trx",
                "--results-directory",
                ".ai-run/" + v.Folder,
            },
        };
        for (var i = 0; i < steps.Length; i++)
        {
            if (await RunStepAsync(v, steps[i], isTestStep: i == 1, ct) is { } stop)
                return stop;
        }
        return new(true, "Build and tests passed.", v.Total, ExecutedTests: v.Executed);
    }

    /// <summary>Một lệnh dotnet trong sandbox; trả kết quả cuối nếu phải dừng, null nếu bước thành công.</summary>
    private async Task<RepairVerification?> RunStepAsync(
        Validation v,
        string[] args,
        bool isTestStep,
        CancellationToken ct
    )
    {
        var remaining = v.Timeout - v.Clock.Elapsed;
        if (remaining <= TimeSpan.Zero)
            return new(false, "Validation timed out.", v.Total, true);
        var network =
            v.AllowNetwork == false
                ? SandboxNetworkPolicy.None
                : SandboxNetworkPolicy.Allowlist(new[] { "api.nuget.org", "*.nuget.org" });
        if (
            network.Mode == SandboxNetworkMode.Allowlist
            && !v.Selection.Availability.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowlist)
        )
            return new(
                false,
                "Sandbox cannot enforce dependency network allowlist.",
                EnvironmentFailure: true
            );
        var policy = BuildPolicy(remaining, network);
        policy.Validate();
        await using var sandbox = v.Selection.Backend.Create();
        await sandbox.PrepareAsync(
            new(
                "repair-verify-" + Guid.NewGuid().ToString("N"),
                GitWorktreeLayout.Describe(v.WorkspacePath),
                policy,
                new[] { "PATH", "DOTNET_ROOT", "SystemRoot" }
            ),
            ct
        );
        var result = await sandbox.RunAsync(new("dotnet", args, null, 512 * 1024), ct);
        v.Log.AppendLine(result.Stdout).AppendLine(result.Stderr);
        if (result.TimedOut || result.OutOfMemory || result.DiskLimitExceeded || result.Truncated)
            return new(false, "Validation sandbox limit exceeded.", v.Total, true);
        if (isTestStep && CheckTestResults(v, result) is { } untrusted)
            return untrusted;
        return result.ExitCode != 0
            ? new(false, v.Log.ToString(), v.Total, ExecutedTests: v.Executed)
            : null;
    }

    private SandboxPolicy BuildPolicy(TimeSpan remaining, SandboxNetworkPolicy network)
    {
        var limits = options.CurrentValue.TierLimits.TryGetValue(ModelTier.T2, out var configured)
            ? configured
            : new SandboxLimits();
        return new SandboxPolicy(
            "repair-validation",
            limits.Cpu,
            limits.MemoryMb,
            Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds)),
            limits.MaxProcesses,
            limits.DiskMb,
            network,
            Array.Empty<SandboxMount>(),
            new[]
            {
                new SandboxEnvVar("DOTNET_NOLOGO", "1"),
                new SandboxEnvVar("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
                new SandboxEnvVar("CI", "1"),
            }
        );
    }

    /// <summary>Đọc TRX sau bước test; trả lỗi nếu artifact thành symlink hoặc không có test thực thi đáng tin.</summary>
    private static RepairVerification? CheckTestResults(Validation v, SandboxRunResult result)
    {
        if (new DirectoryInfo(v.Artifact).LinkTarget is not null)
            return new(false, "Validation artifacts became symlinked.", EnvironmentFailure: true);
        var counts = ReadTestCounts(v.Results);
        v.Total = counts.Total;
        v.Executed = counts.Executed;
        return
            result.ExitCode == 0 && (counts.Total < 1 || counts.Executed < 1 || counts.Failed > 0)
            ? new(false, "No trustworthy executed tests were reported.", v.Total, true)
            : null;
    }

    public static (int Total, int Executed, int Failed) ReadTestCounts(string directory)
    {
        if (new DirectoryInfo(directory).LinkTarget is not null)
            throw new InvalidOperationException("TRX directory is symlinked.");
        int total = 0,
            executed = 0,
            failed = 0;
        var files = Directory
            .EnumerateFiles(
                directory,
                "*.trx",
                new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                }
            )
            .Take(257)
            .ToArray();
        if (files.Length is < 1 or > 256)
            throw new InvalidOperationException("Invalid TRX count.");
        foreach (var file in files)
        {
            if (new FileInfo(file).Length > 16 * 1024 * 1024)
                throw new InvalidOperationException("TRX exceeds verification limits.");
            using var reader = XmlReader.Create(
                file,
                new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 16 * 1024 * 1024,
                }
            );
            var xml = XDocument.Load(reader);
            var counters = xml.Descendants().Single(e => e.Name.LocalName == "Counters");
            checked
            {
                total += Read("total");
                executed += Read("executed");
                failed += Read("failed") + Read("error") + Read("timeout") + Read("aborted");
            }
            int Read(string name) =>
                int.TryParse(counters.Attribute(name)?.Value ?? "0", out var value) && value >= 0
                    ? value
                    : throw new InvalidOperationException("Invalid TRX counter.");
        }
        if (executed > total || failed > executed)
            throw new InvalidOperationException("Inconsistent TRX counters.");
        return (total, executed, failed);
    }
}
