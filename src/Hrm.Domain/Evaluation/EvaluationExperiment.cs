using Hrm.Domain.Common;
using Hrm.Domain.Tenancy;

namespace Hrm.Domain.Evaluation;

/// <summary>Versioned eval evidence; contains metrics/manifests, never prompts, patches or provider logs.</summary>
public sealed class EvaluationExperiment : Entity<Guid>, ITenantScoped
{
    public Guid TenantId { get; private set; }
    public DateTime CreatedUtc { get; private set; }
    public DateTime UpdatedUtc { get; private set; }
    public bool IsFixture { get; private set; }
    public string State { get; private set; } = "running";
    public string ReportJson { get; private set; } = "{}";

    private EvaluationExperiment() { }

    public static EvaluationExperiment Create(Guid id, Guid tenantId, bool isFixture)
    {
        if (id == Guid.Empty || tenantId == Guid.Empty)
            throw new ArgumentException("Experiment and tenant IDs required.");
        return new()
        {
            Id = id,
            TenantId = tenantId,
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow,
            IsFixture = isFixture,
        };
    }

    public void Update(string state, string json)
    {
        if (state is not ("running" or "completed" or "stopped" or "cancelled"))
            throw new ArgumentException("Invalid eval state.");
        if (string.IsNullOrWhiteSpace(json) || json.Length > 4_000_000)
            throw new ArgumentException("Invalid report size.");
        State = state;
        ReportJson = json;
        UpdatedUtc = DateTime.UtcNow;
    }
}
