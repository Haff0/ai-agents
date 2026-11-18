using System.Text;
using Hrm.Application.Abstractions.Issues;
using Hrm.Application.Abstractions.Security;
using Hrm.Domain.Issues;
using Hrm.Infrastructure.Issues;
using Microsoft.Extensions.DependencyInjection;

namespace Hrm.Tests.Issues;

public sealed class IssueSourceTests
{
    [Theory]
    [InlineData("github")]
    [InlineData("jira")]
    public void Signature_is_over_exact_raw_bytes_and_has_no_unsigned_fallback(string system)
    {
        using var rig = new IssueRig();
        var source = rig.Services.GetServices<IIssueSource>().Single(s => s.System == system);
        var connection = rig.Policy.Connections.Single(c => c.System == system);
        var bytes = Encoding.UTF8.GetBytes("{\"text\":\"raw\"}");
        Assert.True(source.VerifySignature(bytes, IssueSamples.Sign(bytes), connection));
        Assert.False(source.VerifySignature([.. bytes, 32], IssueSamples.Sign(bytes), connection));
        foreach (var invalid in new[] { "", "Bearer " + IssueSamples.Secret, "sha256=" + new string('z', 64), "sha1=" + new string('0', 40) })
            Assert.False(source.VerifySignature(bytes, invalid, connection));
    }
    [Theory]
    [InlineData("issues")]
    [InlineData("issue_comment")]
    public void GitHub_maps_only_canonical_source_not_payload_execution_fields(string eventName)
    {
        using var rig = new IssueRig(); var payload = IssueSamples.GitHub();
        if (eventName == "issue_comment") payload["action"] = "created";
        payload["repoUrl"] = "https://evil.example/repo"; payload["branch"] = "evil"; payload["tenantId"] = Guid.NewGuid();
        var parsed = Source(rig, "github").Parse(IssueSamples.Bytes(payload), eventName, rig.Policy.Connections[0])!;
        Assert.Equal(IssueSamples.Tenant, parsed.TenantId); Assert.Equal(IssueSamples.Project, parsed.ProjectId);
        Assert.Equal("org/repo#17", parsed.Key); Assert.Equal("https://github.com/org/repo/issues/17", parsed.Url);
    }
    [Theory]
    [InlineData("repository")]
    [InlineData("actor")]
    [InlineData("closed")]
    [InlineData("pull_request")]
    [InlineData("label")]
    [InlineData("command")]
    [InlineData("comment_actor")]
    public void GitHub_ignores_events_outside_explicit_policy(string reason)
    {
        using var rig = new IssueRig(); var p = IssueSamples.GitHub(); var eventName = "issues";
        switch (reason)
        {
            case "repository": p["repository"]!["full_name"] = "other/repo"; break;
            case "actor": p["sender"]!["login"] = "outsider"; break;
            case "closed": p["issue"]!["state"] = "closed"; break;
            case "pull_request": p["issue"]!["pull_request"] = new System.Text.Json.Nodes.JsonObject(); break;
            case "label": p["issue"]!["labels"] = new System.Text.Json.Nodes.JsonArray(); break;
            case "command": eventName = "issue_comment"; p["action"] = "created"; p["comment"]!["body"] = "/ai run now"; break;
            case "comment_actor": eventName = "issue_comment"; p["action"] = "created"; p["comment"]!["user"]!["login"] = "other"; break;
        }
        Assert.Null(Source(rig, "github").Parse(IssueSamples.Bytes(p), eventName, rig.Policy.Connections[0]));
    }
    [Theory]
    [InlineData("read", true, false)]
    [InlineData("write", true, true)]
    [InlineData("maintain", true, true)]
    [InlineData("admin", true, true)]
    [InlineData("write", false, false)]
    public async Task GitHub_rechecks_live_permission_and_label(string permission, bool label, bool expected)
    {
        using var rig = new IssueRig(); rig.Http.Responder = (req, _) => Task.FromResult(req.RequestUri!.AbsolutePath.EndsWith("/permission", StringComparison.Ordinal)
            ? IssueSamples.Json(new { permission }) : IssueSamples.Json(new { state = "open", labels = label ? new[] { new { name = "ai-task" } } : [] }));
        Assert.Equal(expected, await Source(rig, "github").AuthorizeAsync(IssueSamples.Incoming(), rig.Policy.Connections[0], default));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Jira_maps_signed_gateway_payload_and_ADF_command(bool comment)
    {
        using var rig = new IssueRig(); var p = IssueSamples.Jira(); if (comment) p["webhookEvent"] = "comment_created";
        var parsed = Source(rig, "jira").Parse(IssueSamples.Bytes(p), "", rig.Policy.Connections[1])!;
        Assert.Equal("example.atlassian.net:TEAM-17", parsed.Key); Assert.Equal("Acceptance", parsed.Body.Trim());
        new ExternalReference(parsed.System, parsed.Key, parsed.Url, parsed.Connection).Validate();
    }
    [Theory]
    [InlineData("actor")]
    [InlineData("label")]
    [InlineData("transition")]
    [InlineData("project")]
    [InlineData("author")]
    public void Jira_rejects_unapproved_or_mismatched_payloads(string reason)
    {
        using var rig = new IssueRig(); var p = IssueSamples.Jira();
        switch (reason)
        {
            case "actor": p["user"]!["accountId"] = "other"; break;
            case "label": p["issue"]!["fields"]!["labels"] = new System.Text.Json.Nodes.JsonArray(); break;
            case "transition": p["changelog"]!["items"]![0]!["fromString"] = "ai-task"; break;
            case "project": p["issue"]!["fields"]!["project"]!["key"] = "OTHER"; break;
            case "author": p["webhookEvent"] = "comment_created"; p["comment"]!["author"]!["accountId"] = "other"; break;
        }
        Assert.Null(Source(rig, "jira").Parse(IssueSamples.Bytes(p), "", rig.Policy.Connections[1]));
    }
    [Fact]
    public void Source_redacts_before_truncating_and_marks_content_for_untrusted_prompt_flow()
    {
        using var rig = new IssueRig(); var p = IssueSamples.GitHub(); p["issue"]!["title"] = new string('x', 500);
        p["issue"]!["body"] = "sk-" + new string('a', 45) + new string('x', 20000);
        var result = Source(rig, "github").Parse(IssueSamples.Bytes(p), "issues", rig.Policy.Connections[0])!;
        Assert.Equal(200, result.Title.Length); Assert.True(result.Body.Length <= 12000); Assert.DoesNotContain("sk-" + new string('a', 45), result.Body);
    }
    [Fact]
    public void Registry_rejects_ambiguous_targets_and_managed_trigger_labels()
    {
        var policy = IssueSamples.Policy(); var c = policy.Connections[0];
        policy.Connections.Add(new()
        {
            System = "github",
            Id = "second",
            WebhookSecret = IssueSamples.Secret,
            ApiToken = "fake",
            Bindings = [new() { Resource = "ORG/REPO", TenantId = Guid.NewGuid(), ProjectId = Guid.NewGuid(), AllowedActors = ["maintainer"] }]
        });
        Assert.Throws<ArgumentException>(() => new IssueRegistry(policy));
        policy = IssueSamples.Policy(); policy.Connections[0].TriggerLabel = "hrm-running";
        Assert.Throws<ArgumentException>(() => new IssueRegistry(policy));
    }
    [Theory]
    [InlineData("https://github.com/other/repo/issues/17")]
    [InlineData("http://github.com/org/repo/issues/17")]
    [InlineData("https://github.com/org/repo/issues/17?token=secret")]
    public void Canonical_reference_cannot_be_repointed(string url)
        => Assert.Throws<ArgumentException>(() => new ExternalReference("github", "org/repo#17", url, "default").Validate());
    private static IIssueSource Source(IssueRig rig, string system) => rig.Services.GetServices<IIssueSource>().Single(s => s.System == system);
}
