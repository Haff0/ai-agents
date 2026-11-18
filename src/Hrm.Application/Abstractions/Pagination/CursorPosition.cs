namespace Hrm.Application.Abstractions.Pagination;

/// <summary>Host-decoded keyset position; never accepted as a raw client query object.</summary>
public sealed record CursorPosition(
    DateTime SnapshotUtc,
    DateTime? AfterCreatedUtc,
    Guid? AfterId,
    int Limit
);
