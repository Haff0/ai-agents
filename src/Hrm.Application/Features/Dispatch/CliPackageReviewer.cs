using System.Text.Json;
using Hrm.Application.Abstractions.AiCli;
using Hrm.Application.Abstractions.Cost;
using Hrm.Application.Abstractions.Dispatch;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Providers;
using Hrm.Application.Abstractions.Routing;
using Hrm.Application.Abstractions.Sandbox;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Prompts;
using Hrm.Application.Features.WorkRequests.Execution;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Dispatch;

/// <summary>
/// Review gate (role <c>reviewer</c>, skill <c>package-reviewer</c>): một lượt CLI độc lập, tier &gt;= tier của package,
/// ghi <c>.ai-run/review.json</c>. Hệ thống không tin "accept" suông: finding mức blocker/major luôn biến thành Reject.
/// Không có quyết định hợp lệ ⇒ <see cref="ReviewUnavailableException"/> (không bao giờ mặc định là Accept).
/// </summary>
public sealed class CliPackageReviewer : IPackageReviewer
{
    private const int MaxFindings = 50;
    private const int MaxIssueChars = 600;
    private const long MaxReviewBytes = 256 * 1024;

    private static readonly string[] Severities = { "blocker", "major", "minor" };

    private readonly IModelRouter _router;
    private readonly IAiCliRunner _runner;
    private readonly DispatchOptions _options;
    private readonly ILogger<CliPackageReviewer> _logger;
    private readonly IDispatchCostRunner? _costRunner;
    private readonly IAgentPrompts _prompts;
    private readonly IProviderResilience? _providerResilience;
    private readonly IWorkspaceGit? _workspaceGit;

    public CliPackageReviewer(
        IModelRouter router,
        IAiCliRunner runner,
        IOptions<DispatchOptions> options,
        ILogger<CliPackageReviewer> logger,
        IDispatchCostRunner? costRunner = null,
        IAgentPrompts? prompts = null,
        IProviderResilience? providerResilience = null,
        IWorkspaceGit? workspaceGit = null
    )
    {
        _router = router;
        _runner = runner;
        _options = options.Value;
        _logger = logger;
        _costRunner = costRunner;
        _prompts = prompts ?? AgentPrompts.Default;
        _providerResilience = providerResilience;
        _workspaceGit = workspaceGit;
    }

    public async Task<ReviewDecision> ReviewAsync(
        PackageReviewRequest request,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(request);

        // Reviewer chạy ở tier >= tier của package: bằng tier gốc, hoặc +1 khi cấu hình ReviewerTierBump.
        var decision = request.PackageDecision;
        if (_options.ReviewerTierBump > 0)
            decision = _router.Escalate(decision) ?? decision;

        if (_providerResilience is null)
            return await ReviewOnceAsync(request, decision, ct);
        if (_workspaceGit is null)
            throw new ReviewUnavailableException(
                "Provider retry requires workspace snapshot/restore support."
            );
        var attempts = 0;
        return await _providerResilience.ExecuteAsync(
            "reviewer",
            decision,
            (actual, token) => ReviewGuardedAsync(request, actual, attempts++ > 0, token),
            ProviderWaitHandler(request),
            ct
        );
    }

    private Func<ProviderWait, CancellationToken, Task>? ProviderWaitHandler(
        PackageReviewRequest request
    ) =>
        _costRunner is not null && request.WorkRequestId is { } id
            ? (wait, token) => _costRunner.SetProviderWaitAsync(id, wait, token)
            : null;

    /// <summary>Một lượt review dưới provider retry: reviewer chỉ được đọc, mọi thay đổi workspace bị hoàn tác và từ chối.</summary>
    private async Task<ReviewDecision> ReviewGuardedAsync(
        PackageReviewRequest request,
        RoutingDecision actual,
        bool isRetry,
        CancellationToken token
    )
    {
        if (isRetry && request.RetryBudget is { } budget && !budget.TryConsume())
            throw new ReviewUnavailableException(
                "Plan run budget exhausted before provider review retry."
            );
        var git = _workspaceGit!;
        var before = await git.SnapshotAsync(request.Workspace.Path, token);
        try
        {
            return await ReviewOnceAsync(request, actual, token);
        }
        finally
        {
            var after = await git.SnapshotAsync(request.Workspace.Path, CancellationToken.None);
            if (after != before)
            {
                await git.RestoreAsync(request.Workspace.Path, before, CancellationToken.None);
                throw new ReviewUnavailableException(
                    "Reviewer modified its input; restored workspace and rejected review."
                );
            }
        }
    }

