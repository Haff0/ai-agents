using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Tests.AiCli;

public class OllamaCliAdapterTests
{
    private static AiCliRequest Request(
        string model = "llama3.1:8b",
        IReadOnlyList<string>? tools = null
    ) => new("ollama", model, "do the thing", "/work", TimeSpan.FromMinutes(1), tools);

    [Fact]
    public void Name_IsOllama()
    {
        Assert.Equal("ollama", new OllamaCliAdapter().Name);
    }

    [Theory]
    [InlineData("llama3.1:8b")]
    [InlineData("mistral:7b")]
    [InlineData("hf.co/bartowski/Llama-3.2-3B-Instruct-GGUF:Q4_K_M")]
    public void BuildsExpectedArgv_ModelIsPositionalRightAfterRun_PromptViaStdin(string model)
    {
        var invocation = new OllamaCliAdapter().Build(Request(model), new AiCliProviderOptions());

        Assert.Equal("ollama", invocation.Executable);
        Assert.Equal(new[] { "run", model }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
        Assert.Empty(invocation.Env);
    }

    [Fact]
    public void ExtraArgs_AppendedAfterModel_UsesConfiguredExecutable()
    {
        var options = new AiCliProviderOptions
        {
            Executable = "/usr/local/bin/ollama",
            ExtraArgs = { "--nowordwrap" },
        };

        var invocation = new OllamaCliAdapter().Build(Request("mistral:7b"), options);

        Assert.Equal("/usr/local/bin/ollama", invocation.Executable);
        Assert.Equal(new[] { "run", "mistral:7b", "--nowordwrap" }, invocation.Args);
    }

    [Fact]
    public void FallsBackToDefaultModel_WhenRequestModelEmpty()
    {
        var invocation = new OllamaCliAdapter().Build(
            Request(""),
            new AiCliProviderOptions { DefaultModel = "llama3.1:8b" }
        );

        Assert.Equal(new[] { "run", "llama3.1:8b" }, invocation.Args);
    }

    [Fact]
    public void Throws_WhenNoModelAvailable()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new OllamaCliAdapter().Build(Request(" "), new AiCliProviderOptions())
        );

        Assert.Contains("ollama", ex.Message);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("-v")]
    public void ModelStartingWithDash_IsRejected_SoItCannotBecomeAFlag(string model)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new OllamaCliAdapter().Build(Request(model), new AiCliProviderOptions())
        );

        Assert.Contains("ollama", ex.Message);
        Assert.Contains("must not start with '-'", ex.Message);
    }

    [Fact]
    public void AllowedTools_AreNotMapped_AndPromptNeverAppearsInArgv()
    {
        var request = Request(tools: new[] { "Read" }) with { Prompt = "SECRET-PROMPT" };

        var invocation = new OllamaCliAdapter().Build(request, new AiCliProviderOptions());

        Assert.Equal(new[] { "run", "llama3.1:8b" }, invocation.Args);
        Assert.DoesNotContain(invocation.Args, a => a.Contains("SECRET-PROMPT"));
    }
}
