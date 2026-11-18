using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Tests.AiCli;

public class LlmCliAdapterTests
{
    private static AiCliRequest Request(
        string model = "gpt-4o",
        IReadOnlyList<string>? tools = null
    ) => new("llm", model, "do the thing", "/work", TimeSpan.FromMinutes(1), tools);

    [Fact]
    public void Name_IsLlm()
    {
        Assert.Equal("llm", new LlmCliAdapter().Name);
    }

    [Theory]
    [InlineData("gpt-4o")]
    [InlineData("claude-3-5-sonnet-20241022")]
    public void BuildsExpectedArgv_ModelFlag_PromptViaStdin(string model)
    {
        var invocation = new LlmCliAdapter().Build(Request(model), new AiCliProviderOptions());

        Assert.Equal("llm", invocation.Executable);
        Assert.Equal(new[] { "--model", model }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
        Assert.Empty(invocation.Env);
    }

    [Fact]
    public void ExtraArgs_AppendedAfterModel_UsesConfiguredExecutable()
    {
        var options = new AiCliProviderOptions
        {
            Executable = "/home/ci/.local/bin/llm",
            ExtraArgs = { "--no-log", "-o", "temperature", "0" },
        };

        var invocation = new LlmCliAdapter().Build(Request(), options);

        Assert.Equal("/home/ci/.local/bin/llm", invocation.Executable);
        Assert.Equal(
            new[] { "--model", "gpt-4o", "--no-log", "-o", "temperature", "0" },
            invocation.Args
        );
    }

    [Fact]
    public void FallsBackToDefaultModel_WhenRequestModelEmpty()
    {
        var invocation = new LlmCliAdapter().Build(
            Request(""),
            new AiCliProviderOptions { DefaultModel = "gpt-4o" }
        );

        Assert.Equal(new[] { "--model", "gpt-4o" }, invocation.Args);
    }

    [Fact]
    public void Throws_WhenNoModelAvailable()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new LlmCliAdapter().Build(Request(" "), new AiCliProviderOptions())
        );

        Assert.Contains("llm", ex.Message);
    }

    [Fact]
    public void AllowedTools_AreNotMapped_AndPromptNeverAppearsInArgv()
    {
        var request = Request(tools: new[] { "Read" }) with { Prompt = "SECRET-PROMPT" };

        var invocation = new LlmCliAdapter().Build(request, new AiCliProviderOptions());

        Assert.Equal(new[] { "--model", "gpt-4o" }, invocation.Args);
        Assert.DoesNotContain(invocation.Args, a => a.Contains("SECRET-PROMPT"));
        Assert.Equal("SECRET-PROMPT", invocation.StdinText);
    }
}