    private async Task<ReviewDecision> ReviewOnceAsync(
        PackageReviewRequest request,
        RoutingDecision decision,
        CancellationToken ct
    )
    {
        var package = request.Package;
        var reviewPath = Path.Combine(request.Workspace.Path, ".ai-run", "review.json");
        DeleteStaleReview(reviewPath);

        var cliRequest = BuildCliRequest(request, decision);
        var cli = await RunReviewerCliAsync(request, decision, cliRequest, ct)
            .ConfigureAwait(false);
        CheckCliResult(cli, decision);

        if (!File.Exists(reviewPath))
            throw new ReviewUnavailableException("Reviewer không ghi .ai-run/review.json.");
        if (new FileInfo(reviewPath).Length > MaxReviewBytes)
            throw new ReviewUnavailableException("review.json quá lớn.");

        var parsed = ParseReview(
            await File.ReadAllTextAsync(reviewPath, ct).ConfigureAwait(false),
            package.Id
        );
        var label = $"{decision.Cli}/{decision.Model} ({decision.Tier})";
        _logger.LogInformation(
            "Reviewer {Reviewer} cho {Package}: {Decision} ({Findings} finding)",
            label,
            package.Id,
            parsed.Decision,
            parsed.Findings.Count
        );
        return parsed with { Reviewer = label };
    }

