using System.Diagnostics;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Docker;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

/// <summary>
/// Test cần backend cô lập thật (Docker, bubblewrap). Trait <c>Category=SandboxIntegration</c> (KHÁC <c>Integration</c> để không
/// lọt vào job Postgres/RabbitMQ của CI) và tự Skip khi máy không có backend tương ứng, nên `dotnet test` cục bộ vẫn xanh.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
[Xunit.Sdk.TraitDiscoverer("Hrm.Tests.Sandbox.DockerTraitDiscoverer", "Hrm.Tests")]
public sealed class DockerFactAttribute : FactAttribute, Xunit.Sdk.ITraitAttribute
{
    public DockerFactAttribute(bool needsNode = false, bool needsInternet = false)
    {
        var reason = DockerEnv.SkipReason(needsNode, needsInternet);
        if (reason is not null)
        {
            Skip = reason;
        }
    }
}

[AttributeUsage(AttributeTargets.Method)]
[Xunit.Sdk.TraitDiscoverer("Hrm.Tests.Sandbox.BubblewrapTraitDiscoverer", "Hrm.Tests")]
public sealed class BubblewrapFactAttribute : FactAttribute, Xunit.Sdk.ITraitAttribute
{
    public BubblewrapFactAttribute()
    {
        var reason = BubblewrapEnv.SkipReason();
        if (reason is not null)
        {
            Skip = reason;
        }
    }
}

public sealed class DockerTraitDiscoverer : Xunit.Sdk.ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(
        Xunit.Abstractions.IAttributeInfo traitAttribute
    )
    {
        yield return new KeyValuePair<string, string>("Category", "SandboxIntegration");
        yield return new KeyValuePair<string, string>("Sandbox", "Docker");
    }
}

public sealed class BubblewrapTraitDiscoverer : Xunit.Sdk.ITraitDiscoverer
{
    public IEnumerable<KeyValuePair<string, string>> GetTraits(
        Xunit.Abstractions.IAttributeInfo traitAttribute
    )
    {
        yield return new KeyValuePair<string, string>("Category", "SandboxIntegration");
        yield return new KeyValuePair<string, string>("Sandbox", "Bubblewrap");
    }
}

internal static class ProbeProcess
{
    public static (int ExitCode, string Output) Run(string file, params string[] args) =>
        Run(file, args, null);

    public static (int ExitCode, string Output) Run(
        string file,
        string[] args,
        IDictionary<string, string>? env
    )
    {
        try
        {
            var psi = new ProcessStartInfo(file)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            if (env is not null)
            {
                foreach (var (key, value) in env)
                {
                    psi.Environment[key] = value;
                }
            }

            using var process = Process.Start(psi)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(60_000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException) { }
                return (-1, "timeout");
            }

            return (process.ExitCode, (stdout.Result + stderr.Result).Trim());
        }
        catch (Exception ex)
            when (ex
                    is System.ComponentModel.Win32Exception
                        or InvalidOperationException
                        or IOException
            )
        {
            return (-1, ex.Message);
        }
    }
}

public static class DockerEnv
{
    public static string Image =>
        Environment.GetEnvironmentVariable("HRM_TEST_SANDBOX_IMAGE") is { Length: > 0 } image
            ? image
            : "hrm/ai-cli-runner:latest";

    private static readonly Lazy<string?> DaemonReason = new(() =>
    {
        var (code, output) = ProbeProcess.Run("docker", "version", "--format", "{{.Server.Os}}");
        if (code != 0)
        {
            return $"Bỏ qua test Docker: docker không khả dụng ({output})";
        }

        return output.Contains("windows", StringComparison.OrdinalIgnoreCase)
            ? "Bỏ qua test Docker: docker đang ở chế độ Windows container"
            : null;
    });

    private static readonly Lazy<string?> ImageReason = new(() =>
    {
        var (code, _) = ProbeProcess.Run(
            "docker",
            "image",
            "inspect",
            "--format",
            "{{.Id}}",
            Image
        );
        return code == 0
            ? null
            : $"Bỏ qua test Docker: chưa có ảnh '{Image}' (dựng: docker build -f docker/ai-cli-runner/Dockerfile -t {Image} . hoặc đặt HRM_TEST_SANDBOX_IMAGE)";
    });

    private static readonly Lazy<string?> NodeReason = new(() =>
    {
        var (code, _) = ProbeProcess.Run(
            "docker",
            "run",
            "--rm",
            "--pull",
            "never",
            "--entrypoint",
            "node",
            Image,
            "--version"
        );
        return code == 0
            ? null
            : $"Bỏ qua test Docker: ảnh '{Image}' không có node (cần ảnh ai-cli-runner đầy đủ)";
    });

    public static string? SkipReason(bool needsNode, bool needsInternet)
    {
        var reason = DaemonReason.Value ?? ImageReason.Value;
        if (reason is null && needsNode)
        {
            reason = NodeReason.Value;
        }

        if (
            reason is null
            && needsInternet
            && Environment.GetEnvironmentVariable("HRM_TEST_SANDBOX_ONLINE") != "1"
        )
        {
            reason = "Bỏ qua test cần Internet: đặt HRM_TEST_SANDBOX_ONLINE=1";
        }

        return reason;
    }

    /// <summary>Harness chạy runner thật trên Docker thật (shell của container là /bin/sh).</summary>
    public static RealRunnerHarness Harness(
        Action<SandboxOptions>? configure = null,
        params string[] envWhitelist
    ) =>
        new(
            options =>
            {
                var cli = new DockerCli(options);
                var egress = new DockerEgress(cli, options, NullLogger<DockerEgress>.Instance);
                return new DockerSandboxBackend(cli, options, NullLoggerFactory.Instance, egress);
            },
            o =>
            {
                o.Docker.Image = Image;
                configure?.Invoke(o);
            },
            "Production",
            linuxShell: true,
            envWhitelist
        );

    public static (int ExitCode, string Output) Docker(params string[] args) =>
        ProbeProcess.Run("docker", args);
}

public static class BubblewrapEnv
{
    private static readonly Lazy<string?> Reason = new(() =>
    {
        if (!OperatingSystem.IsLinux())
        {
            return "Bỏ qua test bubblewrap: chỉ chạy trên Linux";
        }

        var (code, output) = ProbeProcess.Run(
            "bwrap",
            "--unshare-user",
            "--unshare-pid",
            "--unshare-net",
            "--ro-bind",
            "/",
            "/",
            "true"
        );
        return code == 0 ? null : $"Bỏ qua test bubblewrap: bwrap không dùng được ({output})";
    });

    public static string? SkipReason() => Reason.Value;
}
