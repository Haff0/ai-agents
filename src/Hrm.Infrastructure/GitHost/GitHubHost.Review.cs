using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.GitHost;
using Hrm.Application.Abstractions.Reviews;
using Hrm.Application.Features.WorkRequests.Execution;

namespace Hrm.Infrastructure.GitHost;

public sealed partial class GitHubHost
{
    public async Task<PullRequestReviewSnapshot> ReadReviewFeedbackAsync(
        string repositoryUrl,
        int number,
        CancellationToken ct
    )
    {
        var prefix = ReviewPrefix(repositoryUrl, number);
        using var pr = await ReviewSend(HttpMethod.Get, $"{prefix}/pulls/{number}", null, ct);
        var value = pr!.RootElement;
        var head = value.GetProperty("head");
        var sha = head.GetProperty("sha").GetString() ?? "";
        ValidateSha(sha);
        var (items, reviews) = await CollectFeedbackAsync(prefix, number, sha, ct);
        var generated =
            value.TryGetProperty("labels", out var labels)
            && labels
                .EnumerateArray()
                .Any(l => l.GetProperty("name").GetString() == "ai-generated");
        return new(
            number,
            value.GetProperty("html_url").GetString()!,
            value.TryGetProperty("merged_at", out var merged)
            && merged.ValueKind != JsonValueKind.Null
                ? "merged"
                : value.GetProperty("state").GetString()!,
            value.GetProperty("user").GetProperty("login").GetString()!,
            head.GetProperty("repo").GetProperty("full_name").GetString()!,
            head.GetProperty("ref").GetString()!,
            sha,
            value.GetProperty("base").GetProperty("ref").GetString()!,
            generated,
            items,
            await HasChangesRequestedAsync(repositoryUrl, reviews, ct)
        );
    }

    /// <summary>Thu feedback theo thứ tự: bình luận inline, review, bình luận chung, rồi check-run lỗi; trả kèm danh sách review thô.</summary>
    private async Task<(
        List<ReviewFeedback> Items,
        List<JsonElement> Reviews
    )> CollectFeedbackAsync(string prefix, int number, string sha, CancellationToken ct)
    {
        var items = new List<ReviewFeedback>();
        void Add(JsonElement row, string kind)
        {
            if (HumanFeedback(row, kind) is { } feedback)
                items.Add(feedback);
        }
        var comments = await ReviewPages($"{prefix}/pulls/{number}/comments", ct);
        foreach (var comment in comments)
            Add(comment, "inline");
        var reviews = await ReviewPages($"{prefix}/pulls/{number}/reviews", ct);
        foreach (
            var review in reviews.Where(r =>
                r.GetProperty("state").GetString()
                    is "CHANGES_REQUESTED"
                        or "COMMENTED"
                        or "APPROVED"
            )
        )
            Add(review, "review");
        foreach (var comment in await ReviewPages($"{prefix}/issues/{number}/comments", ct))
            Add(comment, "comment");
        foreach (
            var check in await ReviewPages($"{prefix}/commits/{sha}/check-runs", ct, "check_runs")
        )
        {
            if (FailedCheck(check, sha) is { } feedback)
                items.Add(feedback);
        }
        return (items, reviews);
    }

    /// <summary>Feedback của người dùng thật (không phải bot) có nội dung; null nếu bỏ qua.</summary>
    private static ReviewFeedback? HumanFeedback(JsonElement row, string kind)
    {
        if (row.GetProperty("user").GetProperty("type").GetString() != "User")
            return null;
        var body = row.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        if (string.IsNullOrWhiteSpace(body))
            return null;
        var id = row.GetProperty("id").GetInt64();
        return new(
            $"{kind}:{id}",
            id,
            kind,
            row.GetProperty("user").GetProperty("login").GetString()!,
            body,
            row.TryGetProperty("path", out var path) ? path.GetString() : null,
            row.TryGetProperty("line", out var line) && line.ValueKind == JsonValueKind.Number
                ? line.GetInt32()
                : null,
            ReplyTo: row.TryGetProperty("in_reply_to_id", out var reply) ? reply.GetInt64() : null
        );
    }

