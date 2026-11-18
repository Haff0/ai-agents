using System.Text;
using Hrm.Application.Abstractions.Indexing;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Prompts;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Indexing;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Memory;

/// <summary>Isolated DB scope per call, including parallel dispatch. Does not cache approvals.</summary>
public sealed class PromptContextBuilder(
    IServiceScopeFactory scopes,
    ITenantContext caller,
    IRepoConventionsProvider conventions,
    IAgentPrompts prompts,
    IOptions<ProjectMemoryOptions> options,
    ILogger<PromptContextBuilder> logger
) : IPromptContextBuilder
{
    public async Task<string> BuildAsync(ProjectContextRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var o = options.Value;
        o.Validate();
        if (!o.Enabled)
            return "";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            return await BuildCore(request, o, deadline.Token);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                "Project context unavailable ({Type}); continuing without context.",
                ex.GetType().Name
            );
            return "";
        }
    }

    private async Task<string> BuildCore(
        ProjectContextRequest r,
        ProjectMemoryOptions o,
        CancellationToken ct
    )
    {
        using var scope = scopes.CreateScope();
        var identity = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
        if (caller.IsSystem)
            identity.SetSystem();
        else if (caller.TenantId is { } t)
            identity.SetTenant(t, "project-context");
        else
            return "";
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var work = await db
            .WorkRequests.AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == r.WorkRequestId, ct);
        Guid tenantId;
        Guid projectId;
        string repo;
        if (work != null)
        {
            if (work.PurgedAt != null)
                return "";
            tenantId = work.TenantId;
            projectId = work.ProjectId;
            repo = work.RepoUrl ?? r.RepoIdentity ?? "";
        }
        else if (r.AllowDefaultProject)
        {
            tenantId = caller.TenantId ?? DefaultIds.TenantId;
            projectId = DefaultIds.ProjectIdFor(tenantId);
            repo = r.RepoIdentity ?? "";
            identity.SetTenant(tenantId, "project-context");
            await scope
                .ServiceProvider.GetRequiredService<ITenantProvisioner>()
                .EnsureAsync(tenantId, ct);
        }
        else
            return "";
        identity.SetTenant(tenantId, "project-context");
        if (!await db.Projects.AnyAsync(p => p.Id == projectId && p.TenantId == tenantId, ct))
            return "";
        var scanner = scope.ServiceProvider.GetRequiredService<ISecretScanner>();
        var memory = scope.ServiceProvider.GetRequiredService<IProjectMemory>();
        var boundary = "MEMORY-" + Guid.NewGuid().ToString("N");
        string Wrap(string content) =>
            prompts
                .Render(
                    "memory",
                    new Dictionary<string, string>
                    {
                        ["boundary"] = boundary,
                        ["content"] = content,
                    }
                )
                .Text;
        var overhead = Wrap("").Length;
        var maxChars = TokenEstimator.CharsFor(o.BudgetTokens);
        var remaining = Math.Max(0, maxChars - overhead);
        var content = new StringBuilder();
        var conventionAllowance = remaining * 3 / 5;
        var conventionUsed = 0;
        foreach (
            var item in await conventions.ReadAsync(
                new(tenantId, projectId, repo, r.WorkspacePath, r.Commit),
                ct
            )
        )
        {
            var part = Fit(
                $"Repository convention: {item.Path} @ {item.Commit}",
                item.Text,
                Math.Min(remaining, conventionAllowance - conventionUsed)
            );
            content.Append(part);
            remaining -= part.Length;
            conventionUsed += part.Length;
        }
        foreach (var note in await memory.SelectAsync(projectId, r.Query, ct))
        {
            if (scanner.ScanText(note.Text, "project-memory").Count > 0)
                continue;
            var part = Fit(
                $"Approved project note: {note.Id} revision {note.Revision}; source={note.Source}; date={note.UpdatedUtc:yyyy-MM-dd}",
                note.Text,
                remaining
            );
            if (part.Length == 0)
                continue;
            content.Append(part);
            remaining -= part.Length;
        }
        if (content.Length == 0)
            return "";
        var result = Wrap(content.ToString());
        return TokenEstimator.Estimate(result) <= o.BudgetTokens ? result : "";
    }

    private string Fit(string label, string raw, int allowance)
    {
        var prefix = prompts.EncodeData(label) + "\n";
        var room = allowance - prefix.Length - 2;
        if (room < 32)
            return "";
        var low = 0;
        var high = raw.Length;
        while (low < high)
        {
            var mid = (low + high + 1) / 2;
            if (prompts.EncodeData(raw[..mid]).Length <= room)
                low = mid;
            else
                high = mid - 1;
        }
        return low == 0 ? "" : prefix + prompts.EncodeData(raw[..low]) + "\n\n";
    }
}
