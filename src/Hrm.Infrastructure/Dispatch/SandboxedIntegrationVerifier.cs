using System.Diagnostics;
using System.Text;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Features.Dispatch;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Infrastructure.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Dispatch;

/// <summary>
/// Chạy lệnh kiểm chứng (build/test) trên nhánh tích hợp BÊN TRONG sandbox của plan 012: mã/test do AI viết không được
/// chạy thẳng trên host Worker. Mỗi lệnh một sandbox riêng; lệnh đầu tiên lỗi thì dừng. Không có sandbox khả dụng ⇒ không đạt
/// (không lùi về chạy trên host).
/// </summary>
public sealed class SandboxedIntegrationVerifier : IIntegrationVerifier
{
    private const int MaxOutputBytes = 1024 * 1024;
    private const int LogTailChars = 4000;

    private static readonly string[] HostPassThrough =
    {
        "PATH",
        "PATHEXT",
        "SystemRoot",
        "ComSpec",
        "HOME",
        "USERPROFILE",
        "APPDATA",
        "LOCALAPPDATA",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "ProgramData",
        "DOTNET_ROOT",
    };

    private readonly SandboxBackendSelector _selector;
    private readonly IOptionsMonitor<SandboxOptions> _sandbox;
    private readonly DispatchOptions _dispatch;
    private readonly ILogger<SandboxedIntegrationVerifier> _logger;

    public SandboxedIntegrationVerifier(
        SandboxBackendSelector selector,
        IOptionsMonitor<SandboxOptions> sandbox,
        IOptions<DispatchOptions> dispatch,
        ILogger<SandboxedIntegrationVerifier> logger
    )
    {
        _selector = selector;
        _sandbox = sandbox;
        _dispatch = dispatch.Value;
        _logger = logger;
    }

    public async Task<IntegrationVerification> VerifyAsync(
        string workDir,
        IReadOnlyList<string> commandLines,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(commandLines);
        if (!Directory.Exists(workDir))
            return Failed($"Thư mục kiểm chứng không tồn tại: {Path.GetFileName(workDir)}.");

        SandboxSelection selection;
        try
        {
            selection = await _selector.SelectAsync(ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            return Failed(Tail($"Không có sandbox để chạy kiểm chứng: {ex.Message}"));
        }

        var (plan, refusal) = PlanVerification(workDir, selection, commandLines);
        if (refusal is not null)
            return refusal;

        return await RunAllAsync(plan!, commandLines, timeout, ct).ConfigureAwait(false);
    }

    /// <summary>Chạy lần lượt từng lệnh; lệnh đầu tiên không đạt (hoặc hết thời gian chung) thì dừng.</summary>
    private async Task<IntegrationVerification> RunAllAsync(
        VerifyPlan plan,
        IReadOnlyList<string> commandLines,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        var log = new StringBuilder();
        var clock = Stopwatch.StartNew();
        foreach (var line in commandLines)
        {
            var argv = CommandLineSplitter.Split(line);
            if (argv.Count == 0)
                continue;

            var remaining = timeout - clock.Elapsed;
            if (remaining <= TimeSpan.Zero)
            {
                log.AppendLine(
                    $"[verify] hết thời gian {timeout.TotalMinutes:0} phút trước khi chạy: {line}"
                );
                return Failed(Tail(log.ToString()));
            }

            var command = new CommandRun(line, argv, remaining);
            var failure = await RunCommandAsync(plan, command, log, ct).ConfigureAwait(false);
            if (failure is not null)
                return failure;
        }

        return new IntegrationVerification(true, Tail(log.ToString()));
    }

    /// <summary>Chính sách chung cho mọi lệnh của một lần kiểm chứng: sandbox, giới hạn, mạng và biến môi trường.</summary>
    private sealed record VerifyPlan(
        string WorkDir,
        SandboxSelection Selection,
        Hrm.Application.Abstractions.MultiRepo.RepoVerificationPolicy? RepoPolicy,
        SandboxLimits Limits,
        SandboxNetworkPolicy Network,
        List<SandboxEnvVar> Env
    );

    private sealed record CommandRun(string Line, IReadOnlyList<string> Argv, TimeSpan Remaining);

    private (VerifyPlan? Plan, IntegrationVerification? Refusal) PlanVerification(
        string workDir,
        SandboxSelection selection,
        IReadOnlyList<string> commandLines
    )
    {
        var repoPolicy = Hrm.Application.Abstractions.MultiRepo.RepoVerificationContext.Current;
        if (repoPolicy is not null)
        {
            Hrm.Application.Abstractions.MultiRepo.RepoVerificationContext.ValidateCommands(
                commandLines
            );
            if (!IsIsolated(selection))
                return (null, Failed("Repository verification requires an isolated sandbox."));
        }
        var limits = _sandbox.CurrentValue.TierLimits.TryGetValue(
            Hrm.Application.Abstractions.Routing.ModelTier.T2,
            out var tier
        )
            ? tier
            : new SandboxLimits();
        var network =
            repoPolicy?.AllowNetwork == false
                ? SandboxNetworkPolicy.None
                : SandboxNetworkPolicy.Allowlist(_dispatch.EffectiveVerifyNetworkDomains);
        if (
            repoPolicy is not null
            && network.Mode == SandboxNetworkMode.Allowlist
            && !selection.Availability.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowlist)
        )
            return (null, Failed("Verification network allowlist is unsupported."));
        var env = new List<SandboxEnvVar>
        {
            new("DOTNET_CLI_TELEMETRY_OPTOUT", "1"),
            new("DOTNET_NOLOGO", "1"),
            new("CI", "1"),
        };
        return (new VerifyPlan(workDir, selection, repoPolicy, limits, network, env), null);
    }

