using System.Globalization;
using System.Text.Json;
using Hrm.Application.Abstractions.Sandbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Sandbox.Docker;

/// <summary>
/// Chính sách mạng Allowlist cho Docker: mỗi run có một mạng <c>--internal</c> (không có đường ra ngoài) và một proxy
/// lọc domain sidecar nối cả mạng đó lẫn bridge mặc định. Container sandbox chỉ tới được proxy, nên CLI không thể
/// bỏ qua allowlist bằng cách nối thẳng. Mọi kết nối bị chặn được proxy ghi log và Worker đọc lại sau run.
/// </summary>
public sealed class DockerEgress : IDockerEgress
{
    public const string ProxyScriptPath = "/opt/sandbox/filter-proxy.js";

    private readonly IDockerCli _docker;
    private readonly IOptionsMonitor<SandboxOptions> _options;
    private readonly ILogger<DockerEgress> _logger;

    public DockerEgress(
        IDockerCli docker,
        IOptionsMonitor<SandboxOptions> options,
        ILogger<DockerEgress> logger
    )
    {
        _docker = docker;
        _options = options;
        _logger = logger;
    }

    public static string NetworkName(string runId) => "hrm-sbx-net-" + runId;

    public static string ProxyName(string runId) => "hrm-sbx-proxy-" + runId;

    public static List<string> BuildNetworkCreateArgs(string runId, long deadlineUnix) =>
        new()
        {
            "network",
            "create",
            "--driver",
            "bridge",
            "--internal",
            "--label",
            $"{DockerSandboxLabels.Marker}=1",
            "--label",
            $"{DockerSandboxLabels.Kind}={DockerSandboxLabels.KindNetwork}",
            "--label",
            $"{DockerSandboxLabels.Run}={runId}",
            "--label",
            $"{DockerSandboxLabels.Deadline}={deadlineUnix.ToString(CultureInfo.InvariantCulture)}",
            NetworkName(runId),
        };

    public static List<string> BuildProxyRunArgs(
        string runId,
        IReadOnlyList<string> domains,
        long deadlineUnix,
        string image,
        int port
    )
    {
        if (domains.Count == 0)
        {
            throw new SandboxPolicyViolationException(
                "Allowlist rỗng: dùng mạng None thay vì proxy."
            );
        }

        return new List<string>
        {
            "run",
            "-d",
            "--name",
            ProxyName(runId),
            "--pull",
            "never",
            "--network",
            "bridge",
            "--read-only",
            "--cap-drop",
            "ALL",
            "--security-opt",
            "no-new-privileges:true",
            "--user",
            "65534:65534",
            "--memory",
            "128m",
            "--memory-swap",
            "128m",
            "--cpus",
            "0.5",
            "--pids-limit",
            "64",
            "--tmpfs",
            "/tmp:rw,noexec,nosuid,nodev,size=16m",
            "--log-driver",
            "json-file",
            "--log-opt",
            "max-size=1m",
            "--log-opt",
            "max-file=1",
            "--label",
            $"{DockerSandboxLabels.Marker}=1",
            "--label",
            $"{DockerSandboxLabels.Kind}={DockerSandboxLabels.KindProxy}",
            "--label",
            $"{DockerSandboxLabels.Run}={runId}",
            "--label",
            $"{DockerSandboxLabels.Deadline}={deadlineUnix.ToString(CultureInfo.InvariantCulture)}",
            "-e",
            "ALLOWED_DOMAINS=" + string.Join(',', domains),
            "-e",
            "ALLOWED_PORTS=443",
            "-e",
            "PROXY_PORT=" + port.ToString(CultureInfo.InvariantCulture),
            "--entrypoint",
            "node",
            image,
            ProxyScriptPath,
        };
    }

    /// <summary>Đọc các dòng JSON của proxy (<c>docker logs</c>), lấy những sự kiện "blocked".</summary>
    public static IReadOnlyList<BlockedConnection> ParseBlocked(string logs)
    {
        var result = new List<BlockedConnection>();
        foreach (
            var line in logs.Split(
                '\n',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            if (!line.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.TryGetProperty("event", out var ev) && ev.GetString() == "blocked")
                {
                    var host = root.TryGetProperty("host", out var h)
                        ? h.GetString() ?? string.Empty
                        : string.Empty;
                    var port =
                        root.TryGetProperty("port", out var p) && p.TryGetInt32(out var number)
                            ? number
                            : 0;
                    var reason = root.TryGetProperty("reason", out var r)
                        ? r.GetString() ?? "blocked"
                        : "blocked";
                    result.Add(new BlockedConnection(host, port, reason));
                }
            }
            catch (JsonException)
            {
                // dòng không phải JSON của proxy (ví dụ lỗi node): bỏ qua
            }
        }

        return result;
    }

