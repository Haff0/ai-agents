using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Infrastructure.Sandbox;
using Hrm.Infrastructure.Sandbox.Docker;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hrm.Tests.Sandbox;

public class DockerEgressUnitTests
{
    private static DockerEgress Create(FakeDockerCli docker) =>
        new(
            docker,
            new StaticOptionsMonitor<SandboxOptions>(
                new SandboxOptions { Docker = { ProxyStartTimeoutSeconds = 1 } }
            ),
            NullLogger<DockerEgress>.Instance
        );

    private static DockerCliResult ReadyLogs(string[] call) =>
        call[0] == "logs"
            ? new DockerCliResult(0, "{\"event\":\"ready\",\"port\":3128}\n", string.Empty)
            : new DockerCliResult(0, string.Empty, string.Empty);

    [Fact]
    public async Task Start_CreatesInternalNetwork_RunsProxy_ConnectsIt_ThenWaitsForReady()
    {
        var docker = new FakeDockerCli(ReadyLogs);
        var egress = Create(docker);

        var session = await egress.StartAsync(
            "abc123",
            new[] { "api.anthropic.com" },
            1_900_000_000,
            CancellationToken.None
        );

        var verbs = docker.Calls.Select(c => string.Join(' ', c.Take(2))).ToList();
        Assert.Equal(new[] { "network create", "run -d", "network connect", "logs --tail" }, verbs);
        Assert.Equal("hrm-sbx-net-abc123", session.Network);
        Assert.Equal("http://hrm-sbx-proxy-abc123:3128", session.ProxyUrl);

        var networkCreate = docker.Calls[0];
        Assert.Contains("--internal", networkCreate);
        Assert.Contains("hrm.sandbox=1", networkCreate);
        Assert.Contains("hrm.sandbox.run=abc123", networkCreate);
        Assert.Equal(
            new[] { "network", "connect", "hrm-sbx-net-abc123", "hrm-sbx-proxy-abc123" },
            docker.Calls[2]
        );
    }

    [Fact]
    public void ProxyRunArgs_AreHardened_AndCarryTheAllowlist()
    {
        var args = DockerEgress.BuildProxyRunArgs(
            "abc",
            new[] { "api.anthropic.com", "*.example.com" },
            123,
            "img:1",
            3128
        );
        var text = string.Join(' ', args);

        Assert.Contains("--read-only", args);
        Assert.Contains("--cap-drop ALL", text);
        Assert.Contains("--security-opt no-new-privileges:true", text);
        Assert.Contains("--user 65534:65534", text);
        Assert.Contains("--pull never", text);
        Assert.Contains("ALLOWED_DOMAINS=api.anthropic.com,*.example.com", args);
        Assert.Contains("ALLOWED_PORTS=443", args);
        Assert.Contains("hrm.sandbox.kind=proxy", args);
        Assert.Contains("hrm.sandbox.deadline=123", args);
        Assert.DoesNotContain("-v", args);
        Assert.DoesNotContain("--mount", args);
        Assert.Equal(
            new[] { "--entrypoint", "node", "img:1", "/opt/sandbox/filter-proxy.js" },
            args.TakeLast(4)
        );
    }

    [Fact]
    public void ProxyRunArgs_RefuseAnEmptyAllowlist()
    {
        Assert.Throws<SandboxPolicyViolationException>(() =>
            DockerEgress.BuildProxyRunArgs("abc", Array.Empty<string>(), 1, "img", 3128)
        );
    }

    [Fact]
    public async Task Start_WhenNetworkCannotBeCreated_FailsAndCleansUp()
    {
        var docker = new FakeDockerCli(call =>
            call[0] == "network" && call[1] == "create"
                ? new DockerCliResult(1, string.Empty, "permission denied")
                : new DockerCliResult(0, string.Empty, string.Empty)
        );
        var egress = Create(docker);

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            egress.StartAsync("abc", new[] { "api.anthropic.com" }, 1, CancellationToken.None)
        );