    private static bool IsIsolated(SandboxSelection selection)
    {
        const SandboxCapabilities required =
            SandboxCapabilities.FilesystemIsolation
            | SandboxCapabilities.EnvironmentIsolation
            | SandboxCapabilities.NetworkIsolation;
        return !selection.Backend.IsUnsandboxed
            && selection.Availability.Capabilities.HasFlag(required);
    }

    /// <summary>Chạy một lệnh trong sandbox riêng; trả kết quả không đạt, hoặc <c>null</c> khi lệnh đạt.</summary>
    private async Task<IntegrationVerification?> RunCommandAsync(
        VerifyPlan plan,
        CommandRun command,
        StringBuilder log,
        CancellationToken ct
    )
    {
        var (runId, spec) = BuildSpec(plan, command);
        _logger.LogInformation(
            "Kiểm chứng tích hợp {RunId} trong {Backend}: {Command}",
            runId,
            plan.Selection.Backend.Name,
            command.Argv[0]
        );

        SandboxRunResult result;
        await using (var sandbox = plan.Selection.Backend.Create())
        {
            try
            {
                await sandbox.PrepareAsync(spec, ct).ConfigureAwait(false);
                result = await sandbox
                    .RunAsync(
                        new SandboxCommand(
                            command.Argv[0],
                            command.Argv.Skip(1).ToList(),
                            null,
                            MaxOutputBytes
                        ),
                        ct
                    )
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.AppendLine($"$ {command.Line}");
                log.AppendLine($"[verify] sandbox lỗi: {ex.Message}");
                return Failed(Tail(log.ToString()));
            }
        }

        return CheckResult(plan, command, result, log);
    }

    private (string RunId, SandboxSpec Spec) BuildSpec(VerifyPlan plan, CommandRun command)
    {
        var limits = plan.Limits;
        var policy = new SandboxPolicy(
            "verify",
            limits.Cpu,
            limits.MemoryMb,
            (int)Math.Ceiling(command.Remaining.TotalSeconds),
            limits.MaxProcesses,
            limits.DiskMb,
            plan.Network,
            plan.RepoPolicy?.ReadOnlyMounts ?? Array.Empty<SandboxMount>(),
            plan.Env
        );
        policy.Validate();

        var runId = "verify-" + Guid.NewGuid().ToString("N");
        var spec = new SandboxSpec(
            runId,
            GitWorktreeLayout.Describe(plan.WorkDir),
            policy,
            plan.RepoPolicy is null
                ? HostPassThrough
                : new[] { "PATH", "DOTNET_ROOT", "SystemRoot" }
        );
        return (runId, spec);
    }

    private static IntegrationVerification? CheckResult(
        VerifyPlan plan,
        CommandRun command,
        SandboxRunResult result,
        StringBuilder log
    )
    {
        log.AppendLine($"$ {command.Line}");
        log.AppendLine(result.Stdout.TrimEnd());
        if (!string.IsNullOrWhiteSpace(result.Stderr))
            log.AppendLine(result.Stderr.TrimEnd());
        if (
            result.TimedOut
            || plan.RepoPolicy is not null
                && (result.Truncated || result.OutOfMemory || result.DiskLimitExceeded)
        )
        {
            log.AppendLine("[verify] quá thời gian.");
            return Failed(Tail(log.ToString()));
        }

        if (result.ExitCode != 0)
        {
            log.AppendLine($"[verify] mã thoát {result.ExitCode}.");
            return Failed(Tail(log.ToString()));
        }
        return null;
    }

    private static IntegrationVerification Failed(string logTail) => new(false, logTail);

    private static string Tail(string text)
    {
        var redacted = SecretRedactor.Redact(text.Trim());
        return redacted.Length <= LogTailChars ? redacted : "..." + redacted[^LogTailChars..];
    }
}
