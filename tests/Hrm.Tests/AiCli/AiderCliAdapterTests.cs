using Hrm.Application.Abstractions.AiCli;

namespace Hrm.Tests.AiCli;

public class AiderCliAdapterTests
{
    private static AiCliRequest Request(
        string prompt = "do the thing",
        string model = "gpt-4o",
        IReadOnlyList<string>? tools = null
    ) => new("aider", model, prompt, "/work", TimeSpan.FromMinutes(1), tools);

    [Fact]
    public void Name_IsAider()
    {
        Assert.Equal("aider", new AiderCliAdapter().Name);
    }

    [Fact]
    public void BuildsExpectedArgv_PromptViaMessageFlag_NoStdin()
    {
        var invocation = new AiderCliAdapter().Build(Request(), new AiCliProviderOptions());

        Assert.Equal("aider", invocation.Executable);
        Assert.Equal(
            new[]
            {
                "--yes",
                "--no-auto-commits",
                "--message",
                "do the thing",
                "--model",
                "gpt-4o",
            },
            invocation.Args
        );
        Assert.Null(invocation.StdinText);
        Assert.Empty(invocation.Env);
    }

    [Theory]
    [InlineData("fix the bug in `Foo.cs` && rm -rf / ; echo \"done\" | cat")]
    [InlineData("line one\nline two\r\n\ttabbed 'single' \"double\" $HOME %PATH%")]
    [InlineData("Sửa lỗi tiếng Việt: đường dẫn C:\\Users\\a b\\x.cs 日本語")]
    [InlineData("--yes --model evil --message injected")]
    [InlineData("   leading and trailing spaces   ")]
    public void Prompt_WithSpacesAndSpecialCharacters_IsOneUntouchedArgumentAfterMessage(
        string prompt
    )
    {
        var invocation = new AiderCliAdapter().Build(Request(prompt), new AiCliProviderOptions());

        Assert.Equal(
            new[] { "--yes", "--no-auto-commits", "--message", prompt, "--model", "gpt-4o" },
            invocation.Args
        );
        Assert.Single(invocation.Args, a => a == prompt);
        Assert.Null(invocation.StdinText);
    }

    [Fact]
    public void ExtraArgs_AppendedAfterModel_UsesConfiguredExecutable()
    {
        var options = new AiCliProviderOptions
        {
            Executable = "/opt/aider/bin/aider",
            ExtraArgs = { "--no-pretty", "--map-tokens", "0" },
        };

        var invocation = new AiderCliAdapter().Build(Request(), options);

        Assert.Equal("/opt/aider/bin/aider", invocation.Executable);
        Assert.Equal(
            new[]
            {
                "--yes",
                "--no-auto-commits",
                "--message",
                "do the thing",
                "--model",
                "gpt-4o",
                "--no-pretty",
                "--map-tokens",
                "0",
            },
            invocation.Args
        );
    }

    [Fact]
    public void FallsBackToDefaultModel_WhenRequestModelEmpty()
    {
        var invocation = new AiderCliAdapter().Build(
            Request(model: ""),
            new AiCliProviderOptions { DefaultModel = "sonnet" }
        );

        Assert.Equal("sonnet", invocation.Args[^1]);
    }

    [Fact]
    public void Throws_WhenNoModelAvailable()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AiderCliAdapter().Build(Request(model: " "), new AiCliProviderOptions())
        );

        Assert.Contains("aider", ex.Message);
    }

    [Fact]
    public void AllowedTools_AreNotMapped()
    {
        var invocation = new AiderCliAdapter().Build(
            Request(tools: new[] { "Read", "Edit" }),
            new AiCliProviderOptions()
        );

        Assert.DoesNotContain(invocation.Args, a => a.Contains("Read") || a.Contains("Edit"));
        Assert.Equal(6, invocation.Args.Count);
    }

    [Fact]
    public void Prompt_ExceedingArgvLimit_IsRejectedWithClearMessage()
    {
        var prompt = new string('x', AiderCliAdapter.MaxPromptBytes + 1);

        var ex = Assert.Throws<InvalidOperationException>(() =>
            new AiderCliAdapter().Build(Request(prompt), new AiCliProviderOptions())
        );

        Assert.Contains("aider", ex.Message);
        Assert.Contains("command-line argument", ex.Message);
    }

    [Fact]
    public void Prompt_AtArgvLimit_IsAccepted()
    {
        var prompt = new string('x', AiderCliAdapter.MaxPromptBytes);

        var invocation = new AiderCliAdapter().Build(Request(prompt), new AiCliProviderOptions());

        Assert.Equal(prompt, invocation.Args[3]);
    }

    [Fact]
    public void Prompt_LimitCountsUtf8Bytes_NotCharacters()
    {
        // 'ế' là 3 byte UTF-8: ít ký tự hơn giới hạn nhưng vượt giới hạn byte.
        var prompt = new string('ế', (AiderCliAdapter.MaxPromptBytes / 3) + 1);
        Assert.True(prompt.Length < AiderCliAdapter.MaxPromptBytes);

        Assert.Throws<InvalidOperationException>(() =>
            new AiderCliAdapter().Build(Request(prompt), new AiCliProviderOptions())
        );
    }
}
