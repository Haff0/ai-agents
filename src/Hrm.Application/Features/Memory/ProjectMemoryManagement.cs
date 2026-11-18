using System.Security.Cryptography;
using System.Text;
using Hrm.Application.Abstractions.Audit;
using Hrm.Application.Abstractions.Memory;
using Hrm.Application.Abstractions.Security;
using Hrm.Application.Abstractions.Tenancy;
using Hrm.Application.Features.Guardrails;
using Hrm.Application.Features.Projects;
using Hrm.Domain.Memory;
using Hrm.Domain.Tenancy;

namespace Hrm.Application.Features.Memory;

public sealed class MemoryRequestException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}

public sealed record MemoryNoteDto(
    Guid Id,
    Guid ProjectId,
    string Text,
    string Source,
    string Status,
    string CreatedBy,
    DateTime CreatedUtc,
    DateTime UpdatedUtc,
    string? ApprovedBy,
    DateTime? ApprovedUtc,
    long Revision,
    Guid? SourceRunId,
    string? SourceCommit
)
{
    public static MemoryNoteDto From(ProjectMemoryNote n) =>
        new(
            n.Id,
            n.ProjectId,
            n.Text,
            n.Source,
            n.Status,
            n.CreatedBy,
            n.CreatedUtc,
            n.UpdatedUtc,
            n.ApprovedBy,
            n.ApprovedUtc,
            n.Revision,
            n.SourceRunId,
            n.SourceCommit
        );
}

public sealed class ProjectMemoryManagement(
    IProjectAccess access,
    ITenantContext tenant,
    IProjectMemoryRepository repository,
    IOutputRedactor redactor,
    ISecretScanner scanner,
    IAuditLog audit
)
{
    public async Task<IReadOnlyList<MemoryNoteDto>> ListAsync(
        Guid projectId,
        string? status,
        int skip,
        int take,
        CancellationToken ct
    )
    {
        await Require(projectId, ProjectPermission.Read, ct);
        if (
            status is not (null or "pending" or "approved" or "retired")
            || skip is < 0 or > 10000
            || take is < 1 or > 100
        )
            throw new MemoryRequestException(400, "Invalid status or pagination.");
        return (await repository.ListAsync(projectId, status, skip, take, ct))
            .Select(MemoryNoteDto.From)
            .ToArray();
    }

    public async Task<IReadOnlyList<MemoryNoteDto>> ListCursorAsync(
        Guid projectId,
        string? status,
        Hrm.Application.Abstractions.Pagination.CursorPosition position,
        CancellationToken ct
    )
    {
        await Require(projectId, ProjectPermission.Read, ct);
        if (status is not (null or "pending" or "approved" or "retired"))
            throw new MemoryRequestException(400, "Invalid memory status.");
        return (await repository.ListCursorAsync(projectId, status, position, ct))
            .Select(MemoryNoteDto.From)
            .ToArray();
    }

    public async Task<MemoryNoteDto> GetAsync(Guid projectId, Guid noteId, CancellationToken ct)
    {
        await Require(projectId, ProjectPermission.Read, ct);
        return MemoryNoteDto.From(await Note(projectId, noteId, ct));
    }

    public async Task<MemoryNoteDto> CreateAsync(Guid projectId, string text, CancellationToken ct)
    {
        var project = await Require(projectId, ProjectPermission.Run, ct);
        var note = ProjectMemoryNote.Create(
            project.TenantId,
            projectId,
            Clean(text),
            Actor(),
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString())))
        );
        Audit("memory.create", note);
        if (!await repository.AddAsync(note, ct))
            throw new MemoryConflictException();
        return MemoryNoteDto.From(note);
    }

    public async Task<MemoryNoteDto> UpdateAsync(
        Guid projectId,
        Guid noteId,
        long revision,
        string? text,
        string? status,
        CancellationToken ct
    )
    {
        await Require(projectId, ProjectPermission.Configure, ct);
        var note = await Note(projectId, noteId, ct);
        CheckRevision(note, revision);
        if (status == "retired" && text == null)
            note.Retire();
        else if (status == null && text != null)
        {
            if (note.Status == "retired")
                throw new MemoryRequestException(409, "Retired note.");
            note.Edit(Clean(text));
        }
        else
            throw new MemoryRequestException(400, "Provide text or status=retired, exclusively.");
        Audit(status == "retired" ? "memory.retire" : "memory.update", note);
        await repository.SaveAsync(ct);
        return MemoryNoteDto.From(note);
    }

    public async Task<MemoryNoteDto> ApproveAsync(
        Guid projectId,
        Guid noteId,
        long revision,
        CancellationToken ct
    )
    {
        await Require(projectId, ProjectPermission.Configure, ct);
        var note = await Note(projectId, noteId, ct);
        CheckRevision(note, revision);
        if (note.Status == "retired")
            throw new MemoryRequestException(409, "Retired note.");
        if (note.Status != "approved")
        {
            note.Approve(Actor());
            Audit("memory.approve", note);
            await repository.SaveAsync(ct);
        }
        return MemoryNoteDto.From(note);
    }

    private async Task<Project> Require(
        Guid projectId,
        ProjectPermission permission,
        CancellationToken ct
    )
    {
        var result = await access.CheckAsync(projectId, permission, ct);
        if (!result.IsAllowed)
            throw new MemoryRequestException(
                result.Outcome == ProjectAccessOutcome.Forbidden ? 403 : 404,
                "Project access denied."
            );
        return result.Project!;
    }

    private async Task<ProjectMemoryNote> Note(Guid projectId, Guid noteId, CancellationToken ct) =>
        await repository.GetAsync(projectId, noteId, ct)
        ?? throw new MemoryRequestException(404, "Note not found.");

    private static void CheckRevision(ProjectMemoryNote note, long revision)
    {
        if (note.Revision != revision)
            throw new MemoryConflictException();
    }

    private string Actor() =>
        !string.IsNullOrWhiteSpace(tenant.SubjectId) && tenant.SubjectId.Length <= 200
            ? tenant.SubjectId
            : throw new MemoryRequestException(400, "An actor identifier is required.");

    private string Clean(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > ProjectMemoryNote.MaxTextLength)
            throw new MemoryRequestException(400, "Text must contain 1–2000 characters.");
        if (scanner.ScanText(text, "project-memory").Count > 0)
            throw new MemoryRequestException(400, "Secret-bearing memory is not accepted.");
        var clean = redactor.Redact(UntrustedData.Sanitize(text)).Trim();
        if (string.IsNullOrWhiteSpace(clean) || clean.Length > ProjectMemoryNote.MaxTextLength)
            throw new MemoryRequestException(400, "Invalid memory text.");
        return clean;
    }

    private void Audit(string action, ProjectMemoryNote note) =>
        audit.Append(
            new(
                action,
                "project-memory",
                note.Id.ToString(),
                Metadata: new Dictionary<string, object?>
                {
                    ["projectId"] = note.ProjectId,
                    ["revision"] = note.Revision,
                    ["status"] = note.Status,
                },
                TenantId: note.TenantId
            )
        );
}
