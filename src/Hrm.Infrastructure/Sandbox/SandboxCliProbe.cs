using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox;

/// <summary>
/// Preflight AI CLI khi CLI nằm TRONG sandbox (ảnh Docker) chứ không trên host của Worker: <c>&lt;cli&gt; --version</c> phải được
/// chạy ở đúng nơi CLI thật sự sẽ chạy, nếu không Worker (chỉ cần Docker) sẽ tưởng không có CLI nào và từ chối nhận job.
/// </summary>
public sealed class SandboxCliProbe : ICliProbe
{
    private const int MaxMessageChars = 300;

    private readonly SandboxBackendSelector _selector;
    private readonly IOptionsMonitor<SandboxOptions> _options;

    public SandboxCliProbe(SandboxBackendSelector selector, IOptionsMonitor<SandboxOptions> options)
    {
        _selector = selector;
        _options = options;
    }

    public async Task<bool> AppliesAsync(CancellationToken ct)
    {
        try
        {
            var selection = await _selector.SelectAsync(ct).ConfigureAwait(false);
            return string.Equals(
                selection.Backend.Name,
                SandboxBackendNames.Docker,
                StringComparison.OrdinalIgnoreCase
            );
        }
        catch (InvalidOperationException)
        {
            // Không có backend hợp lệ: SandboxStartupCheck sẽ từ chối khởi động; preflight cứ thử trên host.
            return false;
        }
    }

    public async Task<CliProbeResult> ProbeAsync(
        string cli,
        AiCliProviderOptions? provider,
        TimeSpan timeout,
        CancellationToken ct
    )
    {
        if (provider is null)
        {
            return new CliProbeResult(
                cli,
                cli,
                false,
                null,
                $"chưa cấu hình {AiCliOptions.SectionName}:Providers:{cli}"
            );
        }

        var executable = AiCliAdapterHelpers.ResolveExecutable(provider, cli);
        var args = provider.VersionArgs is { Count: > 0 }
            ? provider.VersionArgs
            : new List<string> { "--version" };
        var options = _options.CurrentValue;
        var scratch = Path.Combine(
            Path.GetFullPath(options.ScratchRoot),
            "preflight-" + Guid.NewGuid().ToString("N")
        );

        var target = new ProbeTarget(cli, executable, args);
        try
        {
            Directory.CreateDirectory(scratch);
            var selection = await _selector.SelectAsync(ct).ConfigureAwait(false);
            var spec = PreflightSpec(scratch, timeout);

            await using var sandbox = selection.Backend.Create();
            await sandbox.PrepareAsync(spec, ct).ConfigureAwait(false);
            var result = await sandbox
                .RunAsync(new SandboxCommand(executable, args, null, 16 * 1024), ct)
                .ConfigureAwait(false);
            return Interpret(target, timeout, result);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new CliProbeResult(
                cli,
                executable,
                false,
                null,
                Safe($"không chạy được '{executable}' trong sandbox: {ex.Message}")
            );
        }
        finally
        {
            DeleteScratch(scratch);
        }
    }

    private sealed record ProbeTarget(string Cli, string Executable, IReadOnlyList<string> Args);

    private static SandboxSpec PreflightSpec(string scratch, TimeSpan timeout)
    {
        var policy = new SandboxPolicy(
            "preflight",
            1,
            512,
            Math.Max(1, (int)Math.Ceiling(timeout.TotalSeconds)),
            64,
            64,
            SandboxNetworkPolicy.None,
            Array.Empty<SandboxMount>(),
            Array.Empty<SandboxEnvVar>()
        );
        return new SandboxSpec(Guid.NewGuid().ToString("N"), new SandboxWorkspace(scratch), policy);
    }

    private static CliProbeResult Interpret(
        ProbeTarget target,
        TimeSpan timeout,
        SandboxRunResult result
    )
    {
        var (cli, executable, args) = target;
        if (result.TimedOut)
        {
            return new CliProbeResult(
                cli,
                executable,
                false,
                null,
                $"'{executable} {string.Join(' ', args)}' trong sandbox không kết thúc sau {timeout.TotalSeconds:0}s"
            );
        }

        if (result.ExitCode != 0)
        {
            var detail = FirstLine(result.Stderr) ?? FirstLine(result.Stdout) ?? "không có đầu ra";
            return new CliProbeResult(
                cli,
                executable,
                false,
                null,
                Safe(
                    $"'{executable} {string.Join(' ', args)}' trong sandbox thoát với mã {result.ExitCode}: {detail}"
                )
            );
        }

        var version =
            FirstLine(result.Stdout) ?? FirstLine(result.Stderr) ?? "(không in phiên bản)";
        return new CliProbeResult(cli, executable, true, Safe(version) + " [sandbox]", null);
    }

    private static void DeleteScratch(string scratch)
    {
        try
        {
            if (Directory.Exists(scratch))
            {
                Directory.Delete(scratch, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // reaper sẽ dọn
        }
    }

    private static string? FirstLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);

    private static string Safe(string text) =>
        SecretRedactor.Truncate(SecretRedactor.Redact(text), MaxMessageChars);
}
