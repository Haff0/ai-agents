using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Chat;
using Hrm.Application.Abstractions.Pagination;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Chat;
using Hrm.Domain.Tenancy;
using Hrm.Infrastructure.Pagination;
using Hrm.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Hrm.Infrastructure.Chat;

public sealed partial class ChatAdminService
{
    public async Task<IReadOnlyList<ChatGrantInfo>> GrantsAsync(Guid id, CancellationToken ct)
    {
        await BindingAsync(id, ct);
        return await db.Set<ChatGrant>()
            .Where(x => x.BindingId == id)
            .Select(x => new ChatGrantInfo(
                x.RocketUserId,
                x.SubjectId,
                x.Support,
                x.ProjectRead,
                x.WorkCreate
            ))
            .ToArrayAsync(ct);
    }

    public async Task<ChatGrantInfo> GrantAsync(
        Guid id,
        string user,
        string subject,
        bool support,
        bool projectRead,
        bool workCreate,
        CancellationToken ct
    )
    {
        var b = await BindingAsync(id, ct);
        if (
            !ValidId(b.Channel, user)
            || string.IsNullOrWhiteSpace(subject)
            || subject.Length > 200
            || workCreate && !projectRead
            || projectRead && b.ProjectId is null
        )
            throw new ChatAdminException(400, "chat.invalid_grant");
        if (
            projectRead
            && !await db.ProjectMembers.AnyAsync(
                x => x.ProjectId == b.ProjectId && x.SubjectId == subject,
                ct
            )
        )
            throw new ChatAdminException(400, "chat.hrm_member_required");
        var row = await db.Set<ChatGrant>()
            .SingleOrDefaultAsync(x => x.BindingId == id && x.RocketUserId == user, ct);
        if (row is null)
        {
            if (await db.Set<ChatGrant>().CountAsync(x => x.BindingId == id, ct) >= 100)
                throw new ChatAdminException(409, "chat.grant_limit");
            row = new ChatGrant
            {
                TenantId = b.TenantId,
                BindingId = id,
                RocketUserId = user,
            };
            db.Add(row);
        }
        row.SubjectId = subject;
        row.Support = support;
        row.ProjectRead = projectRead;
        row.WorkCreate = workCreate;
        await SaveAsync(b, "grant", ct);
        return new(user, subject, support, projectRead, workCreate);
    }

    public async Task RevokeAsync(Guid id, string user, CancellationToken ct)
    {
        var b = await BindingAsync(id, ct);
        var row = await db.Set<ChatGrant>()
            .SingleOrDefaultAsync(x => x.BindingId == id && x.RocketUserId == user, ct);
        if (row is not null)
            db.Remove(row);
        await SaveAsync(b, "revoke", ct);
    }
}
