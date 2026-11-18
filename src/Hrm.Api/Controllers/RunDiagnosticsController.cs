using System.Text.Json;
using Hrm.Api.Auth;
using Hrm.Api.Tenancy;
using Hrm.Application.Abstractions.Diagnostics;
using Hrm.Application.Features.Projects;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Domain.Diagnostics;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Hrm.Api.Controllers;

[ApiController]
[Authorize(Policy = Scopes.WorkRead)]
[Route("api/work-requests/{id:guid}/runs/{runId:guid}")]
[Route("api/projects/{projectId:guid}/work-requests/{id:guid}/runs/{runId:guid}")]
public sealed class RunDiagnosticsController(AppDbContext db, IProjectAccess access, ProjectScopeResolver scopeResolver,
    IRunTranscriptWriter transcripts, IArtifactStore artifacts, RunDiagnosticsOptions options) : ControllerBase
{
    [HttpGet("transcript")]
    public async Task<IActionResult> Transcript(Guid id, Guid runId, Guid? projectId, [FromQuery] long after = 0,
        [FromQuery] int take = 100, [FromQuery] bool follow = false, CancellationToken ct = default)
    {
        if (after == 0 && Request.Headers.TryGetValue("Last-Event-ID", out var last) && !long.TryParse(last.ToString(), out after))
            return BadRequest(new { error = "Invalid transcript cursor." });
        if (after < 0 || take is < 1 or > 200) return BadRequest(new { error = "Invalid transcript cursor or page size." });
        var authorized = await AuthorizeRun(id, runId, projectId, ct);
        if (authorized.Error is not null) return authorized.Error;
        var context = authorized.Context!;
        Response.Headers.CacheControl = "no-store"; Response.Headers.XContentTypeOptions = "nosniff";
        if (!follow) return Ok(await transcripts.ReadAsync(context, after, take, ct));
        Response.ContentType = "text/event-stream"; Response.Headers["X-Accel-Buffering"] = "no";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var token = deadline.Token; var heartbeat = DateTime.UtcNow;
        try
        {
            while (!token.IsCancellationRequested)
            {
                db.ChangeTracker.Clear();
                if ((await AuthorizeRun(id, runId, projectId, token)).Error is not null) break;
                var page = await transcripts.ReadAsync(context, after, take, token);
                foreach (var item in page.Items)
                {
                    await Response.WriteAsync($"id: {item.Seq}\nevent: transcript\ndata: {JsonSerializer.Serialize(item, new JsonSerializerOptions(JsonSerializerDefaults.Web))}\n\n", token);
                    after = item.Seq;
                }
                if (page.Items.Count > 0) await Response.Body.FlushAsync(token);
                var running = await db.AgentRuns.AsNoTracking().AnyAsync(r => r.Id == runId && r.Status == Hrm.Domain.Tasks.AgentRunStatus.Running, token);
                if (!page.HasMore && (page.Sealed || !running))
                {
                    await Response.WriteAsync($"event: end\ndata: {JsonSerializer.Serialize(new { nextSeq = after, page.Sealed, page.Truncated }, new JsonSerializerOptions(JsonSerializerDefaults.Web))}\n\n", token);
                    await Response.Body.FlushAsync(token); break;
                }
                if (page.HasMore) continue;
                if (DateTime.UtcNow - heartbeat > TimeSpan.FromSeconds(15))
                {
                    await Response.WriteAsync(": heartbeat\n\n", token); await Response.Body.FlushAsync(token); heartbeat = DateTime.UtcNow;
                }
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        return new EmptyResult();
    }
    [HttpGet("artifacts")]
    public async Task<IActionResult> List(Guid id, Guid runId, Guid? projectId, CancellationToken ct)
    {
        var authorized = await AuthorizeRun(id, runId, projectId, ct);
        if (authorized.Error is not null) return authorized.Error;
        Response.Headers.CacheControl = "no-store";
        return Ok(await artifacts.ListAsync(authorized.Context!, ct));
    }
    [HttpGet("artifacts/{name}")]
    public async Task<IActionResult> Download(Guid id, Guid runId, string name, Guid? projectId, CancellationToken ct)
    {
        var authorized = await AuthorizeRun(id, runId, projectId, ct);
        if (authorized.Error is not null) return authorized.Error;
        if (!RunArtifact.ValidName(name)) return NotFound();
        try
        {
            var stream = await artifacts.OpenAsync(authorized.Context!, name, ct);
            if (stream is null) return NotFound();
            Response.Headers.CacheControl = "no-store"; Response.Headers.XContentTypeOptions = "nosniff";
            return File(stream, "application/octet-stream", name, enableRangeProcessing: false);
        }
        catch (IOException) { return Problem(statusCode: 503, title: "Run artifact storage is unavailable."); }
    }
    private async Task<(RunCaptureContext? Context, IActionResult? Error)> AuthorizeRun(Guid id, Guid runId, Guid? projectId, CancellationToken ct)
    {
        if (!options.Enabled) return (null, NotFound());
        var requested = scopeResolver.Resolve(HttpContext, projectId, defaultWhenMissing: false);
        if (!requested.IsValid) return (null, BadRequest(new { error = requested.Error }));
        var work = await db.WorkRequests.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, ct);
        if (work is null || requested.ProjectId is { } pid && pid != work.ProjectId
            || !(await access.CheckAsync(work.ProjectId, ProjectPermission.Read, ct)).IsAllowed) return (null, NotFound());
        if (!await db.AgentRuns.AsNoTracking().AnyAsync(r => r.Id == runId && r.WorkRequestId == id, ct)) return (null, NotFound());
        return (new(work.TenantId, work.ProjectId, id, runId), null);
    }
}
