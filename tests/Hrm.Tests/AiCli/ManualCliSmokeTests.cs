using Hrm.Application.Abstractions.AiCli;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hrm.Tests.AiCli;

/// <summary>[Fact] that is skipped unless HRM_MANUAL_CLI=1 (real AI CLI, real account, costs tokens).</summary>
public sealed class ManualFactAttribute : FactAttribute
{
    public ManualFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("HRM_MANUAL_CLI") != "1")
            Skip =
                "Manual smoke test: set HRM_MANUAL_CLI=1 (optionally HRM_MANUAL_CLI_NAME=claude|codex|gemini) with the CLI installed and logged in.";
    }
}

public class ManualCliSmokeTests
{
    private sealed class FixedMonitor : IOptionsMonitor<AiCliOptions>
    {
        public FixedMonitor(AiCliOptions value) => CurrentValue = value;

        public AiCliOptions CurrentValue { get; }

        public AiCliOptions Get(string? name) => CurrentValue;

        public IDisposable? OnChange(Action<AiCliOptions, string?> listener) => null;
    }

    [ManualFact]
    [Trait("Category", "Manual")]
    public async Task RealCli_AnswersHeadlessPrompt()
    {
        var cli = Environment.GetEnvironmentVariable("HRM_MANUAL_CLI_NAME") ?? "claude";
        var options = new AiCliOptions();
        options.Providers[cli] = new AiCliProviderOptions
        {
            Executable = cli,
            EnvWhitelist = new List<string>
            {
                "ANTHROPIC_API_KEY",
                "OPENAI_API_KEY",
                "GEMINI_API_KEY",
                "APPDATA",
                "LOCALAPPDATA",
            },
        };
        var runner = new ProcessAiCliRunner(
            new FixedMonitor(options),
            new IAiCliAdapter[]
            {
                new ClaudeCliAdapter(),
                new CodexCliAdapter(),
                new GeminiCliAdapter(),
            },
            NullLogger<ProcessAiCliRunner>.Instance
        );

        var result = await runner.RunAsync(
            new AiCliRequest(
                cli,
                string.Empty,
                "Reply with the single word OK and nothing else.",
                Path.GetTempPath(),
                TimeSpan.FromMinutes(3)
            ),
            CancellationToken.None
        );

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.False(string.IsNullOrWhiteSpace(result.Stdout));
    }
}