        Assert.Contains("permission denied", ex.Message);
        Assert.True(docker.Called("rm", "--force", "--volumes", "hrm-sbx-proxy-abc"));
        Assert.True(docker.Called("network", "rm", "hrm-sbx-net-abc"));
    }

    [Fact]
    public async Task Start_WhenProxyNeverBecomesReady_FailsAndCleansUp()
    {
        var docker = new FakeDockerCli(call =>
            call[0] == "logs"
                ? new DockerCliResult(0, "starting...\n", string.Empty)
                : new DockerCliResult(0, string.Empty, string.Empty)
        );
        var egress = Create(docker);

        var ex = await Assert.ThrowsAsync<SandboxUnavailableException>(() =>
            egress.StartAsync("abc", new[] { "api.anthropic.com" }, 1, CancellationToken.None)
        );

        Assert.Contains("không sẵn sàng", ex.Message);
        Assert.True(docker.Called("network", "rm", "hrm-sbx-net-abc"));
    }

    [Fact]
    public async Task Session_ReadsBlockedConnectionsFromProxyLogs_AndDisposeRemovesProxyThenNetwork()
    {
        var logs = string.Join(
            '\n',
            "{\"event\":\"ready\",\"port\":3128}",
            "{\"ts\":\"t\",\"event\":\"allowed\",\"host\":\"api.anthropic.com\",\"port\":443}",
            "{\"ts\":\"t\",\"event\":\"blocked\",\"host\":\"evil.example.com\",\"port\":443,\"reason\":\"not-allowlisted\"}",
            "not json at all",
            "{\"event\":\"blocked\",\"host\":\"169.254.169.254\",\"port\":443,\"reason\":\"private-address\"}"
        );
        var docker = new FakeDockerCli(call =>
            call[0] == "logs"
                ? new DockerCliResult(0, logs, string.Empty)
                : new DockerCliResult(0, string.Empty, string.Empty)
        );
        var session = await Create(docker)
            .StartAsync("abc", new[] { "api.anthropic.com" }, 1, CancellationToken.None);

        var blocked = await session.CollectBlockedAsync(CancellationToken.None);
        await session.DisposeAsync();

        Assert.Equal(2, blocked.Count);
        Assert.Contains(
            blocked,
            b => b.Host == "evil.example.com" && b.Port == 443 && b.Reason == "not-allowlisted"
        );
        Assert.Contains(blocked, b => b.Host == "169.254.169.254" && b.Reason == "private-address");
        var lastTwo = docker.Calls.TakeLast(2).Select(c => string.Join(' ', c)).ToList();
        Assert.Equal("rm --force --volumes hrm-sbx-proxy-abc", lastTwo[0]);
        Assert.Equal("network rm hrm-sbx-net-abc", lastTwo[1]);
    }

    [Fact]
    public void ParseBlocked_IgnoresNoiseAndAllowedEvents()
    {
        var blocked = DockerEgress.ParseBlocked(
            "garbage\n{\"event\":\"allowed\",\"host\":\"a\"}\n{\"event\":\"blocked\"}\n"
        );

        var item = Assert.Single(blocked);
        Assert.Equal(string.Empty, item.Host);
        Assert.Equal("blocked", item.Reason);
    }
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class NodeFactAttribute : FactAttribute
{
    private static readonly Lazy<bool> HasNode = new(() =>
        ProbeProcess.Run("node", "--version").ExitCode == 0
    );

    public NodeFactAttribute()
    {
        if (!HasNode.Value)
        {
            Skip = "Bỏ qua: không có node trên PATH";
        }
    }
}

