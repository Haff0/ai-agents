using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Security;

namespace Hrm.Infrastructure.Issues;

/// <summary>Jira Cloud payload adapter. Ingress must supply raw-body HMAC; use a signing gateway if the native webhook cannot.</summary>
public sealed class JiraIssueSource(IssueRegistry registry, IssueTrackerClient client, IOutputRedactor redactor) : IIssueSource
{
    public string System => "jira";
    public bool VerifySignature(ReadOnlySpan<byte> payload, string signature, IssueConnection connection)
        => IssuePayload.Verify(payload, signature, connection.WebhookSecret);
    public IncomingIssue? Parse(ReadOnlyMemory<byte> payload, string eventName, IssueConnection connection)
    {
        using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        var kind = IssuePayload.Text(root, "webhookEvent");
        if (kind is not ("jira:issue_updated" or "comment_created")) return null;
        var issue = root.GetProperty("issue"); var fields = issue.GetProperty("fields");
        var key = IssuePayload.Text(issue, "key");
        if (!Regex.IsMatch(key, "^[A-Z][A-Z0-9_]{0,63}-[1-9][0-9]{0,18}$", RegexOptions.NonBacktracking)) return null;
        var resource = IssuePayload.Text(fields.GetProperty("project"), "key");
        if (!key.StartsWith(resource + "-", StringComparison.Ordinal)) return null;
        var binding = registry.Binding(connection, resource);
        var actor = IssuePayload.Text(root.GetProperty("user"), "accountId");
        if (binding is null || !binding.AllowedActors.Contains(actor, StringComparer.Ordinal) || !HasLabel(fields, connection.TriggerLabel)) return null;
        if (kind == "comment_created")
        {
            var comment = root.GetProperty("comment");
            if (IssuePayload.Text(comment.GetProperty("author"), "accountId") != actor || PlainText(comment.GetProperty("body")).Trim() != "/ai run") return null;
        }
        else
        {
            if (!root.GetProperty("changelog").GetProperty("items").EnumerateArray().Any(i => IssuePayload.Text(i, "field") == "labels"
                && !LabelList(IssuePayload.Text(i, "fromString")).Contains(connection.TriggerLabel, StringComparer.Ordinal)
                && LabelList(IssuePayload.Text(i, "toString")).Contains(connection.TriggerLabel, StringComparer.Ordinal))) return null;
        }
        return new("jira", connection.Id, resource, new Uri(connection.SiteUrl).Host.ToLowerInvariant() + ":" + key,
            connection.SiteUrl.TrimEnd('/') + "/browse/" + key, actor,
            IssuePayload.Clean(IssuePayload.Text(fields, "summary"), 200, redactor),
            IssuePayload.Clean(fields.TryGetProperty("description", out var description) ? PlainText(description) : "", 12000, redactor), binding.TenantId, binding.ProjectId);
    }
    public async Task<bool> AuthorizeAsync(IncomingIssue issue, IssueConnection connection, CancellationToken ct)
    {
        // Administrator-maintained accountId allowlist is the authority for Jira; never trust displayName/author_association.
        var key = issue.Key[(issue.Key.LastIndexOf(':') + 1)..];
        using var current = await client.GetAsync(connection, $"rest/api/3/issue/{key}?fields=labels,project,status", ct, missingIsNull: true);
        if (current is null) return false;
        var fields = current.RootElement.GetProperty("fields");
        return IssuePayload.Text(fields.GetProperty("project"), "key") == issue.Resource && HasLabel(fields, connection.TriggerLabel)
            && IssuePayload.Text(fields.GetProperty("status").GetProperty("statusCategory"), "key") != "done";
    }
    private static bool HasLabel(JsonElement fields, string label) => fields.GetProperty("labels").EnumerateArray().Any(l => l.ValueKind == JsonValueKind.String && l.GetString() == label);
    private static string[] LabelList(string text) => text.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    public static string PlainText(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) return value.GetString()!;
        var text = new StringBuilder();
        Append(value, text);
        return text.ToString();
    }
    private static void Append(JsonElement node, StringBuilder text)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        if (IssuePayload.Text(node, "type") == "text") text.Append(IssuePayload.Text(node, "text"));
        if (node.TryGetProperty("content", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) Append(child, text);
        if (IssuePayload.Text(node, "type") is "paragraph" or "heading" or "hardBreak") text.Append('\n');
    }
}
