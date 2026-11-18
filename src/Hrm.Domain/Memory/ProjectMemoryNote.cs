using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Memory;

/// <summary>Untrusted reference data. Approval applies to exactly one revision.</summary>
public sealed class ProjectMemoryNote : ITenantScoped
{
    public const int MaxTextLength = 2000;
    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid ProjectId { get; private set; }
    public string Text { get; private set; } = "";
    public string Source { get; private set; } = "manual";
    public string Status { get; private set; } = "pending";
    public string CreatedBy { get; private set; } = "";
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public string? ApprovedBy { get; private set; }
    public DateTime? ApprovedUtc { get; private set; }
    public long Revision { get; private set; } = 1;

    // Provenance intentionally has no FK to runs: run retention must not erase project knowledge.
    public Guid? SourceRunId { get; private set; }
    public string? SourceCommit { get; private set; }
    public string Fingerprint { get; private set; } = "";

    private ProjectMemoryNote() { }

    public static ProjectMemoryNote Create(
        Guid tenantId,
        Guid projectId,
        string text,
        string actor,
        string fingerprint,
        Guid? sourceRunId = null,
        string? sourceCommit = null
    )
    {
        if (tenantId == Guid.Empty || projectId == Guid.Empty || fingerprint.Length != 64)
            throw new ArgumentException("Invalid memory identity.");
        return new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            ProjectId = projectId,
            Text = Normalize(text),
            CreatedBy = Actor(actor),
            Fingerprint = fingerprint,
            Source = sourceRunId.HasValue ? "suggested" : "manual",
            SourceRunId = sourceRunId,
            SourceCommit = sourceCommit,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
        };
    }

    public void Edit(string text)
    {
        if (Status == "retired")
            throw new InvalidOperationException("Retired notes cannot be edited.");
        Text = Normalize(text);
        Status = "pending";
        ApprovedBy = null;
        ApprovedUtc = null;
        Touch();
    }

    public void Approve(string actor)
    {
        if (Status == "retired")
            throw new InvalidOperationException("Retired notes cannot be approved.");
        if (Status == "approved")
            return;
        Status = "approved";
        ApprovedBy = Actor(actor);
        ApprovedUtc = DateTime.UtcNow;
        Touch();
    }

    public void Retire()
    {
        if (Status == "retired")
            return;
        Status = "retired";
        Touch();
    }

    private void Touch()
    {
        Revision = checked(Revision + 1);
        UpdatedUtc = DateTime.UtcNow;
    }

    private static string Normalize(string text) =>
        !string.IsNullOrWhiteSpace(text) && text.Trim().Length <= MaxTextLength
            ? text.Trim()
            : throw new ArgumentException("Memory text must contain 1–2000 characters.");

    private static string Actor(string actor) =>
        !string.IsNullOrWhiteSpace(actor) && actor.Length <= 200
            ? actor
            : throw new ArgumentException("An actor identifier is required.");
}
