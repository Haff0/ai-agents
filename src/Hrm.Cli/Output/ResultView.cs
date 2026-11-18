using System.Text;
using System.Text.Json;
using Hrm.Contracts.WorkRequests;

namespace Hrm.Cli.Output;

/// <summary>Trình bày chi tiết một WorkRequest (status / result) cho người đọc.</summary>
public static class ResultView
{
    /// <summary>
    /// <c>result.json</c> của run đáng quan tâm nhất: run Completed gần nhất, nếu không có thì run gần nhất có kết quả.
    /// </summary>
    public static AgentRunInfo? PickRun(WorkRequestDetail detail)
    {
        var withResult = detail
            .Runs.Where(r => !string.IsNullOrWhiteSpace(r.ResultJson))
            .OrderBy(r => r.StartedUtc)
            .ToList();
        return withResult.LastOrDefault(r => r.Status == "Completed") ?? withResult.LastOrDefault();
    }

    public static string Header(WorkRequestDetail d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"id: {d.Id}");
        if (!string.IsNullOrEmpty(d.Title))
            sb.AppendLine($"title: {TextFormat.OneLine(d.Title, 200)}");
        sb.AppendLine($"status: {d.Status}");
        if (d.ExternalRef is { } source)
            sb.AppendLine(
                $"source: {TextFormat.OneLine(source.System, 16)} {TextFormat.OneLine(source.Key, 256)} {TextFormat.OneLine(source.Url, 1024)}"
            );
        if (!string.IsNullOrEmpty(d.RepoUrl))
            sb.AppendLine(
                $"repo: {TextFormat.OneLine(d.RepoUrl, 200)}{(string.IsNullOrEmpty(d.Branch) ? "" : " @ " + TextFormat.OneLine(d.Branch, 100))}"
            );
        if (!string.IsNullOrEmpty(d.Mode))
            sb.AppendLine($"mode: {TextFormat.OneLine(d.Mode, 20)}");
        if (!string.IsNullOrEmpty(d.Summary))
            sb.AppendLine($"summary: {TextFormat.Sanitize(d.Summary)}");
        if (d.Repositories is { Count: > 0 })
        {
            sb.AppendLine("linked PR set: " + TextFormat.OneLine(d.LinkedPullRequestState, 32));
            foreach (var repo in d.Repositories)
                sb.AppendLine(
                    $"  {TextFormat.OneLine(repo.Alias, 32)} ({TextFormat.OneLine(repo.Role, 16)}): {TextFormat.OneLine(repo.State, 32)} {TextFormat.OneLine(repo.PullRequestState, 16)} {TextFormat.OneLine(repo.PullRequestUrl, 2000)}"
                );
        }
        return sb.ToString();
    }

    /// <summary>Phần đầu + bảng các run + (nếu <paramref name="includeResultJson"/>) nội dung result.json: file đổi, kiểm thử, blocker.</summary>
    public static string Render(WorkRequestDetail d, bool includeResultJson = true)
    {
        var sb = new StringBuilder(Header(d));

        if (d.Runs.Count > 0)
        {
            sb.AppendLine("runs:");
            var rows = d
                .Runs.OrderBy(r => r.StartedUtc)
                .Select(
                    (r, i) =>
                        (IReadOnlyList<string>)
                            new[]
                            {
                                (i + 1).ToString(),
                                TextFormat.OneLine($"{r.Cli}/{r.Model}", 40),
                                TextFormat.OneLine(r.RepoAlias, 32),
                                TextFormat.OneLine(r.Tier, 8),
                                r.Status,
                                TextFormat.Duration(r.StartedUtc, r.EndedUtc),
                            }
                )
                .ToList();
            sb.Append(
                TableWriter.Render(
                    new[] { "#", "CLI/MODEL", "REPO", "TIER", "STATUS", "DURATION" },
                    rows,
                    "  "
                )
            );

            foreach (
                var r in d
                    .Runs.OrderBy(r => r.StartedUtc)
                    .Where(r => !string.IsNullOrEmpty(r.ErrorMessage))
            )
                sb.AppendLine($"  error: {TextFormat.Sanitize(r.ErrorMessage)}");
        }

        if (includeResultJson && PickRun(d) is { } run)
            AppendResultJson(sb, run.ResultJson!);
        return sb.ToString();
    }

    private static void AppendResultJson(StringBuilder sb, string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return;

            if (Items(root, "files_changed") is { Count: > 0 } files)
            {
                sb.AppendLine("files changed:");
                foreach (var f in files)
                    sb.AppendLine(
                        $"  {TextFormat.OneLine(Str(f, "change"), 12).PadRight(9)} {TextFormat.OneLine(Str(f, "path"), 200)}"
                    );
            }

            if (Items(root, "verification") is { Count: > 0 } checks)
            {
                sb.AppendLine("verification:");
                foreach (var c in checks)
                {
                    var passed =
                        c.TryGetProperty("passed", out var p) && p.ValueKind == JsonValueKind.True;
                    var exit =
                        c.TryGetProperty("exit_code", out var e) && e.TryGetInt32(out var code)
                            ? code.ToString()
                            : "?";
                    sb.AppendLine(
                        $"  {(passed ? "pass" : "FAIL")}  {TextFormat.OneLine(Str(c, "command"), 160)} (exit {exit})"
                    );
                }
            }

            if (Items(root, "acceptance") is { Count: > 0 } acceptance)
            {
                var met = acceptance.Count(a =>
                    a.TryGetProperty("met", out var m) && m.ValueKind == JsonValueKind.True
                );
                sb.AppendLine($"acceptance: {met}/{acceptance.Count} criteria met");
            }

            AppendStrings(sb, root, "blockers", "blockers:");
            AppendStrings(sb, root, "followups", "follow-ups:");
        }
        catch (JsonException)
        {
            sb.AppendLine("result.json: (not valid JSON)");
        }
    }

    private static void AppendStrings(
        StringBuilder sb,
        JsonElement root,
        string property,
        string heading
    )
    {
        if (Items(root, property) is not { Count: > 0 } items)
            return;
        sb.AppendLine(heading);
        foreach (var item in items)
            if (item.ValueKind == JsonValueKind.String)
                sb.AppendLine($"  - {TextFormat.OneLine(item.GetString(), 300)}");
    }

    private static List<JsonElement>? Items(JsonElement root, string property) =>
        root.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().ToList()
            : null;

    private static string Str(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? string.Empty
            : string.Empty;
}