    private static void DeleteStaleReview(string reviewPath)
    {
        try
        {
            if (File.Exists(reviewPath))
                File.Delete(reviewPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ReviewUnavailableException($"Không xoá được review.json cũ: {ex.Message}");
        }
    }

    private AiCliRequest BuildCliRequest(PackageReviewRequest request, RoutingDecision decision)
    {
        var prompt = RenderPrompt(request);
        return _prompts.ApplyProfile(
            "reviewer",
            prompt,
            new AiCliRequest(
                decision.Cli,
                decision.Model,
                prompt.Text,
                request.Workspace.Path,
                TimeSpan.FromMinutes(Math.Max(1, decision.TimeoutMinutes)),
                ExecutionHints: new SandboxHint(
                    decision.Tier,
                    SandboxSensitivity.FromRoutingReasons(decision.Reasons),
                    request.AllowNetwork
                )
            )
        );
    }

    private async Task<AiCliResult> RunReviewerCliAsync(
        PackageReviewRequest request,
        RoutingDecision decision,
        AiCliRequest cliRequest,
        CancellationToken ct
    )
    {
        var package = request.Package;
        try
        {
            return _costRunner is not null && request.WorkRequestId is { } workRequestId
                ? await _costRunner
                    .RunAsync(
                        cliRequest,
                        new DispatchCostContext(
                            workRequestId,
                            package.PlanId,
                            package.Id + ":review",
                            decision.Tier,
                            request.ProjectId
                        ),
                        ct
                    )
                    .ConfigureAwait(false)
                : await _runner.RunAsync(cliRequest, ct).ConfigureAwait(false);
        }
        catch (InvalidOperationException ex)
        {
            throw new ReviewUnavailableException(
                $"Reviewer CLI không chạy được: {SecretRedactor.Redact(ex.Message)}"
            );
        }
    }

    private static void CheckCliResult(AiCliResult cli, RoutingDecision decision)
    {
        if (cli.ProviderFailure is { } providerFailure)
            throw new ProviderExecutionException(providerFailure, cli.AgentRunId, "reviewer");
        if (cli.TimedOut)
            throw new ReviewUnavailableException($"Reviewer '{decision.Cli}' hết thời gian.");
        if (cli.ExitCode != 0)
            throw new ReviewUnavailableException(
                $"Reviewer '{decision.Cli}' thoát mã {cli.ExitCode}."
            );
    }

    /// <summary>Đọc và chuẩn hoá review.json. Public để kiểm thử độc lập với CLI.</summary>
    /// <exception cref="ReviewUnavailableException">JSON sai cấu trúc hoặc sai package.</exception>
    public static ReviewDecision ParseReview(string json, string expectedPackageId)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ReviewUnavailableException(
                $"review.json không phải JSON hợp lệ: {ex.Message}"
            );
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ReviewUnavailableException("review.json phải là một object.");

            CheckPackageId(root, expectedPackageId);
            var decisionText = ReadDecisionText(root);
            var findings = ParseFindings(root);

            var severe = findings.Any(f => f.Severity is "blocker" or "major");
            var kind =
                decisionText == "reject" || severe
                    ? ReviewDecisionKind.Reject
                    : ReviewDecisionKind.Accept;
            return new ReviewDecision(kind, findings);
        }
    }

    private static void CheckPackageId(JsonElement root, string expectedPackageId)
    {
        if (
            !root.TryGetProperty("package_id", out var pkg)
            || pkg.ValueKind != JsonValueKind.String
            || !string.Equals(pkg.GetString(), expectedPackageId, StringComparison.Ordinal)
        )
            throw new ReviewUnavailableException(
                $"review.json: package_id phải là '{expectedPackageId}'."
            );
    }

    private static string? ReadDecisionText(JsonElement root)
    {
        if (!root.TryGetProperty("decision", out var dec) || dec.ValueKind != JsonValueKind.String)
            throw new ReviewUnavailableException("review.json: thiếu 'decision'.");
        var decisionText = dec.GetString();
        if (decisionText is not ("accept" or "reject"))
            throw new ReviewUnavailableException(
                $"review.json: decision phải là accept|reject (gặp '{decisionText}')."
            );
        return decisionText;
    }

    private static List<ReviewFinding> ParseFindings(JsonElement root)
    {
        var findings = new List<ReviewFinding>();
        if (!root.TryGetProperty("findings", out var list))
            return findings;
        if (list.ValueKind != JsonValueKind.Array)
            throw new ReviewUnavailableException("review.json: 'findings' phải là mảng.");

        foreach (var item in list.EnumerateArray())
        {
            if (findings.Count >= MaxFindings)
                break;
            findings.Add(ParseFinding(item));
        }
        return findings;
    }

    private static ReviewFinding ParseFinding(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
            throw new ReviewUnavailableException("review.json: mỗi finding phải là object.");

        string Text(string name)
        {
            if (!item.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.String)
                throw new ReviewUnavailableException($"review.json: finding thiếu chuỗi '{name}'.");
            return v.GetString() ?? string.Empty;
        }

        var severity = Text("severity");
        if (!Severities.Contains(severity, StringComparer.Ordinal))
            throw new ReviewUnavailableException(
                $"review.json: severity phải là blocker|major|minor (gặp '{severity}')."
            );

        if (
            !item.TryGetProperty("line", out var lineElement)
            || !lineElement.TryGetInt32(out var line)
            || line < 0
        )
            throw new ReviewUnavailableException(
                "review.json: finding.line phải là số nguyên >= 0."
            );

        var issue = SecretRedactor.Truncate(SecretRedactor.Redact(Text("issue")), MaxIssueChars);
        return new ReviewFinding(SecretRedactor.Truncate(Text("file"), 300), line, severity, issue);
    }

    private RenderedPrompt RenderPrompt(PackageReviewRequest request)
    {
        var p = request.Package;
        return _prompts.Render(
            "reviewer",
            new Dictionary<string, string>
            {
                ["package_id"] = UntrustedData.Header(p.Id),
                ["plan_id"] = UntrustedData.Header(p.PlanId),
                ["branch"] = UntrustedData.Header(request.Workspace.BranchName),
                ["base_commit"] = UntrustedData.Header(request.BaseCommit),
                ["round"] = request.Round.ToString(
                    System.Globalization.CultureInfo.InvariantCulture
                ),
                ["files_scope"] =
                    p.FilesScope.Count == 0
                        ? "  (none)\n"
                        : string.Concat(
                            p.FilesScope.Select(v => "  - " + UntrustedData.Header(v) + "\n")
                        ),
                ["instruction"] = UntrustedData.Instruction,
                ["boundary"] = "DATA-" + Guid.NewGuid().ToString("N"),
                ["title"] = _prompts.EncodeData(p.Title),
                ["body"] = _prompts.EncodeData(p.Body),
            }
        );
    }
}
