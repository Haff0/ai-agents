using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Features.Guardrails;

namespace Hrm.Infrastructure.Issues;

public sealed class GitHubIssueSource(IssueRegistry registry, IssueTrackerClient client, IOutputRedactor redactor) : IIssueSource
{
    public string System => "github";
    public bool VerifySignature(ReadOnlySpan<byte> payload, string signature, IssueConnection connection)
        => IssuePayload.Verify(payload, signature, connection.WebhookSecret);
    public IncomingIssue? Parse(ReadOnlyMemory<byte> payload, string eventName, IssueConnection connection)
    {
        using var doc = JsonDocument.Parse(payload, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        if (eventName is not ("issues" or "issue_comment")) return null;
        var action = IssuePayload.Text(root, "action");
        if (eventName == "issues" && action != "labeled" || eventName == "issue_comment" && action != "created") return null;
        var resource = IssuePayload.Text(root.GetProperty("repository"), "full_name").ToLowerInvariant();
        var binding = registry.Binding(connection, resource);
        if (binding is null) return null;
        var issue = root.GetProperty("issue");
        if (issue.TryGetProperty("pull_request", out _) || IssuePayload.Text(issue, "state") != "open") return null;
        var actor = IssuePayload.Text(root.GetProperty("sender"), "login");
        if (!binding.AllowedActors.Contains(actor, StringComparer.OrdinalIgnoreCase)) return null;
        if (eventName == "issues" && IssuePayload.Text(root.GetProperty("label"), "name") != connection.TriggerLabel) return null;
        if (!issue.GetProperty("labels").EnumerateArray().Any(l => IssuePayload.Text(l, "name") == connection.TriggerLabel)) return null;
        if (eventName == "issue_comment" && (IssuePayload.Text(root.GetProperty("comment"), "body").Trim() != "/ai run"
            || !string.Equals(IssuePayload.Text(root.GetProperty("comment").GetProperty("user"), "login"), actor, StringComparison.OrdinalIgnoreCase))) return null;
        var number = issue.GetProperty("number").GetInt32();
        if (number <= 0) throw new JsonException("Invalid issue number.");
        return new("github", connection.Id, resource, resource + "#" + number,
            $"https://github.com/{resource}/issues/{number}", actor,
            IssuePayload.Clean(IssuePayload.Text(issue, "title"), 200, redactor),
            IssuePayload.Clean(IssuePayload.Text(issue, "body"), 12000, redactor), binding.TenantId, binding.ProjectId);
    }
    public async Task<bool> AuthorizeAsync(IncomingIssue issue, IssueConnection connection, CancellationToken ct)
    {
        using var permission = await client.GetAsync(connection,
            $"repos/{issue.Resource}/collaborators/{Uri.EscapeDataString(issue.Actor)}/permission", ct, missingIsNull: true);
        if (permission is null) return false;
        if (IssuePayload.Text(permission.RootElement, "permission") is not ("write" or "maintain" or "admin")) return false;
        var number = issue.Key[(issue.Key.LastIndexOf('#') + 1)..];
        using var current = await client.GetAsync(connection, $"repos/{issue.Resource}/issues/{number}", ct, missingIsNull: true);
        return current is not null && IssuePayload.Text(current.RootElement, "state") == "open"
            && !current.RootElement.TryGetProperty("pull_request", out _)
            && current.RootElement.GetProperty("labels").EnumerateArray().Any(l => IssuePayload.Text(l, "name") == connection.TriggerLabel);
    }
}

public static class IssuePayload
{
    public static bool Verify(ReadOnlySpan<byte> payload, string signature, string secret)
    {
        if (!signature.StartsWith("sha256=", StringComparison.Ordinal) || signature.Length != 71) return false;
        try { return CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), payload), Convert.FromHexString(signature[7..])); }
        catch (FormatException) { return false; }
    }
    public static string Text(JsonElement value, string name)
        => value.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String ? field.GetString()! : "";
    public static string Clean(string value, int max, IOutputRedactor redactor)
    {
        var safe = UntrustedData.Sanitize(redactor.Redact(value));
        return safe.Length <= max ? safe : safe[..max];
    }
}
