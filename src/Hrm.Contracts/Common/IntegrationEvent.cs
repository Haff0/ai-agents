namespace Hrm.Contracts.Common;

public abstract record IntegrationEvent(Guid EventId, DateTime OccurredUtc, string CorrelationId)
{
    /// <summary>W3C context captured before the transactional Outbox, preserved across retries.</summary>
    public string? TraceParent { get; init; }
}
