using ConnectAI.Abstractions;
using ConnectAI.Cli;
using ConnectAI.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

public sealed class TextOnlyAiCliTests
{
    private static AiCliRequest Request(string cli = "claude") =>
        new(cli, "probe-model", "create a file and run a command", "", TimeSpan.FromSeconds(10))
        {
            ToolPolicy = AiCliToolPolicy.NoTools,
        };

    [Fact]
    public void Claude_UsesExactlyTheVerifiedProfile()
    {
        var invocation = new ClaudeCliAdapter().Build(Request(), new());
        Assert.Equal(
            new[]
            {
                "-p",
                "--output-format",
                "json",
                "--model",
                "probe-model",
                "--safe-mode",
                "--tools",
                "",
                "--strict-mcp-config",
                "--disable-slash-commands",
                "--no-session-persistence",
                "--no-chrome",
            },
            invocation.Args
        );
        Assert.Empty(invocation.Env);
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("gemini")]
    [InlineData("aider")]
    [InlineData("amazon-q")]
    [InlineData("ollama")]
    [InlineData("llm")]
    public void UnverifiedAdapters_FailClosed(string cli)
    {
        IAiCliAdapter[] adapters =
        [
            new CodexCliAdapter(),
            new GeminiCliAdapter(),
            new AiderCliAdapter(),
            new AmazonQCliAdapter(),
            new OllamaCliAdapter(),
            new LlmCliAdapter(),
        ];
        var adapter = Assert.Single(adapters, a => a.Name == cli);
        Assert.Throws<AiCliToolsCannotBeDisabledException>(() =>
            adapter.Build(Request(cli), new())
        );
    }

    [Fact]
    public void ExtraArgsAndAllowedTools_CannotOverrideProfile()
    {
        var adapter = new ClaudeCliAdapter();
        Assert.Throws<AiCliToolsCannotBeDisabledException>(() =>
            adapter.Build(Request(), new() { ExtraArgs = ["--tools", "Bash"] })
        );
        Assert.Throws<AiCliToolsCannotBeDisabledException>(() =>
            adapter.Build(Request() with { AllowedTools = ["Bash"] }, new())
        );
    }

    [Fact]
    public void Factory_RejectsUnverifiedTextOnlyConnectionBeforeCreatingClient()
    {
        var options = new AiConnectionsOptions();
        options.Connections["chat"] = new()
        {
            Kind = AiConnectionKind.Cli,
            Cli = "codex",
            TextOnly = true,
        };
        var runner = new RecordingRunner();
        var factory = new AiConnectionFactory(
            Options.Create(options),
            new ConfigurationBuilder().Build(),
            new UnusedHttpFactory(),
            new BasicAiTextFilter(),
            new CliConnectionClientFactory(runner, [])
        );
        Assert.Contains(factory.Validate("chat"), e => e.Contains("TextOnly"));
        Assert.Throws<InvalidOperationException>(() => factory.Get("chat"));
        Assert.Equal(0, runner.Calls);
        options.Connections["chat"].Cli = "claude";
        Assert.Empty(factory.Validate("chat"));
    }

    [Fact]
    public void NoTools_IgnoresRequestAndAdapterEnvironmentOverrides()
    {
        var request = Request() with
        {
            Env = new Dictionary<string, string> { ["PATH"] = "request-override" },
        };
        var invocation = new AiCliInvocation(
            "claude",
            [],
            "hi",
            new Dictionary<string, string> { ["PATH"] = "adapter-override" }
        );
        var env = ProcessAiCliRunner.BuildEnvironment(new(), request, invocation);
        Assert.Equal(Environment.GetEnvironmentVariable("PATH"), env["PATH"]);
    }

