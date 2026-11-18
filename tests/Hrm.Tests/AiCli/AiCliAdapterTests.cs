using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Tests.AiCli;

public class AiCliAdapterTests
{
    private static AiCliRequest Request(
        string cli,
        string model = "m-1",
        IReadOnlyList<string>? tools = null
    ) => new(cli, model, "do the thing", "/work", TimeSpan.FromMinutes(1), tools);

    [Fact]
    public void Claude_BuildsExpectedArgv_PromptViaStdin()
    {
        var invocation = new ClaudeCliAdapter().Build(
            Request("claude"),
            new AiCliProviderOptions()
        );

        Assert.Equal("claude", invocation.Executable);
        Assert.Equal(new[] { "-p", "--output-format", "json", "--model", "m-1" }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
        Assert.Empty(invocation.Env);
    }

    [Fact]
    public void Claude_AddsAllowedToolsAndExtraArgs_UsesConfiguredExecutable()
    {
        var options = new AiCliProviderOptions
        {
            Executable = "/opt/claude",
            ExtraArgs = { "--max-turns", "5" },
        };

        var invocation = new ClaudeCliAdapter().Build(
            Request("claude", tools: new[] { "Read", "Edit" }),
            options
        );

        Assert.Equal("/opt/claude", invocation.Executable);
        Assert.Equal(
            new[]
            {
                "-p",
                "--output-format",
                "json",
                "--model",
                "m-1",
                "--allowedTools",
                "Read,Edit",
                "--max-turns",
                "5",
            },
            invocation.Args
        );
    }

    [Fact]
    public void Claude_FallsBackToDefaultModel()
    {
        var invocation = new ClaudeCliAdapter().Build(
            Request("claude", model: ""),
            new AiCliProviderOptions { DefaultModel = "claude-sonnet-5-5" }
        );

        Assert.Equal(
            new[] { "-p", "--output-format", "json", "--model", "claude-sonnet-5-5" },
            invocation.Args
        );
    }

    [Fact]
    public void Codex_BuildsExpectedArgv_StdinDashLast()
    {
        var options = new AiCliProviderOptions { ExtraArgs = { "--full-auto" } };

        var invocation = new CodexCliAdapter().Build(
            Request("codex", tools: new[] { "ignored" }),
            options
        );

        Assert.Equal("codex", invocation.Executable);
        Assert.Equal(new[] { "exec", "--model", "m-1", "--full-auto", "-" }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
    }

    [Fact]
    public void Gemini_BuildsExpectedArgv()
    {
        var invocation = new GeminiCliAdapter().Build(
            Request("gemini"),
            new AiCliProviderOptions()
        );

        Assert.Equal("gemini", invocation.Executable);
        Assert.Equal(new[] { "--model", "m-1", "-p" }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
    }

    [Fact]
    public void Adapter_Throws_WhenNoModelAvailable()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new GeminiCliAdapter().Build(Request("gemini", model: " "), new AiCliProviderOptions())
        );
        Assert.Contains("gemini", ex.Message);
    }

    [Fact]
    public void Adapters_PromptNeverAppearsInArgv()
    {
        var request = Request("x") with { Prompt = "SECRET-PROMPT" };
        IAiCliAdapter[] adapters =
        {
            new ClaudeCliAdapter(),
            new CodexCliAdapter(),
            new GeminiCliAdapter(),
        };

        foreach (var adapter in adapters)
        {
            var invocation = adapter.Build(request, new AiCliProviderOptions());
            Assert.DoesNotContain(invocation.Args, a => a.Contains("SECRET-PROMPT"));
        }
    }
}
