using System.Text.RegularExpressions;

namespace AgentGateway;

/// <summary>Who is calling, and how deep in a chain of AI calls the caller already is.</summary>
public sealed record CallerInfo(string Name, int Depth, bool DepthValid);

/// <summary>
/// Same rule as ai/tools/ask-ai.ps1: an AI that was itself called (depth 1 or more) must not call another AI.
/// The caller sends X-Ai-Caller and X-Ai-Depth (scripts/Invoke-Gateway.ps1 forwards AI_CALLER and AI_CALL_DEPTH).
/// A missing depth means 0; a depth that is not a non-negative number is refused (fails closed).
/// </summary>
public static class CallGuard
{
    public const int MaxDepth = 1;
    public const string CallerHeader = "X-Ai-Caller";
    public const string DepthHeader = "X-Ai-Depth";

    private static readonly Regex NamePattern = new(
        "^[A-Za-z0-9._-]{1,40}$",
        RegexOptions.Compiled
    );

    public static CallerInfo Read(string? callerHeader, string? depthHeader)
    {
        var name =
            callerHeader is not null && NamePattern.IsMatch(callerHeader.Trim())
                ? callerHeader.Trim()
                : "unknown";
        if (string.IsNullOrWhiteSpace(depthHeader))
            return new CallerInfo(name, 0, true);
        return int.TryParse(depthHeader.Trim(), out var depth) && depth >= 0
            ? new CallerInfo(name, depth, true)
            : new CallerInfo(name, 0, false);
    }

    /// <summary>A message when the call must be refused, or null when it may go on.</summary>
    public static string? Refusal(CallerInfo caller) =>
        !caller.DepthValid ? $"{DepthHeader} is not a non-negative whole number; refused."
        : caller.Depth >= MaxDepth
            ? $"AI_CALL_DEPTH={caller.Depth}: an AI that was itself called must not call another AI."
        : null;
}
