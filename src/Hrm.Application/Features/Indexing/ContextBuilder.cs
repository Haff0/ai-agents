using System.Text;
using Hrm.Application.Abstractions.CodeSearch;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Security;
using Hrm.Application.Features.WorkRequests.Execution;
using Hrm.Domain.Indexing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Application.Features.Indexing;

/// <summary>
/// Ghép ngữ cảnh mã cho prompt (plan 010 phase 4): truy vấn top-K từ chỉ mục của repo+nhánh, bỏ đoạn trùng/chồng nhau,
/// cắt theo ngân sách token của tier model và giữ nguyên thứ tự độ liên quan. Không bao giờ ném lỗi (trừ huỷ).
/// </summary>
public sealed class ContextBuilder : IContextBuilder
{
    /// <summary>Phần còn lại dưới mức này không đủ để một đoạn có ích: dừng thay vì nhét mẩu cụt.</summary>
    private const int MinUsefulTokens = 64;

    /// <summary>Ước lượng token cho dòng tiêu đề của một đoạn trong prompt.</summary>
    private const int HeaderOverheadTokens = 12;

    private readonly ICodeSearch _search;
    private readonly IIndexJobRepository _jobs;
    private readonly IIndexEnvironment _environment;
    private readonly IndexRefresher _refresher;
    private readonly IndexingOptions _options;
    private readonly ILogger<ContextBuilder> _logger;
    private readonly ISensitivePathFilter? _sensitivePaths;
    private readonly ISecretScanner? _scanner;
    private readonly IOutputRedactor _redactor;

    public ContextBuilder(
        ICodeSearch search,
        IIndexJobRepository jobs,
        IIndexEnvironment environment,
        IndexRefresher refresher,
        IOptions<IndexingOptions> options,
        ILogger<ContextBuilder> logger,
        ISensitivePathFilter? sensitivePaths = null,
        ISecretScanner? scanner = null,
        IOutputRedactor? redactor = null
    )
    {
        _search = search;
        _jobs = jobs;
        _environment = environment;
        _refresher = refresher;
        _options = options.Value;
        _logger = logger;
        _sensitivePaths = sensitivePaths;
        _scanner = scanner;
        _redactor = redactor ?? new DefaultOutputRedactor();
    }

    public async Task<ContextResult> BuildAsync(ContextRequest request, CancellationToken ct)
    {
        var result = await BuildCoreAsync(request, ct);
        IndexingMetrics.RecordContext(
            result.Status,
            result.Text?.Length ?? 0,
            result.Snippets.Count
        );
        return result;
    }

