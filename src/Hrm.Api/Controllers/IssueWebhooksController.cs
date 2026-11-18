using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hrm.Application.Abstractions.Issues;
using Hrm.Infrastructure.Issues;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Hrm.Api.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/webhooks")]
[EnableRateLimiting("issue-webhooks")]
public sealed class IssueWebhooksController(IssueRegistry registry, IEnumerable<IIssueSource> sources, IIssueInbox inbox) : ControllerBase
{
    [HttpPost("github-issues/{connection?}")]
    public Task<IActionResult> GitHub(string? connection, CancellationToken ct) => Accept("github", connection ?? "default", ct);
    [HttpPost("jira-issues/{connection?}")]
    public Task<IActionResult> Jira(string? connection, CancellationToken ct) => Accept("jira", connection ?? "default", ct);

    private async Task<IActionResult> Accept(string system, string id, CancellationToken ct)
    {
        var connection = registry.Get(system, id);
        if (!registry.Policy.Enabled || connection is null) return NotFound();
        if (Request.ContentType?.Split(';')[0].Trim() != "application/json") return StatusCode(415);
        if (Request.ContentLength > registry.Policy.MaxPayloadBytes) return StatusCode(413);
        using var body = new MemoryStream(); var buffer = new byte[16384]; int read;
        while ((read = await Request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > registry.Policy.MaxPayloadBytes) return StatusCode(413);
            body.Write(buffer, 0, read);
        }
        var payload = body.ToArray();
        var source = sources.Single(s => s.System == system);
        var signature = Request.Headers[system == "github" ? "X-Hub-Signature-256" : "X-Hub-Signature"].ToString();
        if (!source.VerifySignature(payload, signature, connection)) return Unauthorized();
        var delivery = Request.Headers[system == "github" ? "X-GitHub-Delivery" : "X-Atlassian-Webhook-Identifier"].ToString();
        if (system == "github")
        {
            if (!Guid.TryParse(delivery, out var guid)) return BadRequest();
            delivery = guid.ToString("D");
        }
        else if (delivery.Length == 0) delivery = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        if (!Regex.IsMatch(delivery, "^[A-Za-z0-9._:-]{1,128}$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)) return BadRequest();
        IncomingIssue? issue;
        try { issue = source.Parse(payload, Request.Headers["X-GitHub-Event"].ToString(), connection); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or OverflowException)
        { return BadRequest(new { error = "Invalid issue webhook payload." }); }
        if (issue is not null) await inbox.AcceptAsync(issue, delivery, ct);
        // No actor/repository checks over the network on the request thread, and no WorkRequest IDs leak here.
        return Accepted(new { accepted = true });
    }
}