    /// <summary>Check-run không thành công/trung lập/bỏ qua thì thành feedback; ngược lại null.</summary>
    private static ReviewFeedback? FailedCheck(JsonElement check, string sha)
    {
        var conclusion = check.TryGetProperty("conclusion", out var c) ? c.GetString() : null;
        if (conclusion is null or "success" or "neutral" or "skipped")
            return null;
        var id = check.GetProperty("id").GetInt64();
        var output = check.GetProperty("output");
        var text = string.Join(
            '\n',
            new[] { "name", "title", "summary", "text" }.Select(p =>
                p == "name" ? check.GetProperty(p).GetString()
                : output.TryGetProperty(p, out var field) ? field.GetString()
                : null
            )
        );
        return new(
            $"check:{id}:{sha}",
            id,
            "check",
            "",
            text,
            HeadSha: check.GetProperty("head_sha").GetString(),
            Conclusion: conclusion,
            App: check.GetProperty("app").GetProperty("slug").GetString()
        );
    }

    public async Task<bool> CanWriteReviewAsync(
        string repositoryUrl,
        string actor,
        CancellationToken ct
    )
    {
        if (
            !Regex.IsMatch(
                actor,
                "^[A-Za-z0-9][A-Za-z0-9-]{0,99}$",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            )
        )
            return false;
        var repo = GitHostPolicy.ParseGitHubRepository(repositoryUrl);
        using var response = await ReviewSend(
            HttpMethod.Get,
            $"repos/{repo.Slug}/collaborators/{Uri.EscapeDataString(actor)}/permission",
            null,
            ct,
            missingIsNull: true
        );
        return response?.RootElement.GetProperty("permission").GetString()
            is "admin"
                or "maintain"
                or "write";
    }

    public async Task ReplyToReviewAsync(
        string repositoryUrl,
        int number,
        ReviewFeedback feedback,
        string body,
        string marker,
        CancellationToken ct
    )
    {
        var prefix = ReviewPrefix(repositoryUrl, number);
        if (
            body.Length > 5000
            || marker.Length > 200
            || !marker.StartsWith("<!-- hrm-review:", StringComparison.Ordinal)
        )
            throw new ArgumentException("Invalid bounded review reply.");
        var inline = feedback.Kind == "inline";
        var comments = await ReviewPages(
            inline ? $"{prefix}/pulls/{number}/comments" : $"{prefix}/issues/{number}/comments",
            ct
        );
        if (
            comments.Any(c =>
                string.Equals(
                    c.GetProperty("user").GetProperty("login").GetString(),
                    _reviewBotLogin,
                    StringComparison.OrdinalIgnoreCase
                )
                && c.TryGetProperty("body", out var b)
                && (b.GetString() ?? "").Contains(marker, StringComparison.Ordinal)
            )
        )
            return;
        var target = feedback.ReplyTo ?? feedback.Id;
        if (target <= 0)
            throw new ArgumentException("Invalid comment target.");
        using var response = await ReviewSend(
            HttpMethod.Post,
            inline
                ? $"{prefix}/pulls/{number}/comments/{target}/replies"
                : $"{prefix}/issues/{number}/comments",
            new { body = SecretRedactor.Redact(body) + "\n\n" + marker },
            ct
        );
    }

    public async Task RequestReviewAgainAsync(
        string repositoryUrl,
        int number,
        IReadOnlyList<string> reviewers,
        CancellationToken ct
    )
    {
        var prefix = ReviewPrefix(repositoryUrl, number);
        using var current = await ReviewSend(
            HttpMethod.Get,
            $"{prefix}/pulls/{number}/requested_reviewers",
            null,
            ct
        );
        var existing = current!
            .RootElement.GetProperty("users")
            .EnumerateArray()
            .Select(u => u.GetProperty("login").GetString())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allowed = new List<string>();
        foreach (var reviewer in reviewers.Distinct(StringComparer.OrdinalIgnoreCase).Take(20))
            if (
                !existing.Contains(reviewer)
                && await CanWriteReviewAsync(repositoryUrl, reviewer, ct)
            )
                allowed.Add(reviewer);
        if (allowed.Count == 0)
            return;
        using var result = await ReviewSend(
            HttpMethod.Post,
            $"{prefix}/pulls/{number}/requested_reviewers",
            new { reviewers = allowed },
            ct
        );
    }

