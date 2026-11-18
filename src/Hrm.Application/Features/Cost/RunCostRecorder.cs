using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Validation;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Application.Observability;
using Hrm.Domain.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Cost;

/// <summary>Nhãn <c>status</c> của metric <c>hrm_runs_total</c>.</summary>
public static class RunStatusLabels
{
    public const string Completed = "completed";
    public const string Failed = "failed";
    public const string TimedOut = "timed_out";
    public const string Cancelled = "cancelled";
}

/// <param name="Prompt">Prompt đã gửi (chỉ dùng độ dài để ước tính; không bao giờ ghi ra log).</param>
/// <param name="CliResult">null = CLI chưa chạy (workspace/CLI không khởi động được) hoặc bị huỷ trước khi có kết quả.</param>
/// <param name="AgentReported">Usage trong result.json do agent tự khai (dự phòng khi CLI không báo).</param>
public sealed record RunCostCapture(
    AgentRun Run,
    string? Prompt,
    AiCliResult? CliResult,
    RunUsage? AgentReported,
    string Status,
    TimeSpan Duration
);

/// <summary>Chốt usage/chi phí của một run lên <see cref="AgentRun"/> và phát metrics.</summary>
public interface IRunCostRecorder
{
    /// <summary>Ghi lên <paramref name="capture"/>.Run (chưa lưu DB: bên gọi lưu cùng lần cập nhật trạng thái).</summary>
    RunCostOutcome Capture(RunCostCapture capture);
}

/// <summary>
/// Thứ tự tin cậy của token: CLI tự báo (parser theo adapter) &gt; result.json của agent &gt; ước tính theo độ dài.
/// Chi phí: CLI tự báo USD (Claude Code <c>total_cost_usd</c>) &gt; token x bảng giá; model lạ hoặc gói thuê bao thì null kèm lý do.
/// </summary>
public sealed class RunCostRecorder : IRunCostRecorder
{
    private readonly IReadOnlyDictionary<string, IUsageParser> _parsers;
    private readonly ICostCalculator _calculator;
    private readonly CostOptions _options;
    private readonly ILogger<RunCostRecorder>? _logger;

    public RunCostRecorder(
        IEnumerable<IUsageParser> parsers,
        ICostCalculator calculator,
        IOptions<CostOptions> options,
        ILogger<RunCostRecorder>? logger = null
    )
    {
        var map = new Dictionary<string, IUsageParser>(StringComparer.OrdinalIgnoreCase);
        foreach (var parser in parsers)
            map[parser.Cli] = parser;
        _parsers = map;
        _calculator = calculator;
        _options = options.Value;
        _logger = logger;
    }

    public RunCostOutcome Capture(RunCostCapture capture)
    {
        var run = capture.Run;
        var outcome = Compute(capture);

        run.RecordUsage(
            outcome.InputTokens,
            outcome.OutputTokens,
            outcome.CostUsd,
            outcome.Source,
            outcome.Note
        );

        HrmTelemetry.RecordRun(capture.Status, run.Model, run.Tier, capture.Duration.TotalSeconds);
        HrmTelemetry.RecordUsage(
            run.Model,
            outcome.InputTokens,
            outcome.OutputTokens,
            outcome.CostUsd
        );

        // Chỉ số liệu; không có prompt/đầu ra CLI trong log.
        _logger?.LogInformation(
            "Run {RunId} usage: source={Source} inputTokens={InputTokens} outputTokens={OutputTokens} costUsd={CostUsd} model={Model} tier={Tier}",
            run.Id,
            outcome.Source,
            outcome.InputTokens,
            outcome.OutputTokens,
            outcome.CostUsd,
            run.Model,
            run.Tier
        );

        return outcome;
    }

    private sealed record TokenUsage(long? Input, long? Output, string Source);