    [Fact]
    public void NoTools_ExcludesHaffSecretsEvenIfWhitelistedOrSuppliedByRequest()
    {
        string[] keys = ["RocketChat__ContentKey", "HAFF_TEST_PAT", "ConnectionStrings__Main"];
        var prior = keys.ToDictionary(k => k, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var key in keys)
                Environment.SetEnvironmentVariable(key, "synthetic-secret");
            var request = Request() with
            {
                Env = keys.ToDictionary(k => k, _ => "synthetic-secret"),
            };
            var invocation = new ClaudeCliAdapter().Build(request, new());
            var env = ProcessAiCliRunner.BuildEnvironment(
                new() { EnvWhitelist = keys.ToList() },
                request,
                invocation
            );
            foreach (var key in keys)
                Assert.DoesNotContain(key, env.Keys);
        }
        finally
        {
            foreach (var key in keys)
                Environment.SetEnvironmentVariable(key, prior[key]);
        }
    }

    [Fact]
    public async Task TextClient_SendsNoToolsAndEmptyWorkspace_AndRemovesWorkspace()
    {
        var runner = new RecordingRunner();
        var client = new CliTextGenerationClient(
            runner,
            new()
            {
                Cli = "claude",
                Model = "probe-model",
                TextOnly = true,
            },
            null
        );
        var result = await client.GenerateAsync(new("hello"));
        Assert.Equal("reply", result.Text);
        Assert.NotNull(runner.Request);
        Assert.Equal(AiCliToolPolicy.NoTools, runner.Request.ToolPolicy);
        Assert.Null(runner.Request.AllowedTools);
        Assert.Null(runner.Request.Env);
        Assert.False(Directory.Exists(runner.Request.WorkDir));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(-1, true)]
    public async Task CliFailure_DoesNotExposeStderrOrRetry(int exitCode, bool timedOut)
    {
        var runner = new RecordingRunner
        {
            Result = new(
                exitCode,
                "",
                "fake-secret https://login.invalid",
                timedOut,
                TimeSpan.Zero,
                false
            ),
        };
        var client = new CliTextGenerationClient(
            runner,
            new()
            {
                Cli = "claude",
                Model = "m",
                TextOnly = true,
            },
            null
        );
        var error = await Assert.ThrowsAsync<AiProviderException>(() =>
            client.GenerateAsync(new("hi"))
        );
        Assert.DoesNotContain("fake-secret", error.ToString());
        Assert.DoesNotContain("login.invalid", error.ToString());
        Assert.Equal(1, runner.Calls);
    }

    [Theory]
    [InlineData("Please login at https://login.invalid/private")]
    [InlineData("{\"is_error\":true,\"result\":\"Please login at https://login.invalid/private\"}")]
    public async Task TextOnly_InvalidOrErrorEnvelopeNeverBecomesAChatAnswer(string stdout)
    {
        var runner = new RecordingRunner
        {
            Result = new(0, stdout, "", false, TimeSpan.Zero, false),
        };
        var client = new CliTextGenerationClient(
            runner,
            new()
            {
                Cli = "claude",
                Model = "m",
                TextOnly = true,
            },
            null
        );
        var error = await Assert.ThrowsAsync<AiProviderException>(() =>
            client.GenerateAsync(new("hi"))
        );
        Assert.DoesNotContain("login.invalid", error.ToString());
        Assert.Equal(1, runner.Calls);
    }

    private sealed class UnusedHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            throw new InvalidOperationException("HTTP must not be used");
    }

    private sealed class RecordingRunner : IAiCliRunner
    {
        public AiCliRequest? Request { get; private set; }
        public int Calls { get; private set; }
        public AiCliResult Result { get; init; } =
            new(0, "{\"result\":\"reply\"}", "", false, TimeSpan.Zero, false);

        public Task<AiCliResult> RunAsync(AiCliRequest request, CancellationToken ct)
        {
            Calls++;
            Request = request;
            Assert.True(Directory.Exists(request.WorkDir));
            Assert.Empty(Directory.EnumerateFileSystemEntries(request.WorkDir));
            return Task.FromResult(Result);
        }
    }
}
