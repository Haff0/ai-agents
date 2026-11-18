using ConnectAI.Cli.Usage;
using Hrm.Application.Abstractions.Cost;
using Hrm.Infrastructure.Cost;

namespace Hrm.Tests.Cost;

/// <summary>
/// Parser usage theo từng adapter CLI (plan 007, phase 1) trên đầu ra mẫu. Định dạng mẫu là giả định theo từng CLI
/// (xem ghi chú NOTE ở mỗi parser): đổi định dạng thì sửa mẫu và parser cùng lúc, đầu ra lạ luôn trả null.
/// </summary>
public class UsageParserTests
{
    private const string ClaudeResult = """
        {
          "type": "result",
          "subtype": "success",
          "is_error": false,
          "duration_ms": 41230,
          "num_turns": 7,
          "result": "Implemented the thing.",
          "session_id": "abc",
          "total_cost_usd": 0.4213,
          "usage": {
            "input_tokens": 1200,
            "cache_creation_input_tokens": 3000,
            "cache_read_input_tokens": 45000,
            "output_tokens": 2500
          },
          "modelUsage": {
            "claude-sonnet-5-5": { "inputTokens": 1200, "outputTokens": 2400, "costUSD": 0.41 },
            "claude-haiku-5-5": { "inputTokens": 10, "outputTokens": 100, "costUSD": 0.0113 }
          }
        }
        """;

    [Fact]
    public void Claude_ReadsTokensCostAndModel()
    {
        var report = new CliUsageParserAdapter(new ClaudeUsageParser()).Parse(
            ClaudeResult,
            string.Empty
        );

        Assert.NotNull(report);
        Assert.Equal(1200 + 3000 + 45000, report!.InputTokens);
        Assert.Equal(2500, report.OutputTokens);
        Assert.Equal(0.4213m, report.CostUsd);
        Assert.Equal("claude-sonnet-5-5", report.Model);
        Assert.False(report.TotalOnly);
    }

    [Fact]
    public void Claude_VerboseArray_UsesTheResultMessage()
    {
        var array = $$"""
            [
              { "type": "system", "subtype": "init" },
              { "type": "assistant", "usage": { "input_tokens": 5, "output_tokens": 6 } },
              {{ClaudeResult}}
            ]
            """;

        var report = new CliUsageParserAdapter(new ClaudeUsageParser()).Parse(array, string.Empty);

        Assert.Equal(49200, report!.InputTokens);
        Assert.Equal(0.4213m, report.CostUsd);
    }

    [Fact]
    public void Claude_JsonAfterLogLines_IsFound()
    {
        var mixed =
            "warning: something noisy\nprogress 50%\n"
            + ClaudeResult.Replace("\r", string.Empty).Replace("\n", string.Empty)
            + "\n";

        var report = new CliUsageParserAdapter(new ClaudeUsageParser()).Parse(mixed, string.Empty);

        Assert.NotNull(report);
        Assert.Equal(2500, report!.OutputTokens);
    }

    [Theory]
    [InlineData("")]
    [InlineData("just some prose with no usage at all")]
    [InlineData("{ not json")]
    [InlineData("{\"type\":\"result\",\"result\":\"ok\"}")]
    [InlineData("[1,2,3]")]
    public void Claude_UnknownOutput_ReturnsNull(string stdout) =>
        Assert.Null(new CliUsageParserAdapter(new ClaudeUsageParser()).Parse(stdout, string.Empty));

    [Fact]
    public void Claude_CostOnly_IsStillAReport()
    {
        var report = new CliUsageParserAdapter(new ClaudeUsageParser()).Parse(
            "{\"type\":\"result\",\"total_cost_usd\":1.5}",
            string.Empty
        );

        Assert.NotNull(report);
        Assert.Null(report!.InputTokens);
        Assert.Equal(1.5m, report.CostUsd);
    }

    [Fact]
    public void Codex_JsonlTurns_AreSummed()
    {
        const string stdout = """
            {"type":"thread.started","thread_id":"t1"}
            {"type":"turn.completed","usage":{"input_tokens":1000,"cached_input_tokens":400,"output_tokens":200}}
            {"type":"item.completed","item":{"type":"agent_message","text":"done"}}
            {"type":"turn.completed","usage":{"input_tokens":500,"cached_input_tokens":0,"output_tokens":50}}
            """;

        var report = new CliUsageParserAdapter(new CodexUsageParser()).Parse(stdout, string.Empty);

        Assert.Equal(1500, report!.InputTokens);
        Assert.Equal(250, report.OutputTokens);
        Assert.Null(report.CostUsd);
        Assert.False(report.TotalOnly);
    }

    [Theory]
    [InlineData("work done\ntokens used: 12,345\n", 12345)]
    [InlineData("work done\ntokens used 987\n", 987)]
    [InlineData("a\nTokens Used: 1,000\nb\ntokens used: 2,000\n", 2000)]
    public void Codex_TextTotal_IsMarkedTotalOnly(string stderr, long expected)
    {
        var report = new CliUsageParserAdapter(new CodexUsageParser()).Parse(string.Empty, stderr);

        Assert.NotNull(report);
        Assert.Equal(expected, report!.InputTokens);
        Assert.Null(report.OutputTokens);
        Assert.True(report.TotalOnly);
    }

    [Fact]
    public void Codex_NothingRecognisable_ReturnsNull() =>
        Assert.Null(new CliUsageParserAdapter(new CodexUsageParser()).Parse("hello", "world"));

    [Fact]
    public void Gemini_StatsModels_AreSummed()
    {
        const string stdout = """
            {
              "response": "ok",
              "stats": {
                "models": {
                  "gemini-2.5-pro": { "tokens": { "prompt": 8000, "candidates": 900, "thoughts": 100, "total": 9000 } },
                  "gemini-2.5-flash": { "tokens": { "prompt": 500, "candidates": 40, "total": 540 } }
                }
              }
            }
            """;

        var report = new CliUsageParserAdapter(new GeminiUsageParser()).Parse(stdout, string.Empty);

        Assert.Equal(8500, report!.InputTokens);
        Assert.Equal(1040, report.OutputTokens);
        Assert.Equal("gemini-2.5-pro", report.Model);
    }

    [Fact]
    public void Gemini_UsageMetadata_IsRead()
    {
        var report = new CliUsageParserAdapter(new GeminiUsageParser()).Parse(
            "{\"usageMetadata\":{\"promptTokenCount\":10,\"candidatesTokenCount\":20,\"totalTokenCount\":30}}",
            string.Empty
        );

        Assert.Equal(10, report!.InputTokens);
        Assert.Equal(20, report.OutputTokens);
    }

    [Fact]
    public void Gemini_PlainText_ReturnsNull() =>
        Assert.Null(
            new CliUsageParserAdapter(new GeminiUsageParser()).Parse(
                "Here is the answer.\n",
                string.Empty
            )
        );

    [Fact]
    public void ParsersNeverThrow_OnHostileInput()
    {
        var hostile = new string('{', 5000) + "\n" + new string('[', 5000) + "\u0000￿";
        IUsageParser[] parsers =
        {
            new CliUsageParserAdapter(new ClaudeUsageParser()),
            new CliUsageParserAdapter(new CodexUsageParser()),
            new CliUsageParserAdapter(new GeminiUsageParser()),
        };

        foreach (var parser in parsers)
            Assert.Null(parser.Parse(hostile, hostile));
    }
}
