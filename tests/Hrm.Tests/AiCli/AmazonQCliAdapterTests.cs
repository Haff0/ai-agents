using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Tests.AiCli;

public class AmazonQCliAdapterTests
{
    private static AiCliRequest Request(string model = "", IReadOnlyList<string>? tools = null) =>
        new("amazon-q", model, "do the thing", "/work", TimeSpan.FromMinutes(1), tools);

    [Fact]
    public void Name_IsAmazonQ()
    {
        Assert.Equal("amazon-q", new AmazonQCliAdapter().Name);
    }

    [Fact]
    public void BuildsExpectedArgv_PromptViaStdin()
    {
        var invocation = new AmazonQCliAdapter().Build(Request(), new AiCliProviderOptions());

        Assert.Equal("q", invocation.Executable);
        Assert.Equal(new[] { "chat", "--no-interactive" }, invocation.Args);
        Assert.Equal("do the thing", invocation.StdinText);
        Assert.Empty(invocation.Env);
    }

    [Fact]
    public void ExtraArgs_AppendedAfterNoInteractive_UsesConfiguredExecutable()
    {
        var options = new AiCliProviderOptions
        {
            Executable = "/usr/local/bin/q",
            ExtraArgs = { "--trust-all-tools" },
        };

        var invocation = new AmazonQCliAdapter().Build(Request(), options);

        Assert.Equal("/usr/local/bin/q", invocation.Executable);
        Assert.Equal(new[] { "chat", "--no-interactive", "--trust-all-tools" }, invocation.Args);
    }

    [Fact]
    public void RequestModel_IsRejected_NotSilentlyIgnored()
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            new AmazonQCliAdapter().Build(
                Request(model: "claude-sonnet-5-5"),
                new AiCliProviderOptions()
            )
        );

        Assert.Contains("amazon-q", ex.Message);
        Assert.Contains("does not support model selection", ex.Message);
        Assert.Contains("claude-sonnet-5-5", ex.Message);
    }

    [Fact]
    public void ConfiguredDefaultModel_IsRejectedToo()
    {
        var ex = Assert.Throws<NotSupportedException>(() =>
            new AmazonQCliAdapter().Build(
                Request(),
                new AiCliProviderOptions { DefaultModel = "gpt-4o" }
            )
        );

        Assert.Contains("gpt-4o", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankModel_IsTreatedAsNoModel(string model)
    {
        var invocation = new AmazonQCliAdapter().Build(
            Request(model),
            new AiCliProviderOptions { DefaultModel = " " }
        );

        Assert.Equal(new[] { "chat", "--no-interactive" }, invocation.Args);
    }

    [Fact]
    public void AllowedTools_AreNotMapped()
    {
        var invocation = new AmazonQCliAdapter().Build(
            Request(tools: new[] { "Read", "Edit" }),
            new AiCliProviderOptions()
        );

        Assert.Equal(new[] { "chat", "--no-interactive" }, invocation.Args);
    }

    [Fact]
    public void PromptNeverAppearsInArgv()
    {
        var request = Request() with { Prompt = "SECRET-PROMPT" };

        var invocation = new AmazonQCliAdapter().Build(request, new AiCliProviderOptions());

        Assert.DoesNotContain(invocation.Args, a => a.Contains("SECRET-PROMPT"));
        Assert.Equal("SECRET-PROMPT", invocation.StdinText);
    }
}
