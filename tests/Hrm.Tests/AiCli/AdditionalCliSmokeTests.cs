using Hrm.Application.Abstractions.AiCli;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

/// <summary>
/// [Fact] bị bỏ qua trừ khi <c>HRM_MANUAL_CLI=1</c> VÀ executable có trong PATH
/// (CLI thật, tài khoản thật, tốn token hoặc cần model cục bộ).
/// </summary>
public sealed class ManualCliFactAttribute : FactAttribute
{
    public ManualCliFactAttribute(string executable)
    {
        if (Environment.GetEnvironmentVariable("HRM_MANUAL_CLI") != "1")
        {
            Skip =
                "Manual smoke test: set HRM_MANUAL_CLI=1 with the CLI installed and authenticated.";
        }
        else if (!IsOnPath(executable))
        {
            Skip = $"Manual smoke test: '{executable}' is not on PATH.";
        }
    }

    internal static bool IsOnPath(string executable)
    {
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT").Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries
            )
            : new[] { string.Empty };

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                try
                {
                    if (File.Exists(Path.Combine(dir.Trim('"'), executable + ext)))
                    {
                        return true;
                    }
                }
                catch (ArgumentException)
                {
                    // Phần tử PATH không hợp lệ: bỏ qua.
                }
            }
        }

        return false;
    }
}

/// <summary>
/// Smoke test thủ công cho 4 adapter bổ sung (plan 039). Chạy CLI thật qua <see cref="ProcessAiCliRunner"/>.
/// <para>Cách chạy (ví dụ aider): <c>HRM_MANUAL_CLI=1 dotnet test --filter "Category=Manual&amp;CliName=aider"</c>
/// (PowerShell: <c>$env:HRM_MANUAL_CLI=1</c>). Cần CLI trong PATH và đã xác thực: khóa API qua biến môi trường
/// (<c>OPENAI_API_KEY</c>, <c>ANTHROPIC_API_KEY</c>, <c>GEMINI_API_KEY</c>, <c>AWS_*</c>), Ollama đang chạy và đã <c>ollama pull</c> model.
/// Ghi đè model bằng <c>HRM_MANUAL_CLI_MODEL</c>.</para>
/// <para>Phiên bản CLI ĐÃ kiểm chứng: <b>chưa có</b> (chưa chạy trên máy có CLI thật). Khi chạy được, ghi phiên bản
/// (<c>&lt;cli&gt; --version</c>) và ngày vào mục "Nhật ký thay đổi" của documentation/plans/done-unverified/039-additional-ai-cli-adapters/039-additional-ai-cli-adapters.md; cờ CLI có thể đổi theo
/// phiên bản, khi lệch hãy sửa adapter hoặc <c>ExtraArgs</c>.</para>
/// <para>Prompt dùng phép tính thay vì "echo hello": Aider in lại prompt ra stdout nên kiểm tra "hello" sẽ luôn đúng.</para>
/// </summary>
public class AdditionalCliSmokeTests
{
    private const string Prompt = "What is 6 multiplied by 7? Reply with only the number.";

    private sealed class FixedMonitor : IOptionsMonitor<AiCliOptions>
    {
        public FixedMonitor(AiCliOptions value) => CurrentValue = value;

        public AiCliOptions CurrentValue { get; }

        public AiCliOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }

    private static async Task AssertAnswers42Async(
        IAiCliAdapter adapter,
        string executable,
        string defaultModel,
        string[] extraArgs,
        string[] envWhitelist
    )
    {
        var model = Environment.GetEnvironmentVariable("HRM_MANUAL_CLI_MODEL");
        var options = new AiCliOptions();
        options.Providers[adapter.Name] = new AiCliProviderOptions
        {
            Executable = executable,
            DefaultModel = defaultModel,
            ExtraArgs = extraArgs.ToList(),
            EnvWhitelist = envWhitelist.ToList(),
        };
        var runner = new ProcessAiCliRunner(
            new FixedMonitor(options),
            new[] { adapter },
            NullLogger<ProcessAiCliRunner>.Instance
        );

        var workDir = Directory.CreateTempSubdirectory("hrm-smoke-").FullName;
        try
        {
            var result = await runner.RunAsync(
                new AiCliRequest(
                    adapter.Name,
                    adapter.Name == "amazon-q" ? string.Empty : model ?? string.Empty,
                    Prompt,
                    workDir,
                    TimeSpan.FromMinutes(5)
                ),
                CancellationToken.None
            );

            Assert.False(result.TimedOut);
            Assert.True(result.ExitCode == 0, $"exit {result.ExitCode}: {result.Stderr}");
            Assert.Contains("42", result.Stdout);
        }
        finally
        {
            try
            {
                Directory.Delete(workDir, recursive: true);
            }
            catch (IOException)
            {
                // Dọn dẹp best-effort.
            }
        }
    }

    [Fact]
    public void ManualCliFact_PathLookup_FindsExistingExecutableAndRejectsMissingOne()
    {
        Assert.True(ManualCliFactAttribute.IsOnPath("dotnet"));
        Assert.False(
            ManualCliFactAttribute.IsOnPath("hrm-no-such-cli-" + Guid.NewGuid().ToString("N"))
        );
    }

    [ManualCliFact("aider")]
    [Trait("Category", "Manual")]
    [Trait("CliName", "aider")]
    public Task Aider_AnswersHeadlessPrompt() =>
        AssertAnswers42Async(
            new AiderCliAdapter(),
            "aider",
            "gpt-4o",
            Array.Empty<string>(),
            new[] { "OPENAI_API_KEY", "ANTHROPIC_API_KEY", "APPDATA", "LOCALAPPDATA" }
        );

    [ManualCliFact("q")]
    [Trait("Category", "Manual")]
    [Trait("CliName", "amazon-q")]
    public Task AmazonQ_AnswersHeadlessPrompt() =>
        AssertAnswers42Async(
            new AmazonQCliAdapter(),
            "q",
            string.Empty,
            new[] { "--trust-all-tools" },
            new[]
            {
                "AWS_ACCESS_KEY_ID",
                "AWS_SECRET_ACCESS_KEY",
                "AWS_REGION",
                "AWS_PROFILE",
                "APPDATA",
                "LOCALAPPDATA",
            }
        );

    [ManualCliFact("ollama")]
    [Trait("Category", "Manual")]
    [Trait("CliName", "ollama")]
    public Task Ollama_AnswersHeadlessPrompt() =>
        AssertAnswers42Async(
            new OllamaCliAdapter(),
            "ollama",
            "llama3.1:8b",
            Array.Empty<string>(),
            new[] { "OLLAMA_HOST" }
        );

    [ManualCliFact("llm")]
    [Trait("Category", "Manual")]
    [Trait("CliName", "llm")]
    public Task Llm_AnswersHeadlessPrompt() =>
        AssertAnswers42Async(
            new LlmCliAdapter(),
            "llm",
            "gpt-4o",
            Array.Empty<string>(),
            new[]
            {
                "OPENAI_API_KEY",
                "ANTHROPIC_API_KEY",
                "GEMINI_API_KEY",
                "APPDATA",
                "LOCALAPPDATA",
            }
        );
}
