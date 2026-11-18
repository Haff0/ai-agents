using System.ComponentModel.DataAnnotations;

namespace Hrm.Contracts.Api;

/// <summary>RFC 9457 error body. Human messages may change; branch on ErrorCode and preserve TraceId for support.</summary>
public sealed record ApiProblem(
    [property: Required] string Type,
    [property: Required] string Title,
    [property: Required] int Status,
    [property: Required] string ErrorCode,
    [property: Required] string TraceId,
    string? Detail = null,
    string? Instance = null,
    IReadOnlyDictionary<string, string[]>? Errors = null
);

/// <summary>Cursor collection response. NextCursor is null when no more items are available.</summary>
public sealed record PagedResult<T>(
    [property: Required] IReadOnlyList<T> Items,
    string? NextCursor
);

/// <summary>Opaque cursor returned by the server; Limit must be between 1 and 100.</summary>
public sealed record PageQuery(
    [property: Range(1, 100)] int Limit = 20,
    [property: StringLength(8192)] string? Cursor = null
);