    private RunCostOutcome Compute(RunCostCapture capture)
    {
        if (!_options.Enabled)
            return new RunCostOutcome(
                null,
                null,
                null,
                UsageSources.None,
                "Cost tracking is disabled (Cost:Enabled=false).",
                CostBasis.NoUsage
            );
        var run = capture.Run;
        var notes = new List<string>();
        var reported = ReportedUsage(capture);
        var tokens = ResolveTokens(capture, reported, notes);
        var (cost, basis) = ResolveCost(run, reported, tokens, notes);

        var note = notes.Count == 0 ? null : string.Join(" ", notes);
        return new RunCostOutcome(
            tokens.Input,
            tokens.Output,
            cost,
            tokens.Source,
            note,
            basis,
            reported?.Model
        );
    }

    /// <summary>Usage do CLI báo: lấy từ kết quả có sẵn, nếu không thì parse stdout/stderr theo adapter của CLI.</summary>
    private UsageReport? ReportedUsage(RunCostCapture capture)
    {
        // Usage already extracted by the producer of the result (e.g. an HTTP client adapted to the CLI contract).
        if (capture.CliResult?.Usage is { } given)
            return new UsageReport(
                given.InputTokens,
                given.OutputTokens,
                given.ReportedCostUsd,
                given.Model,
                given.TotalOnly
            );
        if (
            capture.CliResult is not { } cli
            || !_parsers.TryGetValue(capture.Run.Cli, out var parser)
        )
            return null;
        try
        {
            return parser.Parse(cli.Stdout, cli.Stderr);
        }
        catch (Exception ex)
        {
            // Parser lỗi không được làm hỏng run: coi như CLI không báo.
            _logger?.LogWarning(
                ex,
                "Usage parser for CLI '{Cli}' failed; falling back.",
                capture.Run.Cli
            );
            return null;
        }
    }

    /// <summary>Chọn nguồn token theo thứ tự tin cậy: CLI báo, rồi result.json của agent, rồi ước tính, rồi không có.</summary>
    private TokenUsage ResolveTokens(
        RunCostCapture capture,
        UsageReport? reported,
        List<string> notes
    )
    {
        if (
            reported is { } r
            && (r.InputTokens is not null || r.OutputTokens is not null || r.CostUsd is not null)
        )
        {
            if (r.TotalOnly)
                notes.Add("CLI reported only a total token count; it is recorded as input tokens.");
            return new(r.InputTokens, r.OutputTokens, UsageSources.Cli);
        }
        if (capture.AgentReported is { } agent && agent.InputTokens + agent.OutputTokens > 0)
        {
            notes.Add("CLI did not report usage; tokens are the agent's own result.json figures.");
            return new(agent.InputTokens, agent.OutputTokens, UsageSources.Result);
        }
        if (
            _options.EstimateWhenUsageMissing
            && capture.CliResult is not null
            && !string.IsNullOrEmpty(capture.Prompt)
        )
        {
            var perToken = Math.Max(1, _options.CharsPerToken);
            notes.Add("CLI did not report usage; tokens estimated from text length.");
            return new(
                capture.Prompt.Length / perToken,
                capture.CliResult.Stdout.Length / perToken,
                UsageSources.Estimated
            );
        }
        notes.Add(
            capture.CliResult is null
                ? "CLI did not produce a result (not started or cancelled)."
                : "CLI reported no usage."
        );
        return new(null, null, UsageSources.None);
    }

    /// <summary>Chi phí: USD do CLI tự báo (chỉ khi tính theo token) ưu tiên hơn token x bảng giá.</summary>
    private (decimal? Cost, CostBasis Basis) ResolveCost(
        AgentRun run,
        UsageReport? reported,
        TokenUsage tokens,
        List<string> notes
    )
    {
        if (
            reported?.CostUsd is { } cliCost
            && cliCost >= 0
            && _calculator.BillingOf(run.Cli) == CliBilling.PerToken
        )
            return (cliCost, CostBasis.Priced);
        var priced = _calculator.Calculate(run.Cli, run.Model, tokens.Input, tokens.Output);
        if (priced.Note is not null && priced.CostUsd is null)
            notes.Add(priced.Note);
        return (priced.CostUsd, priced.Basis);
    }
}
