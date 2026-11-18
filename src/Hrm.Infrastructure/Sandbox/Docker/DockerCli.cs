using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.Docker;

public sealed record DockerCliResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;

    public string Summary => (StdErr.Length > 0 ? StdErr : StdOut).Trim();
}

/// <summary>Lệnh điều khiển docker (create network, inspect, rm...). Luôn argv, không shell. Tách ra để test được không cần Docker.</summary>
public interface IDockerCli
{
    /// <summary>Tên/đường dẫn tới docker CLI (dùng khi chạy <c>docker run</c> attached).</summary>
    string Executable { get; }

    /// <param name="timeout">Quá hạn ⇒ diệt process và trả mã -1 với StdErr "timeout".</param>
    Task<DockerCliResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken ct,
        TimeSpan? timeout = null
    );
}

public sealed class DockerCli : IDockerCli
{
    private readonly IOptionsMonitor<SandboxOptions> _options;

    public DockerCli(IOptionsMonitor<SandboxOptions> options) => _options = options;

    public string Executable =>
        string.IsNullOrWhiteSpace(_options.CurrentValue.Docker.Executable)
            ? "docker"
            : _options.CurrentValue.Docker.Executable;

    public async Task<DockerCliResult> RunAsync(
        IReadOnlyList<string> args,
        CancellationToken ct,
        TimeSpan? timeout = null
    )
    {
        var psi = BuildStartInfo(args);
        using var process = new Process { StartInfo = psi };
        try
        {
            process.Start();
        }
        catch (Win32Exception ex)
        {
            return new DockerCliResult(
                -1,
                string.Empty,
                $"không chạy được '{Executable}': {ex.Message}"
            );
        }

        process.StandardInput.Close();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
        var stdout = process.StandardOutput.ReadToEndAsync(cts.Token);
        var stderr = process.StandardError.ReadToEndAsync(cts.Token);
        try
        {
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return new DockerCliResult(
                process.ExitCode,
                await stdout.ConfigureAwait(false),
                await stderr.ConfigureAwait(false)
            );
        }
        catch (OperationCanceledException)
        {
            TryKill(process);

            if (ct.IsCancellationRequested)
            {
                throw;
            }

            return new DockerCliResult(-1, string.Empty, "timeout");
        }
    }

    private ProcessStartInfo BuildStartInfo(IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo(Executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        return psi;
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
    }
}