/// <summary>Chạy chính file docker/ai-cli-runner/proxy/filter-proxy.js bằng node và kiểm hành vi lọc domain.</summary>
public class FilterProxyScriptTests
{
    private static string ScriptPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName,
                "docker",
                "ai-cli-runner",
                "proxy",
                "filter-proxy.js"
            );
            if (File.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException(
            "Không tìm thấy docker/ai-cli-runner/proxy/filter-proxy.js từ "
                + AppContext.BaseDirectory
        );
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class ProxyProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly List<string> _lines = new();
        private readonly TaskCompletionSource _ready = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public ProxyProcess(int port, IDictionary<string, string> env)
        {
            Port = port;
            var psi = new ProcessStartInfo("node")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(ScriptPath());
            psi.Environment["PROXY_PORT"] = port.ToString();
            psi.Environment["PROXY_HOST"] = "127.0.0.1";
            foreach (var (key, value) in env)
            {
                psi.Environment[key] = value;
            }

            _process = new Process { StartInfo = psi };
            _process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null)
                {
                    return;
                }

                lock (_lines)
                {
                    _lines.Add(e.Data);
                }

                if (e.Data.Contains("\"event\":\"ready\""))
                {
                    _ready.TrySetResult();
                }
            };
            _process.Start();
            _process.BeginOutputReadLine();
        }

        public int Port { get; }

        public Task ReadyAsync() => _ready.Task.WaitAsync(TimeSpan.FromSeconds(15));

        public List<string> Lines()
        {
            lock (_lines)
            {
                return _lines.ToList();
            }
        }

        public async Task<string> ConnectAsync(string authority)
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, Port);
            var stream = client.GetStream();
            var request = Encoding.ASCII.GetBytes(
                $"CONNECT {authority} HTTP/1.1\r\nHost: {authority}\r\n\r\n"
            );
            await stream.WriteAsync(request);
            var buffer = new byte[512];
            var read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            return Encoding.ASCII.GetString(buffer, 0, read).Split("\r\n")[0];
        }

        public ValueTask DisposeAsync()
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }

            _process.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static async Task<ProxyProcess> StartAsync(IDictionary<string, string> env)
    {
        var proxy = new ProxyProcess(FreePort(), env);
        await proxy.ReadyAsync();
        return proxy;
    }

    [NodeFact]
    public async Task DomainOutsideAllowlist_IsRefusedWith403_AndLogged()
    {
        await using var proxy = await StartAsync(
            new Dictionary<string, string> { ["ALLOWED_DOMAINS"] = "api.anthropic.com" }
        );

        var status = await proxy.ConnectAsync("evil.example.com:443");

        Assert.Equal("HTTP/1.1 403 Forbidden", status);
        await Task.Delay(200);
        Assert.Contains(
            proxy.Lines(),
            l =>
                l.Contains("\"event\":\"blocked\"")
                && l.Contains("evil.example.com")
                && l.Contains("not-allowlisted")
        );
    }

    [NodeFact]
    public async Task IpLiteralAndNonAllowedPort_AreRefused()
    {
        await using var proxy = await StartAsync(
            new Dictionary<string, string> { ["ALLOWED_DOMAINS"] = "api.anthropic.com" }
        );

        Assert.Equal("HTTP/1.1 403 Forbidden", await proxy.ConnectAsync("169.254.169.254:443"));
        Assert.Equal("HTTP/1.1 403 Forbidden", await proxy.ConnectAsync("api.anthropic.com:22"));
    }

    private static string EvalNode(string allowed, string expression)
    {
        var script = ScriptPath().Replace('\\', '/');
        var (code, output) = ProbeProcess.Run(
            "node",
            new[]
            {
                "-e",
                $"const p = require('{script}'); console.log(JSON.stringify({expression}));",
            },
            new Dictionary<string, string> { ["ALLOWED_DOMAINS"] = allowed }
        );
        Assert.Equal(0, code);
        return output;
    }

    [NodeFact]
    public void Matching_WildcardCoversSubdomainsOnly_NotTheApexOrLookalikes()
    {
        var output = EvalNode(
            "*.example.com,api.anthropic.com",
            "['a.example.com', 'x.y.example.com', 'example.com', 'a.example.com.evil.com', 'badexample.com', "
                + "'API.ANTHROPIC.COM', 'api.anthropic.com.', 'sub.api.anthropic.com'].map(h => p.hostAllowed(h))"
        );

        Assert.Equal("[true,true,false,false,false,true,true,false]", output);
    }

    [NodeFact]
    public void PrivateAddressDetection_CoversMetadataLoopbackAndMappedIpv6()
    {
        var output = EvalNode(
            "x.example.com",
            "['127.0.0.1','10.1.2.3','172.16.0.1','172.32.0.1','192.168.1.1','169.254.169.254','100.64.0.1','8.8.8.8',"
                + "'::1','fd00::1','fe80::1','::ffff:10.0.0.1','::ffff:8.8.8.8','2606:4700::1111','not-an-ip'].map(a => p.isPrivateAddress(a))"
        );

        Assert.Equal(
            "[true,true,true,false,true,true,true,false,true,true,true,true,false,false,true]",
            output
        );
    }

    [NodeFact]
    public async Task AllowlistedDomainPointingAtPrivateAddress_IsRefused_Ssrf()
    {
        var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        try
        {
            var upstreamPort = ((IPEndPoint)upstream.LocalEndpoint).Port;
            await using var proxy = await StartAsync(
                new Dictionary<string, string>
                {
                    ["ALLOWED_DOMAINS"] = "127.0.0.1",
                    ["ALLOWED_PORTS"] = upstreamPort.ToString(),
                }
            );

            var status = await proxy.ConnectAsync($"127.0.0.1:{upstreamPort}");

            Assert.Equal("HTTP/1.1 403 Forbidden", status);
            await Task.Delay(200);
            Assert.Contains(proxy.Lines(), l => l.Contains("private-address"));
        }
        finally
        {
            upstream.Stop();
        }
    }

    [NodeFact]
    public async Task AllowlistedDomain_IsTunnelled()
    {
        var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        var echoTask = Task.Run(async () =>
        {
            using var client = await upstream.AcceptTcpClientAsync();
            var stream = client.GetStream();
            var buffer = new byte[64];
            var read = await stream.ReadAsync(buffer);
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes("echo:" + Encoding.ASCII.GetString(buffer, 0, read))
            );
        });
        try
        {
            var upstreamPort = ((IPEndPoint)upstream.LocalEndpoint).Port;
            await using var proxy = await StartAsync(
                new Dictionary<string, string>
                {
                    ["ALLOWED_DOMAINS"] = "127.0.0.1",
                    ["ALLOWED_PORTS"] = upstreamPort.ToString(),
                    ["TEST_ALLOW_LOOPBACK_UPSTREAM"] = "1",
                }
            );

            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
            var stream = client.GetStream();
            await stream.WriteAsync(
                Encoding.ASCII.GetBytes(
                    $"CONNECT 127.0.0.1:{upstreamPort} HTTP/1.1\r\nHost: x\r\n\r\n"
                )
            );
            var header = new byte[39];
            var total = 0;
            while (total < header.Length)
            {
                var n = await stream
                    .ReadAsync(header.AsMemory(total))
                    .AsTask()
                    .WaitAsync(TimeSpan.FromSeconds(10));
                if (n == 0)
                {
                    break;
                }

                total += n;
            }

            Assert.StartsWith(
                "HTTP/1.1 200 Connection Established",
                Encoding.ASCII.GetString(header, 0, total)
            );

            await stream.WriteAsync(Encoding.ASCII.GetBytes("ping"));
            var reply = new byte[16];
            var replyLength = await stream
                .ReadAsync(reply)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("echo:ping", Encoding.ASCII.GetString(reply, 0, replyLength));
            await echoTask;
        }
        finally
        {
            upstream.Stop();
        }
    }

    [NodeFact]
    public async Task PlainHttpRequests_AreRefused()
    {
        await using var proxy = await StartAsync(
            new Dictionary<string, string> { ["ALLOWED_DOMAINS"] = "api.anthropic.com" }
        );
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port);
        var stream = client.GetStream();

        await stream.WriteAsync(
            Encoding.ASCII.GetBytes(
                "GET http://api.anthropic.com/ HTTP/1.1\r\nHost: api.anthropic.com\r\n\r\n"
            )
        );
        var buffer = new byte[256];
        var read = await stream.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buffer, 0, read));
    }
}