    public async Task<DockerEgressSession> StartAsync(
        string runId,
        IReadOnlyList<string> allowedDomains,
        long deadlineUnix,
        CancellationToken ct
    )
    {
        var docker = _options.CurrentValue.Docker;
        var network = NetworkName(runId);
        var proxy = ProxyName(runId);

        try
        {
            await LaunchProxyAsync(runId, new(allowedDomains, deadlineUnix), docker, ct)
                .ConfigureAwait(false);
        }
        catch
        {
            await CleanupAsync(proxy, network).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation(
            "Egress proxy {Proxy} sẵn sàng cho run {RunId}, allowlist: {Domains}",
            proxy,
            runId,
            string.Join(",", allowedDomains)
        );

        return new DockerEgressSession(
            network,
            $"http://{proxy}:{docker.ProxyPort.ToString(CultureInfo.InvariantCulture)}",
            async token =>
            {
                var logs = await _docker
                    .RunAsync(new[] { "logs", proxy }, token, TimeSpan.FromSeconds(15))
                    .ConfigureAwait(false);
                return ParseBlocked(logs.StdOut + "\n" + logs.StdErr);
            },
            async () => await CleanupAsync(proxy, network).ConfigureAwait(false)
        );
    }

    /// <summary>Dựng mạng nội bộ, chạy proxy, nối proxy vào mạng rồi chờ proxy sẵn sàng; lỗi bước nào thì ném.</summary>
    /// <summary>Domain được phép đi ra và hạn dọn dẹp (unix giây) của proxy.</summary>
    private sealed record ProxyPlan(IReadOnlyList<string> AllowedDomains, long DeadlineUnix);

    private async Task LaunchProxyAsync(
        string runId,
        ProxyPlan plan,
        DockerSandboxOptions docker,
        CancellationToken ct
    )
    {
        var (allowedDomains, deadlineUnix) = plan;
        var control = TimeSpan.FromSeconds(Math.Max(5, docker.ControlCommandTimeoutSeconds));
        var network = NetworkName(runId);
        var proxy = ProxyName(runId);
        var image = string.IsNullOrWhiteSpace(docker.ProxyImage) ? docker.Image : docker.ProxyImage;

        await RunOrThrowAsync(
                BuildNetworkCreateArgs(runId, deadlineUnix),
                control,
                "tạo mạng nội bộ",
                ct
            )
            .ConfigureAwait(false);
        await RunOrThrowAsync(
                BuildProxyRunArgs(runId, allowedDomains, deadlineUnix, image, docker.ProxyPort),
                control,
                "chạy proxy lọc domain",
                ct
            )
            .ConfigureAwait(false);
        await RunOrThrowAsync(
                new List<string> { "network", "connect", network, proxy },
                control,
                "nối proxy vào mạng nội bộ",
                ct
            )
            .ConfigureAwait(false);
        await WaitReadyAsync(
                proxy,
                TimeSpan.FromSeconds(Math.Max(1, docker.ProxyStartTimeoutSeconds)),
                ct
            )
            .ConfigureAwait(false);
    }

    private async Task WaitReadyAsync(string proxy, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var logs = await _docker
                .RunAsync(new[] { "logs", "--tail", "20", proxy }, ct, TimeSpan.FromSeconds(10))
                .ConfigureAwait(false);
            if (
                (logs.StdOut + logs.StdErr).Contains(
                    "\"event\":\"ready\"",
                    StringComparison.Ordinal
                )
            )
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new SandboxUnavailableException(
                    $"Proxy lọc domain '{proxy}' không sẵn sàng sau {timeout.TotalSeconds:0}s: {logs.Summary}"
                );
            }

            await Task.Delay(250, ct).ConfigureAwait(false);
        }
    }

    private async Task RunOrThrowAsync(
        IReadOnlyList<string> args,
        TimeSpan timeout,
        string what,
        CancellationToken ct
    )
    {
        var result = await _docker.RunAsync(args, ct, timeout).ConfigureAwait(false);
        if (!result.Ok)
        {
            throw new SandboxUnavailableException(
                $"Không {what} cho sandbox (docker {args[0]} {args[1]}): {result.Summary}"
            );
        }
    }

    private async ValueTask CleanupAsync(string proxy, string network)
    {
        var timeout = TimeSpan.FromSeconds(
            Math.Max(5, _options.CurrentValue.Docker.ControlCommandTimeoutSeconds)
        );
        try
        {
            await _docker
                .RunAsync(
                    new[] { "rm", "--force", "--volumes", proxy },
                    CancellationToken.None,
                    timeout
                )
                .ConfigureAwait(false);
            await _docker
                .RunAsync(new[] { "network", "rm", network }, CancellationToken.None, timeout)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(
                ex,
                "Không gỡ được proxy {Proxy}/mạng {Network}; reaper sẽ dọn",
                proxy,
                network
            );
        }
    }
}