    private async Task<ContextResult> BuildCoreAsync(ContextRequest r, CancellationToken ct)
    {
        var budget = r.BudgetTokens ?? _options.BudgetFor(r.Tier);
        if (SkipReason(r, budget) is { } skipped)
            return skipped;

        try
        {
            return await BuildFromIndexAsync(r, budget, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Ngữ cảnh chỉ là phần thưởng: lỗi Qdrant/embedding không được làm hỏng run.
            _logger.LogWarning(
                "Không dựng được ngữ cảnh mã ({Type}); run tiếp tục không có ngữ cảnh.",
                ex.GetType().Name
            );
            return ContextResult.Skipped(ContextStatus.Error, budget, ex.GetType().Name);
        }
    }

    /// <summary>Kết quả "bỏ qua" khi chưa đủ điều kiện dựng ngữ cảnh (tắt, hết ngân sách, thiếu repo/nhánh/truy vấn, chưa cấu hình), hoặc null.</summary>
    private ContextResult? SkipReason(ContextRequest r, int budget)
    {
        if (!_options.Enabled || !(r.Enabled ?? _options.ContextEnabledByDefault))
            return ContextResult.Skipped(ContextStatus.Disabled, budget);
        if (budget <= 0)
            return ContextResult.Skipped(ContextStatus.NoBudget, budget);
        if (
            string.IsNullOrWhiteSpace(r.RepoUrl)
            || string.IsNullOrWhiteSpace(r.Branch)
            || string.IsNullOrWhiteSpace(r.Query)
        )
            return ContextResult.Skipped(
                ContextStatus.NotIndexed,
                budget,
                "no repo, branch or query"
            );
        return _environment.UnavailableReason is { } reason
            ? ContextResult.Skipped(ContextStatus.NotConfigured, budget, reason)
            : null;
    }

    private async Task<ContextResult> BuildFromIndexAsync(
        ContextRequest r,
        int budget,
        CancellationToken ct
    )
    {
        var repoUrl = IndexNaming.NormalizeRepoUrl(r.RepoUrl);
        var state = await _jobs.GetStateAsync(
            r.ProjectId,
            IndexNaming.RepoKey(repoUrl),
            r.Branch.Trim(),
            ct
        );
        if (state is null)
            return ContextResult.Skipped(ContextStatus.NotIndexed, budget);

        var refresh = await RefreshStatusAsync(r, repoUrl, state, ct);
        var collection = IndexNaming.Collection(repoUrl, r.Branch.Trim(), r.TenantId, r.ProjectId);
        var results = await SearchAsync(r, repoUrl, collection, ct);
        var snippets = Select(results, budget);
        if (snippets.Count == 0)
            return ContextResult.Skipped(
                ContextStatus.NoResults,
                budget,
                $"{results.Count} candidate(s) below threshold or budget",
                refresh
            );

        var text = Format(snippets);
        return new ContextResult(
            ContextStatus.Included,
            text,
            snippets,
            snippets.Sum(s => s.Tokens),
            results.Count,
            budget,
            IndexNaming.Sha256Hex(text)[..12],
            refresh
        );
    }

    private async Task<string> RefreshStatusAsync(
        ContextRequest r,
        string repoUrl,
        CodeIndexState state,
        CancellationToken ct
    )
    {
        if (
            !_options.AutoRefresh
            || string.IsNullOrWhiteSpace(r.WorkTreePath)
            || string.IsNullOrWhiteSpace(r.Commit)
        )
            return "skipped";
        var refreshed = await _refresher.EnsureFreshAsync(
            new IndexRefreshRequest(
                r.TenantId,
                r.ProjectId,
                repoUrl,
                r.Branch.Trim(),
                r.WorkTreePath,
                r.Commit
            ),
            state,
            ct
        );
        return refreshed.ToString().ToLowerInvariant();
    }

    private async Task<IReadOnlyList<CodeSearchResult>> SearchAsync(
        ContextRequest r,
        string repoUrl,
        string collection,
        CancellationToken ct
    )
    {
        var query = _redactor.Redact(r.Query);
        if (query.Length > _options.QueryMaxChars)
            query = query[.._options.QueryMaxChars];

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, _options.SearchTimeoutSeconds)));

        return await _search.SearchAsync(
            new CodeSearchQuery
            {
                Query = query,
                CollectionName = collection,
                RepoUrl = repoUrl,
                Branch = r.Branch.Trim(),
                Top = Math.Max(1, _options.TopK) * 2,
                MinScore = _options.MinScore,
            },
            timeout.Token
        );
    }

    /// <summary>Chọn đoạn theo thứ tự điểm giảm dần, bỏ đoạn trùng/chồng nhau, dừng khi hết ngân sách.</summary>
    internal List<ContextSnippet> Select(IReadOnlyList<CodeSearchResult> results, int budgetTokens)
    {
        var selected = new List<ContextSnippet>();
        var seenHashes = new HashSet<string>(StringComparer.Ordinal);
        var remaining = budgetTokens;
        var topK = Math.Max(1, _options.TopK);

        foreach (var hit in results.OrderByDescending(x => x.Score))
        {
            if (selected.Count >= topK || remaining < MinUsefulTokens)
                break;
            if (string.IsNullOrWhiteSpace(hit.Content) || string.IsNullOrWhiteSpace(hit.FilePath))
                continue;
            if (
                _sensitivePaths?.IsSensitive(hit.FilePath) == true
                || _scanner?.ScanText(hit.Content, hit.FilePath).Count > 0
            )
                continue;

            var path = hit.FilePath!;
            var start = hit.StartLine ?? 0;
            var end = hit.EndLine ?? start;
            var content = _redactor.Redact(hit.Content!.Trim('\r', '\n'));

            var hash = hit.ContentHash ?? IndexNaming.Sha256Hex(content);
            if (!seenHashes.Add(hash))
                continue;
            if (
                start > 0
                && selected.Any(s =>
                    s.Path == path && s.StartLine > 0 && s.StartLine <= end && start <= s.EndLine
                )
            )
                continue;

            var allowance = Math.Min(_options.MaxSnippetTokens, remaining) - HeaderOverheadTokens;
            if (allowance < MinUsefulTokens)
                break;

            var tokens = TokenEstimator.Estimate(content);
            if (tokens > allowance)
            {
                content = CutToTokens(content, allowance);
                tokens = TokenEstimator.Estimate(content);
            }

            var total = tokens + HeaderOverheadTokens;
            selected.Add(
                new ContextSnippet(
                    path,
                    start,
                    end,
                    hit.Language ?? hit.FileType,
                    hit.Score,
                    content,
                    total
                )
            );
            remaining -= total;
        }

        return selected;
    }

    private static string CutToTokens(string content, int tokens)
    {
        var limit = TokenEstimator.CharsFor(tokens);
        if (content.Length <= limit)
            return content;

        var cut = content.LastIndexOf('\n', Math.Max(0, limit - 1));
        if (cut < limit / 2)
            cut = limit; // dòng quá dài: cắt cứng
        return content[..cut].TrimEnd() + "\n// ... (cắt bớt theo ngân sách ngữ cảnh)";
    }

    /// <summary>Mỗi đoạn một tiêu đề <c>--- đường-dẫn:dòng-dòng (ngôn ngữ) ---</c> rồi nội dung nguyên văn.</summary>
    internal static string Format(IReadOnlyList<ContextSnippet> snippets)
    {
        var sb = new StringBuilder();
        foreach (var s in snippets)
        {
            sb.Append("--- ").Append(s.Path);
            if (s.StartLine > 0)
                sb.Append(':').Append(s.StartLine).Append('-').Append(s.EndLine);
            if (!string.IsNullOrEmpty(s.Language))
                sb.Append(" (").Append(s.Language).Append(')');
            sb.AppendLine(" ---");
            sb.AppendLine(s.Content);
            sb.AppendLine();
        }

        return sb.ToString().TrimEnd();
    }
}
