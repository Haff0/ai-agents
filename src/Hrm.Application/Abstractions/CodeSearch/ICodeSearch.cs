namespace Hrm.Application.Abstractions.CodeSearch;

public interface ICodeSearch
{
    Task<IReadOnlyList<CodeSearchResult>> SearchAsync(
        CodeSearchQuery query,
        CancellationToken ct = default
    );
}
