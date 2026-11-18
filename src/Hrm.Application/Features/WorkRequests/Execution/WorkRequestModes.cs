namespace Hrm.Application.Features.WorkRequests.Execution;

/// <summary>Execution mode of a WorkRequest (<see cref="Hrm.Domain.Tasks.WorkRequest.Mode"/>).</summary>
public static class WorkRequestModes
{
    /// <summary>The AI may change files anywhere in the workspace (default).</summary>
    public const string Implement = "implement";

    /// <summary>Read-only analysis/review: any file change counts as out of scope and fails validation.</summary>
    public const string Analyze = "analyze";

    public static bool IsValid(string? mode) =>
        string.IsNullOrEmpty(mode)
        || mode.Equals(Implement, StringComparison.OrdinalIgnoreCase)
        || mode.Equals(Analyze, StringComparison.OrdinalIgnoreCase);

    public static string Normalize(string? mode) =>
        string.Equals(mode, Analyze, StringComparison.OrdinalIgnoreCase) ? Analyze : Implement;
}