    private async Task<bool> HasChangesRequestedAsync(
        string repositoryUrl,
        IReadOnlyList<JsonElement> reviews,
        CancellationToken ct
    )
    {
        foreach (
            var review in reviews
                .Where(r =>
                    r.GetProperty("user").GetProperty("type").GetString() == "User"
                    && r.GetProperty("state").GetString()
                        is "CHANGES_REQUESTED"
                            or "APPROVED"
                            or "DISMISSED"
                )
                .GroupBy(
                    r => r.GetProperty("user").GetProperty("login").GetString()!,
                    StringComparer.OrdinalIgnoreCase
                )
                .Select(g => g.OrderByDescending(r => r.GetProperty("id").GetInt64()).First())
        )
            if (
                review.GetProperty("state").GetString() == "CHANGES_REQUESTED"
                && await CanWriteReviewAsync(
                    repositoryUrl,
                    review.GetProperty("user").GetProperty("login").GetString()!,
                    ct
                )
            )
                return true;
        return false;
    }

    private static string ReviewPrefix(string repositoryUrl, int number)
    {
        if (number < 1)
            throw new ArgumentException("Invalid PR number.");
        return "repos/" + GitHostPolicy.ParseGitHubRepository(repositoryUrl).Slug;
    }

    private static void ValidateSha(string sha)
    {
        if (
            !Regex.IsMatch(
                sha,
                "^[a-fA-F0-9]{40}([a-fA-F0-9]{24})?$",
                RegexOptions.CultureInvariant | RegexOptions.NonBacktracking
            )
        )
            throw new InvalidOperationException("Invalid Git head object ID.");
    }

    private async Task<List<JsonElement>> ReviewPages(
        string path,
        CancellationToken ct,
        string? property = null
    )
    {
        var result = new List<JsonElement>();
        for (var page = 1; page <= 5; page++)
        {
            using var response = await ReviewSend(
                HttpMethod.Get,
                path + $"?per_page=100&page={page}",
                null,
                ct
            );
            var list = property is null
                ? response!.RootElement
                : response!.RootElement.GetProperty(property);
            result.AddRange(list.EnumerateArray().Select(e => e.Clone()));
            if (list.GetArrayLength() < 100)
                return result;
        }
        throw new InvalidOperationException(
            "Review history exceeds bounded pagination; operator attention is required."
        );
    }

    private async Task<JsonDocument?> ReviewSend(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken ct,
        bool missingIsNull = false
    )
    {
        if (
            string.IsNullOrWhiteSpace(_token)
            || path.StartsWith('/')
            || Uri.TryCreate(path, UriKind.Absolute, out _)
            || path.Contains("..", StringComparison.Ordinal)
        )
            throw new InvalidOperationException(
                "Review API requires configured credentials and a relative GitHub path."
            );
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(method, path);
        GitHubApiHeaders.Apply(request, _token, "Hrm-ReviewFollowUp/1.0");
        if (body is not null)
            request.Content = JsonContent.Create(body);
        using var response = await _http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            timeout.Token
        );
        if (missingIsNull && response.StatusCode == System.Net.HttpStatusCode.NotFound)
            return null;
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Review API request failed (HTTP {(int)response.StatusCode}); response omitted."
            );
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent)
            return null;
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();
        var bytes = new byte[16384];
        int count;
        while ((count = await stream.ReadAsync(bytes, timeout.Token)) > 0)
        {
            if (buffer.Length + count > 2 * 1024 * 1024)
                throw new InvalidOperationException("Review API response exceeds limits.");
            buffer.Write(bytes, 0, count);
        }
        return buffer.Length == 0
            ? null
            : JsonDocument.Parse(buffer.ToArray(), new JsonDocumentOptions { MaxDepth = 32 });
    }
}
