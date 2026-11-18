using Hrm.Application.Features.Security;

namespace Hrm.Application.Features.WorkRequests.Execution;

/// <summary>
/// Compatibility entry point for default secret redaction. Configured services use IOutputRedactor.
/// </summary>
public static class SecretRedactor
{
    public const string Mask = "[REDACTED]";

    public static string Redact(string? text) => DefaultOutputRedactor.RedactDefault(text);

    public static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "...[truncated]";
}
