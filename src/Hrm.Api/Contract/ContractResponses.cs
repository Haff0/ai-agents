using System.ComponentModel.DataAnnotations;

namespace Hrm.Api.Contract;

public sealed record CreatedWorkRequestResponse(
    [property: Required] Guid Id,
    string? CorrelationId,
    Guid ProjectId
);

public sealed record VersionResponse([property: Required] string Version, string? Revision);

public sealed record WebhookAcceptedResponse([property: Required] bool Accepted);

public sealed record BudgetApprovedResponse([property: Required] Guid Id, string? ApprovedBy);
